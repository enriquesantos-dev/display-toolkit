using System.Globalization;
using System.Windows.Input;
using DisplayToolkit.Automation.Engine;
using DisplayToolkit.Automation.Profiles;
using DisplayToolkit.Automation.Rules;
using DisplayToolkit.Automation.Storage;
using DisplayToolkit.Automation.Sun;

namespace DisplayToolkit.App.ViewModels.Automation;

/// <summary>The words for automation: status lines, rule sentences and shortcut names (design spec §4.2, §5.6).</summary>
internal static class AutomationText
{
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>The footer and day strip status, such as "Night since sunset, 18:21". Empty when there's nothing to say.</summary>
    public static string Status(AutomationEngine engine, MonitorAutomation automation)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(automation);
        var state = engine.State;
        var profile = state.ProfileId is { } id ? automation.FindProfile(id)?.Name : null;

        return state.Reason switch
        {
            AutomationReason.Paused => engine.PausedUntil is { } until
                ? Loc.Format(Strings.AutomationText_PausedUntil, Time(until))
                : Strings.AutomationText_Paused,
            AutomationReason.Manual when automation.Rules.Any(rule => rule.IsEnabled) =>
                Loc.Format(Strings.AutomationText_ManualResumes, Resumes(engine)),
            AutomationReason.Manual => string.Empty,
            AutomationReason.Schedule when state.Rule?.Trigger is SunTrigger sun =>
                Loc.Format(Strings.AutomationText_ProfileSinceSunEvent, profile, SunEventName(sun.Event), Time(state.Since!.Value)),
            AutomationReason.Schedule => Loc.Format(Strings.AutomationText_ProfileSinceTime, profile, Time(state.Since!.Value)),
            AutomationReason.Condition => Loc.Format(Strings.AutomationText_ProfileWhile, profile, While(state.Rule!.Trigger)),
            _ => string.Empty,
        };
    }

    /// <summary>A rule as a sentence: "A game is running in full screen", "30 min before sunset", "Weekdays at 08:00".</summary>
    public static string Title(Trigger trigger) => trigger switch
    {
        AppTrigger app => Loc.Format(Strings.AutomationText_AppIsOpen, app.DisplayName),
        FullscreenGameTrigger => Strings.AutomationText_GameInFullScreen,
        PowerTrigger { Source: PowerSource.Battery } => Strings.AutomationText_WhenOnBattery,
        PowerTrigger => Strings.AutomationText_WhenPluggedIn,
        HdrTrigger { IsOn: true } => Strings.AutomationText_WhenHdrOn,
        HdrTrigger => Strings.AutomationText_WhenHdrOff,
        TimeTrigger time => Loc.Format(Strings.AutomationText_DaysAtTime, DaysName(time.Days), Time(time.Time)),
        SunTrigger sun => SunTitle(sun),
        _ => string.Empty,
    };

    /// <summary>The second line of a rule: when it next runs, or what ends it.</summary>
    public static string Description(Rule rule, GeoCoordinate? location)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rule.IsEnabled)
        {
            return Strings.AutomationText_TurnedOff;
        }

        return rule.Trigger switch
        {
            AppTrigger app => Loc.Format(Strings.AutomationText_EndsWhenAppCloses, app.DisplayName),
            FullscreenGameTrigger => Strings.AutomationText_EndsWhenGameCloses,
            PowerTrigger { Source: PowerSource.Battery } => Strings.AutomationText_EndsWhenPluggedIn,
            PowerTrigger => Strings.AutomationText_EndsWhenUnplugged,
            HdrTrigger { IsOn: true } => Strings.AutomationText_EndsWhenHdrOff,
            HdrTrigger => Strings.AutomationText_EndsWhenHdrOn,
            SunTrigger when location is null => Strings.AutomationText_NeedsLocation,
            ScheduleTrigger schedule => NextOccurrence(schedule, location) is { } next ? Moment(next) : Strings.AutomationText_NotInNextWeek,
            _ => string.Empty,
        };
    }

    /// <summary>The short trigger name under a profile in the profile list: "Sunset rule", "Ctrl + Alt + 4".</summary>
    public static string ProfileSubtitle(Profile profile, IEnumerable<Rule> rules)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Shortcut is { } shortcut)
        {
            return Shortcut(shortcut);
        }

        return rules.FirstOrDefault(rule => rule.IsEnabled && rule.ProfileId == profile.Id)?.Trigger switch
        {
            null => Strings.AutomationText_NoRuleOrShortcut,
            AppTrigger app => Loc.Format(Strings.AutomationText_WhileAppIsOpen, app.DisplayName),
            FullscreenGameTrigger => Strings.AutomationText_FullScreenGames,
            PowerTrigger { Source: PowerSource.Battery } => Strings.AutomationText_OnBattery,
            PowerTrigger => Strings.AutomationText_PluggedIn,
            HdrTrigger { IsOn: true } => Strings.AutomationText_HdrOn,
            HdrTrigger => Strings.AutomationText_HdrOff,
            TimeTrigger time => Loc.Format(Strings.AutomationText_TimeRule, Time(time.Time)),
            SunTrigger { Event: SunEvent.Sunrise } => Strings.AutomationText_SunriseRule,
            SunTrigger => Strings.AutomationText_SunsetRule,
            _ => string.Empty,
        };
    }

    /// <summary>"Ctrl + Alt + 4".</summary>
    public static string Shortcut(Shortcut shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        return string.Join(" + ", ShortcutKeys(shortcut));
    }

    /// <summary>The keys of a shortcut, each on its own keycap: ["Ctrl", "Alt", "4"].</summary>
    public static IReadOnlyList<string> ShortcutKeys(Shortcut shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        var keys = new List<string>();
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Windows))
        {
            keys.Add("Win");
        }
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Control))
        {
            keys.Add("Ctrl");
        }
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Alt))
        {
            keys.Add("Alt");
        }
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Shift))
        {
            keys.Add("Shift");
        }
        keys.Add(KeyName(KeyInterop.KeyFromVirtualKey(shortcut.VirtualKey)));
        return keys;
    }

    public static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(Culture),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {(int)(key - Key.NumPad0)}",
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.Prior => "Page Up",
        Key.Next => "Page Down",
        _ => key.ToString(),
    };

    public static string Time(TimeOnly time) => time.ToString("t", Culture);

    public static string Time(DateTimeOffset moment) => moment.ToLocalTime().ToString("t", Culture);

    /// <summary>"Today at 18:21", "Tomorrow at 07:14", "Monday at 08:00".</summary>
    public static string Moment(DateTimeOffset moment)
    {
        var local = moment.ToLocalTime();
        var days = (DateOnly.FromDateTime(local.DateTime).DayNumber - DateOnly.FromDateTime(DateTime.Now).DayNumber) switch
        {
            0 => Strings.AutomationText_Today,
            1 => Strings.AutomationText_Tomorrow,
            _ => Loc.Capitalize(Loc.DayNames.GetDayName(local.DayOfWeek)),
        };
        return Loc.Format(Strings.AutomationText_DaysAtTime, days, Time(local));
    }

    public static string DaysName(Days days) => days switch
    {
        Days.Every => Strings.AutomationText_EveryDay,
        Days.Weekdays => Strings.AutomationText_Weekdays,
        Days.Weekends => Strings.AutomationText_Weekends,
        _ => string.Join(", ", Enum.GetValues<DayOfWeek>()
            .OrderBy(day => ((int)day + 6) % 7) // Monday first
            .Where(day => days.Includes(day))
            .Select(day => Loc.DayNames.GetAbbreviatedDayName(day))),
    };

    private static string SunTitle(SunTrigger sun)
    {
        var name = SunEventName(sun.Event);
        var moment = sun.OffsetMinutes switch
        {
            0 => Loc.Format(Strings.AutomationText_AtSunEvent, name),
            < 0 => Loc.Format(Strings.AutomationText_BeforeSunEvent, Duration(-sun.OffsetMinutes), name),
            _ => Loc.Format(Strings.AutomationText_AfterSunEvent, Duration(sun.OffsetMinutes), name),
        };
        return sun.Days == Days.Every ? moment : $"{moment}, {DaysName(sun.Days).ToLower(Culture)}";
    }

    private static string Duration(int minutes) => minutes switch
    {
        < 60 => $"{minutes} min",
        _ when minutes % 60 == 0 => $"{minutes / 60} h",
        _ => $"{minutes / 60} h {minutes % 60} min",
    };

    private static string SunEventName(SunEvent sunEvent) =>
        sunEvent == SunEvent.Sunrise ? Strings.AutomationText_SunriseLower : Strings.AutomationText_SunsetLower;

    private static string While(Trigger trigger) => trigger switch
    {
        AppTrigger app => Loc.Format(Strings.AutomationText_WhileAppRuns, app.DisplayName),
        FullscreenGameTrigger => Strings.AutomationText_WhileGameRuns,
        PowerTrigger { Source: PowerSource.Battery } => Strings.AutomationText_WhileOnBattery,
        PowerTrigger => Strings.AutomationText_WhilePluggedIn,
        HdrTrigger { IsOn: true } => Strings.AutomationText_WhileHdrOn,
        HdrTrigger => Strings.AutomationText_WhileHdrOff,
        _ => string.Empty,
    };

    /// <summary>"at sunrise", "at 07:00", or "when a rule applies" with only condition rules.</summary>
    private static string Resumes(AutomationEngine engine) => engine.NextScheduledEvent() switch
    {
        { Rule.Trigger: SunTrigger { OffsetMinutes: 0 } sun } => Loc.Format(Strings.AutomationText_AtSunEventLower, SunEventName(sun.Event)),
        { } next => Loc.Format(Strings.AutomationText_AtTime, Time(next.At)),
        null => Strings.AutomationText_WhenARuleChanges,
    };

    private static DateTimeOffset? NextOccurrence(ScheduleTrigger trigger, GeoCoordinate? location)
    {
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        for (var day = 0; day <= 7; day++)
        {
            if (trigger.OccurrenceOn(today.AddDays(day), TimeZoneInfo.Local, location) is { } at && at > now)
            {
                return at;
            }
        }
        return null;
    }
}
