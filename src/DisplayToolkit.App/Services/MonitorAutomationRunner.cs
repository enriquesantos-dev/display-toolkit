using System.Windows.Input;
using System.Windows.Threading;
using DisplayToolkit.App.ViewModels;
using DisplayToolkit.Automation.Conditions;
using DisplayToolkit.Automation.Engine;
using DisplayToolkit.Automation.Profiles;
using DisplayToolkit.Automation.Rules;
using DisplayToolkit.Automation.Storage;
using DisplayToolkit.Automation.Sun;
using DisplayToolkit.Core.Ddc;
using DisplayToolkit.Core.Features;
using DisplayToolkit.Core.Monitors;
using Microsoft.Extensions.Logging;

namespace DisplayToolkit.App.Services;

/// <summary>
/// Automation for one monitor: keeps its profiles and rules, feeds its own <see cref="AutomationEngine"/> the time and
/// this PC's state, applies the profile it chooses, drives the sun cycle and owns the monitor's profile shortcuts.
/// <see cref="AutomationService"/> runs one of these for every connected monitor, so the rules of every monitor apply
/// at the same time. Lives on the UI thread; all events are raised there.
/// </summary>
internal sealed class MonitorAutomationRunner : IDisposable
{
    /// <summary>How often running apps, full-screen games, power and HDR are checked while condition rules exist.</summary>
    private static readonly TimeSpan ConditionPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>The clock is checked at least this often, so sleep, resume and clock changes are noticed.</summary>
    private static readonly TimeSpan MaximumWakeInterval = TimeSpan.FromMinutes(1);

    /// <summary>How long after leaving HDR before settings held back in HDR are written.</summary>
    private static readonly TimeSpan SdrSettleTime = TimeSpan.FromSeconds(4);

    /// <summary>
    /// How often Windows HDR is checked while settings are held back for SDR. Windows doesn't tell the app when a game
    /// turns HDR off, and the monitor's view model only rereads it when a page or the flyout shows it.
    /// </summary>
    private static readonly TimeSpan HdrWatchInterval = TimeSpan.FromSeconds(2);

    /// <summary>The most profile shortcuts one monitor can register; each runner gets its own block of hotkey ids.</summary>
    public const int HotkeyIdsPerMonitor = 100;

    /// <summary>The <see cref="FeatureCatalog.ColorTemperature"/> value that lets the RGB gains set the white point.</summary>
    private const uint CustomColorTemperature = 11;

    /// <summary>Settings a time or sun rule's profile leaves alone while the sun cycle controls them.</summary>
    private static readonly string[] SunBrightnessSettings = [FeatureCatalog.Brightness.Id];

    private static readonly string[] SunWarmthSettings =
        [FeatureCatalog.ColorTemperature.Id, FeatureCatalog.RedGain.Id, FeatureCatalog.GreenGain.Id, FeatureCatalog.BlueGain.Id];

    private readonly MonitorViewModel _monitor;
    private readonly AutomationStore _store;
    private readonly LocationService _location;
    private readonly GlobalHotkeys _hotkeys;
    private readonly int _firstHotkeyId;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly AutomationEngine _engine = new(TimeProvider.System);
    private readonly DispatcherTimer _wakeTimer = new();
    private readonly DispatcherTimer _conditionTimer = new() { Interval = ConditionPollInterval };
    private readonly DispatcherTimer _hdrWatchTimer = new() { Interval = HdrWatchInterval };
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly Dictionary<int, Guid> _hotkeyProfiles = [];
    private readonly HashSet<Guid> _shortcutConflicts = [];

    private bool _isApplying;
    private bool _isSampling;
    private bool _isCheckingHdr;

    /// <summary>Counts profile writes, so a write that finished late knows a newer one came after it.</summary>
    private int _applyCount;

    /// <summary>Counts restores started by <see cref="OnStateChanged"/>, for <see cref="ResumeAutomaticAsync"/>.</summary>
    private int _restoreCount;
    private bool _isDisposed;

    /// <summary>The profile written last, by automation or by the user. Automation doesn't write it again.</summary>
    private Guid? _appliedProfileId;

    /// <summary>What comes back when no rule applies any more (the app closed and there's no schedule).</summary>
    private readonly RestorePoint _restore;

    /// <summary>The engine's state the last time it changed, to know what was in use before a rule took over.</summary>
    private AutomationState _lastState = AutomationState.Idle;

    /// <summary>
    /// The values from before the user's manual choice, for <see cref="ResumeAutomaticAsync"/> when no rule applies.
    /// Dropped when the manual choice ends by itself.
    /// </summary>
    private Dictionary<string, uint>? _manualRestorePoint;

    /// <summary>
    /// The settings of the last profile written while HDR was on that the monitor locks in HDR (picture mode,
    /// brightness...). Written once it's back in SDR: a game that turns HDR on often closes before HDR goes off, and
    /// the settings from before the game would otherwise never come back. Set through <see cref="SetPendingSdr"/>.
    /// </summary>
    private Profile? _pendingSdr;

    /// <summary>What the sun cycle last wrote; null while it isn't driving the monitor (so it writes in full next time).</summary>
    private SunCycleTarget? _sunWritten;

    public MonitorAutomationRunner(MonitorViewModel monitor, AutomationStore store, LocationService location, GlobalHotkeys hotkeys,
        int firstHotkeyId, Dispatcher dispatcher, ILogger logger)
    {
        _monitor = monitor;
        _store = store;
        _location = location;
        _hotkeys = hotkeys;
        _firstHotkeyId = firstHotkeyId;
        _dispatcher = dispatcher;
        _logger = logger;
        _engine.StateChanged += OnEngineStateChanged;
        _wakeTimer.Tick += OnWakeTimerTick;
        _conditionTimer.Tick += OnConditionTimerTick;
        _hotkeys.Pressed += OnHotkeyPressed;
        _location.Changed += OnLocationChanged;
        _monitor.Session.ValueChanged += OnSessionValueChanged;
        _hdrWatchTimer.Tick += OnHdrWatchTimerTick;
        Automation = _store.Get(StoreKey);
        _restore = new RestorePoint(ids => MonitorProfileTarget.Capture(monitor, ids));
    }

    /// <summary>Profiles, rules, the state or the applying status changed.</summary>
    public event EventHandler? Changed;

    /// <summary>A profile was switched with its shortcut (for the on-screen overlay).</summary>
    public event EventHandler<ShortcutFeedback>? ShortcutUsed;

    public MonitorViewModel Monitor => _monitor;

    /// <summary>The first hotkey id of this runner's block, so <see cref="AutomationService"/> can reuse the block later.</summary>
    public int FirstHotkeyId => _firstHotkeyId;

    public MonitorAutomation Automation { get; private set; }

    public AutomationEngine Engine => _engine;

    public AutomationState State => _engine.State;

    /// <summary>The profile in use: chosen by a rule, or picked by the user.</summary>
    public Profile? ActiveProfile => State.ProfileId is { } id ? Automation.FindProfile(id) : null;

    /// <summary>Decide everything but write nothing to the monitor (sample data, screenshots, tests).</summary>
    public bool IsDryRun { get; set; }

    /// <summary>A profile is being written to the monitor.</summary>
    public bool IsApplying { get; private set; }

    /// <summary>The last application that didn't fully work, until the next one or until dismissed.</summary>
    public ProfileApplyResult? LastFailure { get; private set; }

    /// <summary>Where the sun cycle is now, when it's on and the location is known (even while something else wins).</summary>
    public SunCycleTarget? SunTarget { get; private set; }

    /// <summary>The sun cycle is setting brightness and warmth right now.</summary>
    public bool IsSunCycleDriving => _sunWritten is not null;

    /// <summary>Profiles whose shortcut is taken by Windows, another app, or another monitor's profile.</summary>
    public IReadOnlySet<Guid> ShortcutConflicts => _shortcutConflicts;

    /// <summary>Follow the sun or a sunrise or sunset rule needs to know where the user is.</summary>
    public bool NeedsLocation => Automation.SunCycle.IsEnabled || Automation.Rules.Any(rule => rule.IsEnabled && rule.Trigger is SunTrigger);

    /// <summary>A manual choice is in effect, which <see cref="ResumeAutomaticAsync"/> can end.</summary>
    public bool IsManual => State.Reason == AutomationReason.Manual;

    /// <summary>
    /// Profiles and rules are kept per monitor model, so a monitor finds its own again after a restart or a reconnect.
    /// </summary>
    private string StoreKey => _monitor.Session.Id.Model;

    /// <summary>Starts deciding and applying: the current rules' profile is applied at once.</summary>
    public void Start()
    {
        RegisterShortcuts();
        Configure();
        // Configure only reports a change of state; a new monitor needs the current choice applied either way.
        OnStateChanged();
    }

    // ------------------------------------------------------------------ Editing

    /// <summary>Adds the profile, or replaces the one with the same id.</summary>
    public void SaveProfile(Profile profile) => Update(automation => automation with
    {
        Profiles = automation.FindProfile(profile.Id) is null
            ? [.. automation.Profiles, profile]
            : [.. automation.Profiles.Select(existing => existing.Id == profile.Id ? profile : existing)],
    });

    /// <summary>Deletes a profile and the rules that use it.</summary>
    public void DeleteProfile(Guid id) => Update(automation => automation with
    {
        Profiles = [.. automation.Profiles.Where(profile => profile.Id != id)],
        Rules = [.. automation.Rules.Where(rule => rule.ProfileId != id)],
    });

    /// <summary>Adds the rule at the end (lowest priority), or replaces the one with the same id.</summary>
    public void SaveRule(Rule rule) => Update(automation => automation with
    {
        Rules = automation.Rules.Any(existing => existing.Id == rule.Id)
            ? [.. automation.Rules.Select(existing => existing.Id == rule.Id ? rule : existing)]
            : [.. automation.Rules, rule],
    });

    public void SaveSunCycle(SunCycle cycle)
    {
        _sunWritten = null; // New values: write everything again.
        Update(automation => automation with { SunCycle = cycle });
    }

    public void DeleteRule(Guid id) => Update(automation => automation with
    {
        Rules = [.. automation.Rules.Where(rule => rule.Id != id)],
    });

    /// <summary>Moves a rule to <paramref name="index"/> in the priority order.</summary>
    public void MoveRule(Guid id, int index) => Update(automation =>
    {
        var rules = automation.Rules.ToList();
        var rule = rules.Find(rule => rule.Id == id);
        if (rule is null)
        {
            return automation;
        }
        rules.Remove(rule);
        rules.Insert(Math.Clamp(index, 0, rules.Count), rule);
        return automation with { Rules = rules };
    });

    /// <summary>Reads the profiles and rules again after they were replaced (an import).</summary>
    public void Reload()
    {
        Automation = _store.Get(StoreKey);
        _sunWritten = null;
        RegisterShortcuts();
        Configure();
        OnStateChanged();
    }

    /// <summary>The current values of the given settings on the monitor.</summary>
    public Dictionary<string, uint> CaptureCurrent(IEnumerable<string> settingIds) => MonitorProfileTarget.Capture(_monitor, settingIds);

    // ------------------------------------------------------------------ Using

    /// <summary>The user picked a profile: apply it, and let automation wait for the next rule event.</summary>
    public async Task ApplyAsync(Profile profile)
    {
        // Remember what the first manual choice replaces (and what later ones add), to undo it.
        if (State.Reason != AutomationReason.Manual)
        {
            _manualRestorePoint = [];
        }
        if (_manualRestorePoint is not null)
        {
            foreach (var (id, value) in MonitorProfileTarget.Capture(_monitor, profile.Settings.Keys.Where(id => !_manualRestorePoint.ContainsKey(id))))
            {
                _manualRestorePoint[id] = value;
            }
        }

        // While a rule is in charge, its restore point stays: when the rule ends (the game closes), the manual choice
        // ends too and what was in use before the rule comes back. Keep what this profile changes on top.
        _restore.Keep(profile.Settings.Keys);

        _engine.SetManual(profile.Id);
        await ApplyProfileAsync(profile, byAutomation: false);
    }

    /// <summary>
    /// Ends a manual choice now instead of at the next rule event: the profile the rules want is applied, or, when no
    /// rule applies, the settings from before the manual choice come back.
    /// </summary>
    public async Task ResumeAutomaticAsync()
    {
        if (!IsManual)
        {
            return;
        }
        var previous = _manualRestorePoint;
        var restores = _restoreCount;
        _manualRestorePoint = null;
        _appliedProfileId = null; // Apply the rules' profile even if it's the one picked by hand.
        _engine.Resume();
        // When a rule's restore point came back (OnStateChanged), it already covers what the manual choice replaced.
        if (State.Reason == AutomationReason.None && _restoreCount == restores && previous is { Count: > 0 })
        {
            await ApplyProfileAsync(new Profile { Id = Guid.Empty, Name = Strings.Shortcut_PreviousSettings, Settings = previous }, byAutomation: false);
        }
    }

    /// <summary>Pauses automation until <paramref name="until"/>, or until <see cref="Resume"/> when null.</summary>
    public void Pause(DateTimeOffset? until)
    {
        _engine.Pause(until);
        ScheduleWake();
    }

    public void Resume() => _engine.Resume();

    /// <summary>Applies the profile from <see cref="LastFailure"/> again.</summary>
    public Task RetryAsync() =>
        LastFailure is { } failure ? ApplyProfileAsync(failure.Profile, byAutomation: false) : Task.CompletedTask;

    public void DismissFailure()
    {
        LastFailure = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        _wakeTimer.Stop();
        _conditionTimer.Stop();
        _engine.StateChanged -= OnEngineStateChanged;
        _wakeTimer.Tick -= OnWakeTimerTick;
        _conditionTimer.Tick -= OnConditionTimerTick;
        _hotkeys.Pressed -= OnHotkeyPressed;
        _location.Changed -= OnLocationChanged;
        _monitor.Session.ValueChanged -= OnSessionValueChanged;
        _hdrWatchTimer.Stop();
        _hdrWatchTimer.Tick -= OnHdrWatchTimerTick;
        _monitor.PictureModeAfterHdr = null;
        UnregisterShortcuts();
        // A write in flight may still hold the gate; it's never awaited again once this runner is gone.
    }

    // ------------------------------------------------------------------ Internals

    private void Update(Func<MonitorAutomation, MonitorAutomation> change)
    {
        Automation = change(Automation);
        _store.Set(StoreKey, Automation);
        RegisterShortcuts();
        Configure();
        UpdateSunCycle();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => OnStateChanged();

    private void OnWakeTimerTick(object? sender, EventArgs e) => Tick();

    private async void OnConditionTimerTick(object? sender, EventArgs e) => await SampleConditionsAsync();

    private void OnLocationChanged(object? sender, EventArgs e) => Configure();

    private void OnHotkeyPressed(object? sender, int id) => OnHotkey(id);

    private void Configure()
    {
        if (_isDisposed)
        {
            return;
        }
        _engine.Configure(Automation.Rules, Automation.Profiles.Select(profile => profile.Id), _location.Current);
        var hasConditions = Automation.Rules.Any(rule => rule.IsEnabled && rule.Trigger is not ScheduleTrigger);
        if (hasConditions)
        {
            _conditionTimer.Start();
        }
        else
        {
            _conditionTimer.Stop();
            _engine.SetActiveConditions([]);
        }
        ScheduleWake();
    }

    private void Tick()
    {
        _engine.Tick();
        UpdateSunCycle();
        ScheduleWake();
        Changed?.Invoke(this, EventArgs.Empty); // Relative times in the status ("since 18:21") stay current.
    }

    private void ScheduleWake()
    {
        if (_isDisposed)
        {
            return;
        }
        _wakeTimer.Stop();
        var delay = MaximumWakeInterval;
        if (_engine.NextWakeUp is { } next && next - DateTimeOffset.Now < delay)
        {
            delay = next - DateTimeOffset.Now;
        }
        _wakeTimer.Interval = delay > TimeSpan.Zero ? delay + TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(50);
        _wakeTimer.Start();
    }

    private async Task SampleConditionsAsync()
    {
        if (_isSampling || _isDisposed)
        {
            return;
        }

        _isSampling = true;
        try
        {
            var id = _monitor.Session.Id;
            var snapshot = await Task.Run(() => SystemSampler.Capture(WindowsHdr.GetState(id)?.IsEnabled == true));
            if (!_isDisposed)
            {
                _engine.SetActiveConditions(ConditionEvaluator.ActiveRules(Automation.Rules, snapshot));
            }
        }
        finally
        {
            _isSampling = false;
        }
    }

    private void OnStateChanged()
    {
        if (_isDisposed)
        {
            return;
        }
        var state = _engine.State;
        if (state.Reason != AutomationReason.Manual)
        {
            _manualRestorePoint = null;
        }
        var before = _lastState;
        _lastState = state;
        if (_pendingSdr is { } pending && !Wants(state, pending))
        {
            SetPendingSdr(null); // Paused, or something else is in use now: don't write it when HDR goes off.
        }
        if (state.Reason == AutomationReason.Schedule)
        {
            _restore.Discard(); // The schedule's profile is the baseline now; nothing to undo.
        }

        if (state.Reason is AutomationReason.Schedule or AutomationReason.Condition
            && state.ProfileId != _appliedProfileId
            && Automation.FindProfile(state.ProfileId!.Value) is { } profile)
        {
            if (state.Reason == AutomationReason.Condition)
            {
                // A condition rule takes over: remember what's in use, before anything is written.
                _restore.Begin(before, Automation.Profiles);
            }
            _ = ApplyProfileAsync(profile, byAutomation: true);
        }
        else if (state.Reason == AutomationReason.None && _restore.End(Automation.Profiles, Automation.SunCycle.IsEnabled) is { } back)
        {
            _restoreCount++;
            _appliedProfileId = null;
            var name = back.ProfileId is { } id && Automation.FindProfile(id) is { } previous ? previous.Name : Strings.Shortcut_PreviousSettings;
            if (back is { IsManualChoice: true, ProfileId: { } manual })
            {
                _engine.SetManual(manual); // Shown as the profile in use again, as it was before the rule.
            }
            _ = RestoreAsync(back, name);
        }
        UpdateSunCycle();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Moves brightness and warmth along the sun cycle. It runs underneath everything: while a condition rule, a
    /// manual choice or a pause is in charge, or HDR is on (the monitor ignores both there), it steps aside and
    /// writes in full when it takes over again. Otherwise it writes only what changed, so a tweak made in the
    /// middle of the day lasts until the next fade.
    /// </summary>
    private void UpdateSunCycle()
    {
        var cycle = Automation.SunCycle;
        if (!cycle.IsEnabled || _location.Current is not { } location)
        {
            SunTarget = null;
            _sunWritten = null;
            return;
        }

        var night = SunCycleCalculator.NightAmount(cycle, DateTimeOffset.Now, location, TimeZoneInfo.Local);
        var target = SunCycleCalculator.Target(cycle, night);
        SunTarget = target;

        if (_isDisposed || _monitor.IsHdrActive
            || State.Reason is AutomationReason.Condition or AutomationReason.Manual or AutomationReason.Paused)
        {
            _sunWritten = null;
            return;
        }

        var previous = _sunWritten;
        if (previous is { } written && written.Brightness == target.Brightness && written.Kelvin == target.Kelvin)
        {
            return;
        }
        _sunWritten = target;
        _ = WriteSunTargetAsync(target, previous);
    }

    private async Task WriteSunTargetAsync(SunCycleTarget target, SunCycleTarget? previous)
    {
        if (IsDryRun)
        {
            return;
        }
        await _applyGate.WaitAsync();
        _isApplying = true;
        try
        {
            var monitor = _monitor;
            var session = monitor.Session;
            if (target.Brightness is { } brightness && brightness != previous?.Brightness && session.Supports(FeatureCatalog.Brightness))
            {
                await session.WriteAsync(FeatureCatalog.Brightness, Math.Min(brightness, monitor[FeatureCatalog.Brightness]!.Maximum));
            }

            if (target.Kelvin is { } kelvin && kelvin != previous?.Kelvin && AutomationService.SupportsSunWarmth(monitor))
            {
                if (monitor[FeatureCatalog.ColorTemperature] is { } temperature && temperature.Value != CustomColorTemperature)
                {
                    await session.WriteAsync(FeatureCatalog.ColorTemperature, CustomColorTemperature);
                }
                var (red, green, blue) = ColorTemperature.Gains(kelvin);
                await Task.WhenAll(
                    WriteGainAsync(monitor, FeatureCatalog.RedGain, red),
                    WriteGainAsync(monitor, FeatureCatalog.GreenGain, green),
                    WriteGainAsync(monitor, FeatureCatalog.BlueGain, blue));
            }
        }
        finally
        {
            _isApplying = false;
            _applyGate.Release();
        }
    }

    private static Task<FeatureValue> WriteGainAsync(MonitorViewModel monitor, RangeFeature gain, double fraction) =>
        monitor.Session.WriteAsync(gain, (uint)Math.Round(fraction * (monitor[gain]?.Maximum ?? 100)));

    private async Task ApplyProfileAsync(Profile profile, bool byAutomation)
    {
        if (_isDisposed)
        {
            return;
        }

        _appliedProfileId = profile.Id == Guid.Empty ? null : profile.Id;
        var applyId = ++_applyCount;
        if (IsDryRun)
        {
            return;
        }

        // A time or sun rule's profile leaves brightness and warmth to the sun cycle.
        if (byAutomation && State.Reason == AutomationReason.Schedule && Automation.SunCycle is { IsEnabled: true } cycle)
        {
            var skipped = (cycle.ControlsBrightness ? SunBrightnessSettings : []).Concat(cycle.ControlsWarmth ? SunWarmthSettings : []).ToHashSet();
            profile = profile with { Settings = profile.Settings.Where(setting => !skipped.Contains(setting.Key)).ToDictionary() };
        }

        // This write replaces whatever an earlier one held back. If the monitor leaves HDR while it's queued, come back
        // in its picture mode, not the one from before HDR.
        SetPendingSdr(null);
        _monitor.PictureModeAfterHdr = profile.Settings.TryGetValue(FeatureCatalog.PictureMode.Id, out var mode) ? mode : null;
        Profile? heldBack = null;

        await _applyGate.WaitAsync();
        try
        {
            if (byAutomation)
            {
                // Remember what automation is about to change, the first time it changes each setting.
                _restore.Keep(profile.Settings.Keys);
            }

            _isApplying = true;
            IsApplying = true;
            Changed?.Invoke(this, EventArgs.Empty);
            // A game turns Windows HDR on and off without the view model noticing: read it again before deciding what
            // the monitor locks. Leaving HDR also puts the SDR picture mode back here, inside this write.
            await _monitor.RefreshAsync([]);
            _logger.LogInformation("Applying {Profile} to {Monitor} ({Reason})", profile.Name, _monitor.Name, byAutomation ? State.Reason : "picked");
            var result = await ProfileApplier.ApplyAsync(profile, new MonitorProfileTarget(_monitor));
            if (result.HeldBackInHdr.Count > 0 && Wants(State, profile))
            {
                heldBack = profile with { Settings = result.HeldBackInHdr };
            }
            LastFailure = result.Succeeded ? null : result;
            if (!result.Succeeded)
            {
                _logger.LogWarning("{Profile} applied to {Monitor}, except {Settings}", profile.Name, _monitor.Name,
                    string.Join(", ", result.Failed.Select(setting => setting.Name)));
            }
        }
        finally
        {
            if (applyId == _applyCount)
            {
                SetPendingSdr(heldBack); // A newer write, already queued, decides instead.
            }
            _isApplying = false;
            IsApplying = false;
            _applyGate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Writes what a rule's end puts back, then tells <see cref="_restore"/> it's on the monitor.</summary>
    private async Task RestoreAsync(RestoreAction back, string name)
    {
        try
        {
            await ApplyProfileAsync(new Profile { Id = back.ProfileId ?? Guid.Empty, Name = name, Settings = back.Settings }, byAutomation: false);
        }
        finally
        {
            _restore.Written(back);
        }
    }

    /// <summary>The state still wants <paramref name="profile"/> (a profile, or Guid.Empty for previous settings).</summary>
    private static bool Wants(AutomationState state, Profile profile) =>
        state.Reason != AutomationReason.Paused && state.ProfileId == (profile.Id == Guid.Empty ? null : profile.Id);

    /// <summary>
    /// Holds back <paramref name="pending"/> for SDR, or nothing. While something is held back, Windows HDR is watched,
    /// and the monitor comes back from HDR in the held-back picture mode rather than the one from before HDR.
    /// </summary>
    private void SetPendingSdr(Profile? pending)
    {
        _pendingSdr = pending;
        _monitor.PictureModeAfterHdr = pending?.Settings.TryGetValue(FeatureCatalog.PictureMode.Id, out var mode) == true ? mode : null;
        if (pending is not null && !_isDisposed)
        {
            _hdrWatchTimer.Start();
        }
        else
        {
            _hdrWatchTimer.Stop();
        }
    }

    /// <summary>Checks whether the monitor left HDR, and then writes what was held back while it was on.</summary>
    private async void OnHdrWatchTimerTick(object? sender, EventArgs e)
    {
        if (_isCheckingHdr || _isDisposed || _pendingSdr is not { } pending)
        {
            return;
        }
        _isCheckingHdr = true;
        try
        {
            var id = _monitor.Session.Id;
            if (await Task.Run(() => WindowsHdr.GetState(id)?.IsEnabled != false))
            {
                return; // Still in HDR, or unknown.
            }
            // The monitor reports stale values right after the signal changes.
            await Task.Delay(SdrSettleTime);
            if (_isDisposed || _pendingSdr != pending)
            {
                return;
            }
            _logger.LogInformation("{Monitor} left HDR: writing what {Profile} couldn't change in HDR", _monitor.Name, pending.Name);
            await ApplyProfileAsync(pending, byAutomation: false);
        }
        catch (Exception exception) when (exception is DdcException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(exception, "Couldn't write what {Profile} held back in HDR to {Monitor}", pending.Name, _monitor.Name);
        }
        finally
        {
            _isCheckingHdr = false;
        }
    }

    /// <summary>
    /// The user changed a setting that the active profile includes: that's a manual choice, so automation stops
    /// enforcing the profile until the next rule event. Raised on the DDC thread for our own writes too; those are
    /// recognized by <see cref="_isApplying"/>, which is read before switching threads.
    /// </summary>
    private void OnSessionValueChanged(object? sender, FeatureValueChangedEventArgs e)
    {
        if (e.Value.Status != FeatureStatus.Pending || _isApplying)
        {
            return;
        }
        var featureId = e.Value.Feature.Id;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_isDisposed
                && State.Reason is AutomationReason.Schedule or AutomationReason.Condition
                && ActiveProfile is { } profile && profile.Settings.ContainsKey(featureId))
            {
                // The restore point stays, so the settings from before the rule still come back when it ends.
                _engine.SetManual(profile.Id);
            }
        });
    }

    private void UnregisterShortcuts()
    {
        foreach (var id in _hotkeyProfiles.Keys)
        {
            _hotkeys.Unregister(id);
        }
        _hotkeyProfiles.Clear();
    }

    private void RegisterShortcuts()
    {
        UnregisterShortcuts();
        _shortcutConflicts.Clear();

        var nextId = _firstHotkeyId;
        foreach (var profile in Automation.Profiles.Where(profile => profile.Shortcut is not null).Take(HotkeyIdsPerMonitor))
        {
            var shortcut = profile.Shortcut!;
            var id = nextId++;
            if (_hotkeys.Register(id, (ModifierKeys)shortcut.Modifiers, KeyInterop.KeyFromVirtualKey(shortcut.VirtualKey)))
            {
                _hotkeyProfiles[id] = profile.Id;
            }
            else
            {
                _shortcutConflicts.Add(profile.Id);
                _logger.LogWarning("The shortcut for {Profile} on {Monitor} is taken", profile.Name, _monitor.Name);
            }
        }
    }

    /// <summary>
    /// A profile's shortcut applies it; pressed again while that profile is the manual choice, it goes back to
    /// automatic.
    /// </summary>
    private async void OnHotkey(int id)
    {
        if (_isDisposed || !_hotkeyProfiles.TryGetValue(id, out var profileId) || Automation.FindProfile(profileId) is not { } profile)
        {
            return;
        }

        if (IsManual && State.ProfileId == profile.Id)
        {
            // The state changes at once; writing to the monitor takes longer, so confirm before waiting for it.
            var resuming = ResumeAutomaticAsync();
            ShortcutUsed?.Invoke(this, ActiveProfile is { } automatic
                ? new ShortcutFeedback("", Loc.Format(Strings.Shortcut_Automatic, automatic.Name))
                : new ShortcutFeedback("", Strings.Shortcut_PreviousSettings));
            await resuming;
            return;
        }

        ShortcutUsed?.Invoke(this, new ShortcutFeedback(profile.Glyph, profile.Name));
        await ApplyAsync(profile);
    }
}
