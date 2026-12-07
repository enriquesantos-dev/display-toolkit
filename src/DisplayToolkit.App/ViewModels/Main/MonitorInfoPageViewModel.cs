using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayToolkit.Core;
using DisplayToolkit.Core.Features;

namespace DisplayToolkit.App.ViewModels.Main;

/// <summary>One line of the feature table.</summary>
public sealed record FeatureRow(string Name, string Code, string Value);

/// <summary>Everything Display Toolkit knows about the monitor, for curiosity and bug reports.</summary>
public sealed partial class MonitorInfoPageViewModel(MonitorViewModel monitor) : MainPageViewModel(Strings.Page_MonitorInformation)
{
    public MonitorViewModel Monitor { get; } = monitor;

    public string Model => Monitor.Session.Id.Model;

    public string DevicePath => Monitor.Session.Id.Instance;

    public string Link => Monitor.Link?.ToString() ?? Strings.MonitorInfo_Unknown;

    public string MccsVersion => Monitor.Session.Capabilities.MccsVersion ?? Strings.MonitorInfo_Unknown;

    public string Capabilities => Monitor.Session.Capabilities.Raw;

    [ObservableProperty]
    public partial string Firmware { get; private set; } = Strings.MonitorInfo_Reading;

    [ObservableProperty]
    public partial string AsusVcpVersion { get; private set; } = Strings.MonitorInfo_Reading;

    [ObservableProperty]
    public partial IReadOnlyList<FeatureRow> Features { get; private set; } = [];

    [ObservableProperty]
    public partial bool Copied { get; private set; }

    public string UnsupportedFeatureNames => string.Join(", ", FeatureCatalog.All.Except(Monitor.Session.Features).Select(feature => feature.DisplayName));

    /// <summary>English names, for the diagnostics text.</summary>
    private string UnsupportedFeatures => string.Join(", ", FeatureCatalog.All.Except(Monitor.Session.Features).Select(feature => feature.Name));

    /// <summary>Shows what's known at once, then the two quick reads, then the slower full refresh.</summary>
    public override async Task OnShownAsync()
    {
        UpdateFeatures();

        var firmware = await Monitor.Session.ReadRawAsync(Vcp.AsusFirmware);
        Firmware = firmware is { } reply ? reply.Maximum.ToString(System.Globalization.CultureInfo.InvariantCulture) : Strings.MonitorInfo_Unknown;
        var version = await Monitor.Session.ReadRawAsync(Vcp.AsusVcpVersion);
        AsusVcpVersion = version is { } v ? $"{(v.Maximum >> 8) & 0xFF}.{v.Maximum & 0xFF:X2}" : Strings.MonitorInfo_Unknown;

        await Monitor.RefreshAsync();
        UpdateFeatures();
    }

    private void UpdateFeatures() =>
        Features = [.. Monitor.Session.Features.Select(feature => new FeatureRow(feature.DisplayName, $"0x{feature.Code:X2}", Describe(Monitor[feature]!)))];

    [RelayCommand]
    private void CopyDiagnostics()
    {
        // Invariant culture and English names: the text goes into bug reports read by people anywhere.
        string[] lines =
        [
            FormattableString.Invariant($"Display Toolkit {typeof(MonitorInfoPageViewModel).Assembly.GetName().Version?.ToString(3)}"),
            FormattableString.Invariant($"Windows {Environment.OSVersion.Version}"),
            $"Monitor: {Monitor.Name} ({Model})",
            $"Link: {Link}",
            $"Firmware: {Firmware}, ASUS VCP {AsusVcpVersion}, MCCS {MccsVersion}",
            $"Capabilities: {Capabilities}",
            string.Empty,
            .. Monitor.Session.Features.Select(feature => $"0x{feature.Code:X2} {feature.Name}: {Describe(Monitor[feature]!, english: true)}"),
            string.Empty,
            $"Not supported: {UnsupportedFeatures}",
        ];
        Clipboard.SetText(string.Join(Environment.NewLine, lines));
        Copied = true;
    }

    private static string Describe(FeatureState state, bool english = false) => state.Feature switch
    {
        HdrModeFeature when state.Value == 0 => english ? "No HDR signal" : Strings.MonitorInfo_NoHdrSignal,
        EnumFeature enumFeature => (english ? enumFeature.FindOption(state.Value)?.Name : enumFeature.FindOption(state.Value)?.DisplayName) ?? $"0x{state.Value:X}",
        FlagFeature when state.Value != 0 => english ? "On" : Strings.MonitorInfo_On,
        FlagFeature => english ? "Off" : Strings.MonitorInfo_Off,
        _ => english ? FormattableString.Invariant($"{state.Value} of {state.Maximum}") : Loc.Format(Strings.MonitorInfo_ValueOfMaximum, state.Value, state.Maximum),
    } + (state.IsLocked ? english ? " (locked in this mode)" : Strings.MonitorInfo_LockedInThisMode : string.Empty);
}
