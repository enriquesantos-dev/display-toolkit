using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayToolkit.App.Services;
using DisplayToolkit.Core.Features;
using DisplayToolkit.Core.Monitors;

namespace DisplayToolkit.App.ViewModels.Main;

/// <summary>A choice in the app theme combo box.</summary>
public sealed record ThemeChoice(AppTheme Theme, string Name);

/// <summary>A choice in the language combo box: <see cref="Code"/> is null for the Windows display language.</summary>
public sealed record LanguageChoice(string? Code, string Name);

/// <summary>App settings, plus the monitor's own system options (key lock, power LED).</summary>
public sealed partial class SettingsPageViewModel : MainPageViewModel
{
    private const string RepositoryUrl = "https://github.com/enriquesantos-dev/display-toolkit";

    private readonly AppSettings _settings;
    private readonly LocationService _location;
    private readonly SettingsTransfer _transfer;
    private readonly IMainWindowHost _host;
    private readonly UpdateService _updates;
    private readonly ShortcutService _shortcuts;
    private readonly TargetMode _targetMode;

    internal SettingsPageViewModel(
        AppSettings settings, LocationService location, SettingsTransfer transfer, UpdateService updates, ShortcutService shortcuts,
        TargetMode targetMode, IMainWindowHost host, MonitorViewModel? monitor)
        : base(Strings.Page_Settings)
    {
        _targetMode = targetMode;
        Observe(targetMode, (_, _) => OnPropertyChanged(nameof(IsTargetModeOn)));
        _shortcuts = shortcuts;
        var actions = shortcuts.Actions;
        Shortcuts = [.. actions.Where(action => !action.Id.StartsWith("input-", StringComparison.Ordinal)).Select(action => new ShortcutRowViewModel(action, shortcuts))];
        InputShortcuts = [.. actions.Where(action => action.Id.StartsWith("input-", StringComparison.Ordinal)).Select(action => new ShortcutRowViewModel(action, shortcuts, isNested: true))];
        shortcuts.Changed += OnShortcutsChanged;
        _updates = updates;
        updates.Changed += OnUpdatesChanged;
        _settings = settings;
        _location = location;
        _transfer = transfer;
        _host = host;
        Monitor = monitor;
        var manual = settings.Current.ManualLocation ?? settings.Current.LastWindowsLocation;
        Latitude = manual?.Latitude.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        Longitude = manual?.Longitude.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        location.Changed += OnLocationChanged;
    }

    public MonitorViewModel? Monitor { get; }

    public bool StartWithWindows
    {
        get => StartupRegistration.IsEnabled;
        set
        {
            StartupRegistration.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<ThemeChoice> Themes { get; } =
    [
        new(AppTheme.System, Strings.Settings_UseSystemSetting),
        new(AppTheme.Light, Strings.Settings_ThemeLight),
        new(AppTheme.Dark, Strings.Settings_ThemeDark),
    ];

    public ThemeChoice SelectedTheme
    {
        get => Themes.First(choice => choice.Theme == _settings.Current.Theme);
        set
        {
            _settings.Update(current => current with { Theme = value.Theme });
            OnPropertyChanged();
        }
    }

    /// <summary>"Use system setting" (null), then each language in its own name.</summary>
    public IReadOnlyList<LanguageChoice> Languages { get; } =
    [
        new(null, Strings.Settings_UseSystemSetting),
        .. Loc.Languages.Select(language => new LanguageChoice(language.Code, language.Name)),
    ];

    public LanguageChoice SelectedLanguage
    {
        get => Languages.FirstOrDefault(choice => string.Equals(choice.Code, _settings.Current.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        set
        {
            _settings.Update(current => current with { Language = value.Code });
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRestartNeeded));
        }
    }

    /// <summary>The language chosen isn't the one showing: it takes a restart (the UI text is read once).</summary>
    public bool IsRestartNeeded => Loc.Resolve(_settings.Current.Language) != Loc.Current;

    [RelayCommand]
    private static void Restart() => ((App)System.Windows.Application.Current).Restart();

    // Target mode

    public bool IsTargetModeOn
    {
        get => _targetMode.IsOn;
        set => _targetMode.SetOn(value);
    }

    /// <summary>How dark everything but the window in use gets, in percent.</summary>
    public double TargetModeDim
    {
        get => Math.Round(_settings.Current.TargetModeDim * 100);
        set
        {
            _settings.Update(current => current with { TargetModeDim = Math.Clamp(value, 10, 95) / 100 });
            OnPropertyChanged();
        }
    }

    /// <summary>Open quick settings, brightness, picture mode, HDR and Target mode.</summary>
    public IReadOnlyList<ShortcutRowViewModel> Shortcuts { get; }

    /// <summary>One per input of the monitor; empty if it can't switch inputs.</summary>
    public IReadOnlyList<ShortcutRowViewModel> InputShortcuts { get; }

    public bool HasInputShortcuts => InputShortcuts.Count > 0;

    /// <summary>The sizes offered for <see cref="BrightnessStep"/>.</summary>
    public IReadOnlyList<int> BrightnessSteps { get; } = [1, 2, 5, 10, 20];

    /// <summary>How far one brightness shortcut press or wheel notch over the tray icon moves brightness.</summary>
    public int BrightnessStep
    {
        get => _settings.Current.BrightnessStep;
        set
        {
            _settings.Update(current => current with { BrightnessStep = value });
            OnPropertyChanged();
        }
    }

    public bool ScrollOverTrayIcon
    {
        get => _settings.Current.ScrollOverTrayIcon;
        set
        {
            _settings.Update(current => current with { ScrollOverTrayIcon = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Show a small overlay when a shortcut switches a profile or changes a setting.</summary>
    public bool ShowShortcutOverlay
    {
        get => _settings.Current.ShowShortcutOverlay;
        set
        {
            _settings.Update(current => current with { ShowShortcutOverlay = value });
            OnPropertyChanged();
        }
    }

    // Location for sunrise and sunset rules

    public bool UseWindowsLocation
    {
        get => _settings.Current.UseWindowsLocation;
        set
        {
            if (value)
            {
                _ = _location.UseWindowsLocationAsync();
            }
            else
            {
                SaveLocation();
            }
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveLocationCommand))]
    public partial string Latitude { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveLocationCommand))]
    public partial string Longitude { get; set; }

    public bool IsLocationValid => ParseLocation() is not null;

    /// <summary>"59.33° N, 18.07° E, from Windows location."</summary>
    public string LocationSummary => _location.Current is { } location
        ? string.Create(CultureInfo.CurrentCulture,
            $"{Math.Abs(location.Latitude):0.00}° {(location.Latitude >= 0 ? Strings.Settings_LocationNorth : Strings.Settings_LocationSouth)}, {Math.Abs(location.Longitude):0.00}° {(location.Longitude >= 0 ? Strings.Settings_LocationEast : Strings.Settings_LocationWest)}, ")
            + (_location.Source == LocationSource.Windows ? Strings.Settings_FromWindowsLocation : Strings.Settings_EnteredByYou)
        : _location.IsWindowsLocationUnavailable
            ? Strings.Settings_WindowsDidntShareLocation
            : Strings.Settings_LocationNotKnown;

    public bool CheckForUpdates
    {
        get => _settings.Current.CheckForUpdates;
        set
        {
            _settings.Update(current => current with { CheckForUpdates = value });
            OnPropertyChanged();
        }
    }

    /// <summary>"You're up to date. Checked 10:42." or "Version 1.1.0 is available."</summary>
    public string UpdateStatus => _updates.IsChecking
        ? Strings.Settings_Checking
        : _updates.Status is { Length: > 0 } status ? status : Strings.Settings_UpdatesOnceADay;

    public bool IsUpdateAvailable => _updates.Available is not null;

    [RelayCommand]
    private Task CheckForUpdatesNow() => _updates.CheckNowAsync();

    [RelayCommand]
    private void DownloadUpdate() => _updates.OpenReleasePage();

    private void OnUpdatesChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UpdateStatus));
        OnPropertyChanged(nameof(IsUpdateAvailable));
    }

    private void OnShortcutsChanged(object? sender, EventArgs e)
    {
        foreach (var row in Shortcuts.Concat(InputShortcuts))
        {
            row.Refresh();
        }
    }

    public override void Close()
    {
        _shortcuts.Changed -= OnShortcutsChanged;
        _updates.Changed -= OnUpdatesChanged;
        _location.Changed -= OnLocationChanged;
        base.Close();
    }

    /// <summary>The outcome of the last export or import, shown under the buttons.</summary>
    [ObservableProperty]
    public partial string? TransferStatus { get; private set; }

    [RelayCommand]
    private void ExportSettings()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.Settings_ExportTitle,
            FileName = Strings.Settings_ExportFileName,
            Filter = Strings.Settings_FileFilter,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        try
        {
            _transfer.Export(dialog.FileName);
            TransferStatus = Loc.Format(Strings.Settings_ExportedTo, System.IO.Path.GetFileName(dialog.FileName));
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            TransferStatus = Loc.Format(Strings.Settings_CouldntSave, exception.Message);
        }
    }

    [RelayCommand]
    private async Task ImportSettings()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = Strings.Settings_ImportTitle, Filter = Strings.Settings_FileFilter };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        var confirmed = await _host.ConfirmAsync(new ConfirmationViewModel(
            Strings.Settings_ReplaceTitle,
            Strings.Settings_ReplaceMessage,
            Strings.Settings_Replace,
            Strings.Settings_ReplaceDetail));
        if (!confirmed)
        {
            return;
        }
        try
        {
            TransferStatus = _transfer.Import(dialog.FileName)
                ? Strings.Settings_Imported
                : Strings.Settings_NotAnExport;
            OnPropertyChanged(string.Empty); // Everything on this page may have changed.
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            TransferStatus = Loc.Format(Strings.Settings_CouldntRead, exception.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsLocationValid))]
    private void SaveLocation()
    {
        if (ParseLocation() is { } location)
        {
            _location.UseManualLocation(location);
        }
    }

    [RelayCommand]
    private static void OpenLocationSettings() => Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true });

    private SavedLocation? ParseLocation() =>
        double.TryParse(Latitude, NumberStyles.Float, CultureInfo.CurrentCulture, out var latitude)
        && double.TryParse(Longitude, NumberStyles.Float, CultureInfo.CurrentCulture, out var longitude)
        && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
            ? new SavedLocation(latitude, longitude)
            : null;

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UseWindowsLocation));
        OnPropertyChanged(nameof(LocationSummary));
    }

    // The monitor's own system setup (null when unsupported or no monitor)
    public FeatureState? PowerIndicator => Monitor?[FeatureCatalog.PowerIndicator];

    public FeatureState? KeyLock => Monitor?[FeatureCatalog.KeyLock];

    public FeatureState? PowerKeyLock => Monitor?[FeatureCatalog.PowerKeyLock];

    public FeatureState? InputAutoDetection => Monitor?[FeatureCatalog.InputAutoDetection];

    /// <summary>The monitor's own menu can be used from here.</summary>
    public bool CanUseMonitorMenu => Monitor?.Session.CanPressMenuKeys == true;

    /// <summary>Presses one of the monitor's menu keys.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PressMenuKey(MenuKey key) => Monitor?.Session.PressMenuKeyAsync(key) ?? Task.CompletedTask;

    public string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "dev";

    public string DataFolderDescription { get; } = AppPaths.IsPortable
        ? Strings.Settings_PortableDataFolder
        : Strings.Settings_AttachLog;

    public override Task OnShownAsync() => Monitor?.RefreshAsync(
        [FeatureCatalog.PowerIndicator, FeatureCatalog.KeyLock, FeatureCatalog.PowerKeyLock, FeatureCatalog.InputAutoDetection])
        ?? Task.CompletedTask;

    [RelayCommand]
    private static void OpenRepository() => Process.Start(new ProcessStartInfo(RepositoryUrl) { UseShellExecute = true });

    [RelayCommand]
    private static void OpenLogFolder() => Process.Start(new ProcessStartInfo(AppPaths.DataDirectory) { UseShellExecute = true });
}
