using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DisplayToolkit.App.Services;
using DisplayToolkit.Automation.Engine;
using DisplayToolkit.Automation.Sun;

namespace DisplayToolkit.App.ViewModels.Automation;

/// <summary>A transition length in the Follow the sun card.</summary>
public sealed record TransitionChoice(int Minutes, string Name);

/// <summary>How the sun cycle changes over the day.</summary>
public sealed record SunCycleModeChoice(SunCycleMode Mode, string Name);

/// <summary>The Follow the sun card: day and night brightness and warmth, and how long the fade takes.</summary>
internal sealed partial class SunCycleViewModel : ObservableObject
{
    private readonly AutomationService _automation;
    private readonly LocationService _location;
    private readonly bool _isLoading = true;

    public SunCycleViewModel(AutomationService automation, LocationService location)
    {
        _automation = automation;
        _location = location;
        var cycle = automation.Automation.SunCycle;
        IsEnabled = cycle.IsEnabled;
        ControlsBrightness = cycle.ControlsBrightness;
        ControlsWarmth = cycle.ControlsWarmth;
        DayBrightness = cycle.DayBrightness;
        NightBrightness = cycle.NightBrightness;
        DayKelvin = cycle.DayKelvin;
        NightKelvin = cycle.NightKelvin;
        Transition = Transitions.FirstOrDefault(choice => choice.Minutes == cycle.TransitionMinutes) ?? Transitions[1];
        Mode = Modes.First(choice => choice.Mode == cycle.Mode);
        _isLoading = false;
        UpdateStatus();
    }

    /// <summary>The monitor has what warmth needs (RGB gains, and a Custom color temperature).</summary>
    public bool CanControlWarmth => _automation.Monitor is { } monitor && AutomationService.SupportsSunWarmth(monitor);

    public IReadOnlyList<TransitionChoice> Transitions { get; } =
    [
        new(30, Strings.SunCycle_30Minutes),
        new(60, Strings.SunCycle_1Hour),
        new(90, Strings.SunCycle_90Minutes),
        new(120, Strings.SunCycle_2Hours),
        new(180, Strings.SunCycle_3Hours),
    ];

    public IReadOnlyList<SunCycleModeChoice> Modes { get; } =
    [
        new(SunCycleMode.SunriseAndSunset, Strings.SunCycle_AroundSunriseSunset),
        new(SunCycleMode.SunHeight, Strings.SunCycle_AllDay),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesFade))]
    public partial SunCycleModeChoice Mode { get; set; }

    /// <summary>The fade length only matters around sunrise and sunset.</summary>
    public bool UsesFade => Mode.Mode == SunCycleMode.SunriseAndSunset;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial bool ControlsBrightness { get; set; }

    [ObservableProperty]
    public partial bool ControlsWarmth { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DayBrightnessText))]
    public partial double DayBrightness { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NightBrightnessText))]
    public partial double NightBrightness { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DayKelvinText))]
    public partial double DayKelvin { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NightKelvinText))]
    public partial double NightKelvin { get; set; }

    [ObservableProperty]
    public partial TransitionChoice Transition { get; set; }

    public string DayBrightnessText => Format(DayBrightness);

    public string NightBrightnessText => Format(NightBrightness);

    public string DayKelvinText => string.Create(CultureInfo.CurrentCulture, $"{DayKelvin:0} K");

    public string NightKelvinText => string.Create(CultureInfo.CurrentCulture, $"{NightKelvin:0} K");

    /// <summary>"Now: brightness 55, 4450 K", or why it's waiting.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    public void UpdateStatus()
    {
        Status = !IsEnabled ? Strings.SunCycle_Off
            : _location.Current is null ? Strings.SunCycle_WaitingForLocation
            : _automation.Monitor?.IsHdrActive == true ? Strings.SunCycle_PausedHdr
            : _automation.State.Reason == AutomationReason.Condition ? Loc.Format(Strings.SunCycle_PausedWhile, _automation.ActiveProfile?.Name)
            : _automation.State.Reason == AutomationReason.Manual ? Strings.SunCycle_PausedManual
            : _automation.State.Reason == AutomationReason.Paused ? Strings.SunCycle_PausedAutomation
            : _automation.SunTarget is { } target ? Now(target)
            : string.Empty;
    }

    partial void OnIsEnabledChanged(bool value) => Save();

    partial void OnControlsBrightnessChanged(bool value) => Save();

    partial void OnControlsWarmthChanged(bool value) => Save();

    partial void OnDayBrightnessChanged(double value) => Save();

    partial void OnNightBrightnessChanged(double value) => Save();

    partial void OnDayKelvinChanged(double value) => Save();

    partial void OnNightKelvinChanged(double value) => Save();

    partial void OnTransitionChanged(TransitionChoice value) => Save();

    partial void OnModeChanged(SunCycleModeChoice value) => Save();

    private static string Now(SunCycleTarget target)
    {
        var parts = new List<string>();
        if (target.Brightness is { } brightness)
        {
            parts.Add(Loc.Format(Strings.SunCycle_NowBrightness, brightness));
        }
        if (target.Kelvin is { } kelvin)
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"{kelvin} K"));
        }
        return parts.Count == 0 ? Strings.SunCycle_ChooseSomething : Loc.Format(Strings.SunCycle_Now, string.Join(", ", parts));
    }

    private static string Format(double value) => Math.Round(value).ToString(CultureInfo.CurrentCulture);

    private void Save()
    {
        if (_isLoading)
        {
            return;
        }
        _automation.SaveSunCycle(new SunCycle
        {
            IsEnabled = IsEnabled,
            Mode = Mode.Mode,
            ControlsBrightness = ControlsBrightness,
            ControlsWarmth = ControlsWarmth,
            DayBrightness = (uint)Math.Round(DayBrightness),
            NightBrightness = (uint)Math.Round(NightBrightness),
            DayKelvin = (int)Math.Round(DayKelvin / 100) * 100,
            NightKelvin = (int)Math.Round(NightKelvin / 100) * 100,
            TransitionMinutes = Transition.Minutes,
        });
        UpdateStatus();
    }
}
