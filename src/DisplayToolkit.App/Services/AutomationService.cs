using System.Windows.Threading;
using DisplayToolkit.App.ViewModels;
using DisplayToolkit.Automation.Engine;
using DisplayToolkit.Automation.Profiles;
using DisplayToolkit.Automation.Rules;
using DisplayToolkit.Automation.Storage;
using DisplayToolkit.Automation.Sun;
using DisplayToolkit.Core.Features;
using DisplayToolkit.Core.Monitors;
using Microsoft.Extensions.Logging;

namespace DisplayToolkit.App.Services;

/// <summary>
/// Runs automation for every connected monitor at once: one <see cref="MonitorAutomationRunner"/> per monitor, each
/// with its own profiles, rules, sun cycle and shortcuts. The members below (profiles, rules, state, applying) are
/// those of the monitor the UI shows, <see cref="MonitorContext.Current"/>, so pages and quick settings edit that
/// monitor's automation while the others keep running. Pausing pauses every monitor. Lives on the UI thread; all
/// events are raised there.
/// </summary>
internal sealed class AutomationService : IDisposable
{
    /// <summary>The location is asked for again after this long, for laptops that travel.</summary>
    private static readonly TimeSpan LocationRefreshInterval = TimeSpan.FromHours(6);

    /// <summary>Profile shortcuts use hotkey ids from here up; the app's own shortcuts use lower ones.</summary>
    private const int FirstProfileHotkeyId = 100;

    /// <summary>The <see cref="FeatureCatalog.ColorTemperature"/> value that lets the RGB gains set the white point.</summary>
    private const uint CustomColorTemperature = 11;

    private readonly MonitorContext _context;
    private readonly AutomationStore _store;
    private readonly LocationService _location;
    private readonly GlobalHotkeys _hotkeys;
    private readonly Dispatcher _dispatcher;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<AutomationService> _logger;
    private readonly DispatcherTimer _locationTimer = new() { Interval = LocationRefreshInterval };
    private readonly Dictionary<MonitorSession, MonitorAutomationRunner> _runners = [];

    /// <summary>Stands in while no monitor is connected, so the UI always has an engine to describe.</summary>
    private readonly AutomationEngine _idleEngine = new(TimeProvider.System);

    private MonitorAutomationRunner? _current;
    private bool _isDryRun;
    private bool _locationAsked;

    public AutomationService(MonitorContext context, AutomationStore store, LocationService location, GlobalHotkeys hotkeys, Dispatcher dispatcher,
        ILoggerFactory loggerFactory)
    {
        _context = context;
        _store = store;
        _location = location;
        _hotkeys = hotkeys;
        _dispatcher = dispatcher;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<AutomationService>();
        _locationTimer.Tick += (_, _) => RefreshLocationIfNeeded(again: true);
    }

    /// <summary>The shown monitor's profiles, rules, state or applying status changed, or another monitor was shown.</summary>
    public event EventHandler? Changed;

    /// <summary>A profile was switched with its shortcut, on any monitor (for the on-screen overlay).</summary>
    public event EventHandler<ShortcutFeedback>? ShortcutUsed;

    /// <summary>The shown monitor's profiles, rules and sun cycle.</summary>
    public MonitorAutomation Automation => _current?.Automation ?? MonitorAutomation.Empty;

    public IReadOnlyList<Profile> Profiles => Automation.Profiles;

    public IReadOnlyList<Rule> Rules => Automation.Rules;

    public AutomationEngine Engine => _current?.Engine ?? _idleEngine;

    public AutomationState State => Engine.State;

    /// <summary>The profile in use on the shown monitor: chosen by a rule, or picked by the user.</summary>
    public Profile? ActiveProfile => _current?.ActiveProfile;

    public MonitorViewModel? Monitor => _current?.Monitor;

    /// <summary>Every monitor's automation, in the order Windows lists the monitors.</summary>
    public IReadOnlyList<MonitorAutomationRunner> Runners =>
        [.. _context.Monitors.Select(session => _runners.GetValueOrDefault(session)).OfType<MonitorAutomationRunner>()];

    /// <summary>Some monitor has rules, so pausing means something.</summary>
    public bool HasRulesOnAnyMonitor => _runners.Values.Any(runner => runner.Automation.Rules.Count > 0);

    /// <summary>
    /// Decide everything but write nothing to the monitors: for sample data (screenshots, tests), whose rules must not
    /// touch the real monitors.
    /// </summary>
    public bool IsDryRun
    {
        get => _isDryRun;
        set
        {
            _isDryRun = value;
            foreach (var runner in _runners.Values)
            {
                runner.IsDryRun = value;
            }
        }
    }

    /// <summary>A profile is being written to the shown monitor.</summary>
    public bool IsApplying => _current?.IsApplying == true;

    /// <summary>The shown monitor's last application that didn't fully work, until the next one or until dismissed.</summary>
    public ProfileApplyResult? LastFailure => _current?.LastFailure;

    /// <summary>Where the shown monitor's sun cycle is now, when it's on and the location is known.</summary>
    public SunCycleTarget? SunTarget => _current?.SunTarget;

    /// <summary>The sun cycle is setting the shown monitor's brightness and warmth right now.</summary>
    public bool IsSunCycleDriving => _current?.IsSunCycleDriving == true;

    /// <summary>The shown monitor's profiles whose shortcut is taken by Windows, another app or another monitor.</summary>
    public IReadOnlySet<Guid> ShortcutConflicts => _current?.ShortcutConflicts ?? new HashSet<Guid>();

    /// <summary>A manual choice is in effect on the shown monitor, which <see cref="ResumeAutomaticAsync"/> can end.</summary>
    public bool IsManual => _current?.IsManual == true;

    public void Start()
    {
        _context.Changed += (_, _) => SyncRunners();
        SyncRunners();
        _locationTimer.Start();
        RefreshLocationIfNeeded();
    }

    /// <summary>Follow the sun or a sunrise or sunset rule, on any monitor, needs to know where the user is.</summary>
    public bool NeedsLocation => _runners.Values.Any(runner => runner.NeedsLocation);

    /// <summary>
    /// Asks Windows for the location only once something needs it (and the user chose Windows location in Settings),
    /// so people who don't use the sun features never see Windows' location prompts. Then again every few hours.
    /// </summary>
    private void RefreshLocationIfNeeded(bool again = false)
    {
        if (NeedsLocation && (again || !_locationAsked))
        {
            _locationAsked = true;
            _ = _location.RefreshAsync();
        }
    }

    /// <summary>
    /// Whether the sun cycle can set warmth: through the RGB gains, which need the Custom color temperature when the
    /// monitor has color temperature presets.
    /// </summary>
    public static bool SupportsSunWarmth(MonitorViewModel monitor) =>
        monitor[FeatureCatalog.RedGain] is not null && monitor[FeatureCatalog.GreenGain] is not null && monitor[FeatureCatalog.BlueGain] is not null
        && (monitor[FeatureCatalog.ColorTemperature] is not { } temperature || temperature.Options.Any(option => option.Value == CustomColorTemperature));

    /// <summary>The profile settings this monitor has.</summary>
    public static IEnumerable<ProfileSetting> SettingsFor(MonitorViewModel monitor) =>
        ProfileSettings.All.Where(setting => setting.Feature is null ? monitor.WindowsHdr is not null : monitor.Session.Supports(setting.Feature));

    // ------------------------------------------------------------------ Editing (the shown monitor)

    public void SaveProfile(Profile profile) => _current?.SaveProfile(profile);

    public void DeleteProfile(Guid id) => _current?.DeleteProfile(id);

    public void SaveRule(Rule rule) => _current?.SaveRule(rule);

    public void SaveSunCycle(SunCycle cycle) => _current?.SaveSunCycle(cycle);

    public void DeleteRule(Guid id) => _current?.DeleteRule(id);

    public void MoveRule(Guid id, int index) => _current?.MoveRule(id, index);

    /// <summary>Reads every monitor's profiles and rules again after they were replaced (an import).</summary>
    public void Reload()
    {
        foreach (var runner in _runners.Values)
        {
            runner.Reload();
        }
        RefreshLocationIfNeeded();
    }

    /// <summary>The current values of the given settings on the shown monitor.</summary>
    public Dictionary<string, uint> CaptureCurrent(IEnumerable<string> settingIds) => _current?.CaptureCurrent(settingIds) ?? [];

    // ------------------------------------------------------------------ Using

    /// <summary>The user picked a profile of the shown monitor: apply it, and let its automation wait for the next rule event.</summary>
    public Task ApplyAsync(Profile profile) => _current?.ApplyAsync(profile) ?? Task.CompletedTask;

    /// <summary>Ends the shown monitor's manual choice now instead of at the next rule event.</summary>
    public Task ResumeAutomaticAsync() => _current?.ResumeAutomaticAsync() ?? Task.CompletedTask;

    /// <summary>Pauses automation on every monitor for <paramref name="duration"/>, or until <see cref="Resume"/> when null.</summary>
    public void Pause(TimeSpan? duration) => PauseAll(duration is { } value ? DateTimeOffset.Now + value : null);

    /// <summary>Pauses every monitor until 06:00 tomorrow (or today, if it isn't 06:00 yet).</summary>
    public void PauseUntilMorning()
    {
        var now = DateTimeOffset.Now;
        var morning = new DateTimeOffset(now.Date.AddHours(6), now.Offset);
        PauseAll(morning > now ? morning : morning.AddDays(1));
    }

    /// <summary>Resumes automation on every monitor.</summary>
    public void Resume()
    {
        foreach (var runner in _runners.Values)
        {
            runner.Resume();
        }
    }

    /// <summary>Applies the shown monitor's failed profile again.</summary>
    public Task RetryAsync() => _current?.RetryAsync() ?? Task.CompletedTask;

    public void DismissFailure() => _current?.DismissFailure();

    public void Dispose()
    {
        _locationTimer.Stop();
        foreach (var runner in _runners.Values)
        {
            runner.Dispose();
        }
        _runners.Clear();
    }

    // ------------------------------------------------------------------ Internals

    private void PauseAll(DateTimeOffset? until)
    {
        foreach (var runner in _runners.Values)
        {
            runner.Pause(until);
        }
    }

    /// <summary>
    /// Starts automation for monitors that connected, stops it for those that left, and follows the monitor the UI
    /// shows.
    /// </summary>
    private void SyncRunners()
    {
        var monitors = _context.All;
        foreach (var (session, runner) in _runners.Where(pair => monitors.All(monitor => monitor.Session != pair.Key)).ToList())
        {
            _logger.LogInformation("Stopping automation for {Monitor}", runner.Monitor.Name);
            runner.Changed -= OnRunnerChanged;
            runner.ShortcutUsed -= OnRunnerShortcutUsed;
            runner.Dispose();
            _runners.Remove(session);
        }

        var started = new List<MonitorAutomationRunner>();
        foreach (var monitor in monitors.Where(monitor => !_runners.ContainsKey(monitor.Session)))
        {
            var runner = new MonitorAutomationRunner(monitor, _store, _location, _hotkeys, NextFreeHotkeyBlock(), _dispatcher,
                _loggerFactory.CreateLogger<MonitorAutomationRunner>()) { IsDryRun = _isDryRun };
            runner.Changed += OnRunnerChanged;
            runner.ShortcutUsed += OnRunnerShortcutUsed;
            _runners[monitor.Session] = runner;
            started.Add(runner);
            _logger.LogInformation("Starting automation for {Monitor}", monitor.Name);
        }

        var current = _context.Current is { } shown ? _runners.GetValueOrDefault(shown.Session) : null;
        var switched = current != _current;
        _current = current;

        // Start after _current is set, so the first state change of the shown monitor reaches the UI.
        foreach (var runner in started)
        {
            runner.Start();
        }
        if (started.Count > 0)
        {
            RefreshLocationIfNeeded();
        }
        if (switched)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The lowest block of hotkey ids no running monitor uses, so reconnecting monitors don't use up ids.</summary>
    private int NextFreeHotkeyBlock()
    {
        var used = _runners.Values.Select(runner => runner.FirstHotkeyId).ToHashSet();
        var first = FirstProfileHotkeyId;
        while (used.Contains(first))
        {
            first += MonitorAutomationRunner.HotkeyIdsPerMonitor;
        }
        return first;
    }

    private void OnRunnerChanged(object? sender, EventArgs e)
    {
        RefreshLocationIfNeeded();
        if (sender == _current)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>With several monitors, the overlay says which one the shortcut changed.</summary>
    private void OnRunnerShortcutUsed(object? sender, ShortcutFeedback feedback)
    {
        if (sender is MonitorAutomationRunner runner && _runners.Count > 1)
        {
            feedback = feedback with { Text = $"{_context.NameOf(runner.Monitor.Session)}: {feedback.Text}" };
        }
        ShortcutUsed?.Invoke(this, feedback);
    }
}

/// <summary>What the on-screen overlay shows after a shortcut.</summary>
/// <param name="Glyph">A Segoe Fluent Icons glyph, or short text such as "HDR".</param>
/// <param name="Level">For levels such as brightness: how full the bar is, from 0 to 1.</param>
public sealed record ShortcutFeedback(string Glyph, string Text, double? Level = null);
