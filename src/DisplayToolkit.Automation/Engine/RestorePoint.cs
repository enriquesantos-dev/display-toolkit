using DisplayToolkit.Automation.Profiles;

namespace DisplayToolkit.Automation.Engine;

/// <summary>
/// What to put back when a condition rule stops being in charge of a monitor (the app it waits for closed and no
/// schedule applies), so a rule like "while Call of Duty is open" undoes itself. Pure logic: the host reads the
/// monitor through the delegate given here and does the writing.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>When a rule takes over, the profile in use is remembered: the one picked by hand, or else one whose every
/// setting matches the monitor.</item>
/// <item>The first time each setting is changed (by the rule, or by the user while the rule is in charge), its value
/// from before is kept.</item>
/// <item>At the end, the kept values come back, together with the remembered profile's other settings. Without one,
/// the kept values come back alone.</item>
/// <item>If a rule takes over again before that was written, it starts from the same point: the monitor still shows
/// the previous rule's settings then, and would be mistaken for what was in use.</item>
/// </list>
/// Not thread-safe: call it from one thread.
/// </remarks>
public sealed class RestorePoint
{
    private readonly Func<IEnumerable<string>, IReadOnlyDictionary<string, uint>> _readCurrent;
    private Dictionary<string, uint>? _values;
    private (Guid Id, bool WasPicked)? _profile;

    /// <summary>The last <see cref="End"/>, until the host reports it written.</summary>
    private (RestoreAction Action, Dictionary<string, uint> Values, (Guid Id, bool WasPicked)? Profile)? _unwritten;

    /// <param name="readCurrent">
    /// The monitor's current values of the given setting ids, leaving out those not known right now.
    /// </param>
    public RestorePoint(Func<IEnumerable<string>, IReadOnlyDictionary<string, uint>> readCurrent)
    {
        ArgumentNullException.ThrowIfNull(readCurrent);
        _readCurrent = readCurrent;
    }

    /// <summary>A rule is in charge and there is something to come back to.</summary>
    public bool IsActive => _values is not null;

    /// <summary>The setting values kept so far.</summary>
    public IReadOnlyDictionary<string, uint> Values => _values ?? [];

    /// <summary>
    /// A condition rule is about to apply its profile. The first time, remembers the profile in use in
    /// <paramref name="before"/> (the state before the rule took over), reading the monitor before anything is written.
    /// </summary>
    public void Begin(AutomationState before, IReadOnlyList<Profile> profiles)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(profiles);
        if (_values is not null)
        {
            return;
        }
        if (_unwritten is var (_, values, profile))
        {
            // The previous rule's settings haven't been put back yet: start from where it started.
            _values = values;
            _profile = profile;
            _unwritten = null;
            return;
        }
        _values = [];
        _profile = ProfileInUse(before, profiles);
    }

    /// <summary>
    /// Settings are about to be written while a rule is in charge: keeps the values of those not kept yet. Does
    /// nothing otherwise.
    /// </summary>
    public void Keep(IEnumerable<string> settingIds)
    {
        ArgumentNullException.ThrowIfNull(settingIds);
        if (_values is null)
        {
            return;
        }
        foreach (var (id, value) in _readCurrent(settingIds.Where(id => !_values.ContainsKey(id))))
        {
            _values[id] = value;
        }
    }

    /// <summary>
    /// Forgets everything without putting anything back: a schedule rule set the baseline, which stays until something
    /// else changes it.
    /// </summary>
    public void Discard()
    {
        _values = null;
        _profile = null;
        _unwritten = null;
    }

    /// <summary>
    /// No rule applies any more: what to write, or null when there's nothing to put back. Call
    /// <see cref="Written"/> once it's written.
    /// </summary>
    /// <param name="profiles">The profiles now; a remembered profile that was deleted meanwhile is left out.</param>
    /// <param name="isSunCycleOn">
    /// The sun cycle is on. A profile recognized by its values (rather than picked) isn't made a manual choice then,
    /// which would stop the cycle.
    /// </param>
    public RestoreAction? End(IReadOnlyList<Profile> profiles, bool isSunCycleOn)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (_values is not { } values)
        {
            return null;
        }
        var remembered = _profile;
        _values = null;
        _profile = null;

        RestoreAction? action = null;
        if (remembered is var (id, wasPicked) && profiles.FirstOrDefault(profile => profile.Id == id) is { } profile)
        {
            // What was on the monitor wins over the profile's stored values: the user may have changed some after
            // picking it.
            var settings = new Dictionary<string, uint>(profile.Settings);
            foreach (var (setting, value) in values)
            {
                settings[setting] = value;
            }
            action = new RestoreAction(profile.Id, settings, IsManualChoice: wasPicked || !isSunCycleOn);
        }
        else if (values.Count > 0)
        {
            action = new RestoreAction(null, values, IsManualChoice: false);
        }
        _unwritten = action is null ? null : (action, values, remembered);
        return action;
    }

    /// <summary><paramref name="action"/>, from <see cref="End"/>, has been written to the monitor.</summary>
    public void Written(RestoreAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_unwritten is { } unwritten && ReferenceEquals(unwritten.Action, action))
        {
            _unwritten = null;
        }
    }

    private (Guid Id, bool WasPicked)? ProfileInUse(AutomationState state, IReadOnlyList<Profile> profiles)
    {
        if (state.Reason == AutomationReason.Manual && state.ProfileId is { } picked && profiles.Any(profile => profile.Id == picked))
        {
            return (picked, true);
        }
        if (state.Reason is not (AutomationReason.None or AutomationReason.Manual))
        {
            return null; // Another rule was in charge, or automation was paused.
        }
        foreach (var profile in profiles.Where(profile => profile.Settings.Count > 0))
        {
            var current = _readCurrent(profile.Settings.Keys);
            if (profile.Settings.All(setting => current.TryGetValue(setting.Key, out var value) && value == setting.Value))
            {
                return (profile.Id, false);
            }
        }
        return null;
    }
}

/// <summary>What to write when a rule stops being in charge.</summary>
/// <param name="ProfileId">The profile that comes back, or null when only the values from before come back.</param>
/// <param name="Settings">Everything to write: the values from before and the profile's other settings.</param>
/// <param name="IsManualChoice">Show the profile as in use, as a manual choice, until the next rule event.</param>
public sealed record RestoreAction(Guid? ProfileId, IReadOnlyDictionary<string, uint> Settings, bool IsManualChoice);
