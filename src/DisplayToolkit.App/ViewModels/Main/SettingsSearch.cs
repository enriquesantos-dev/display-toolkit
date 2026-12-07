using System.Globalization;
using DisplayToolkit.Core.Features;

namespace DisplayToolkit.App.ViewModels.Main;

/// <summary>A setting that "Find a setting" knows about.</summary>
/// <param name="Title">Exactly as the card (or section heading) shows it, so the page can point at it.</param>
/// <param name="Page">The navigation pane title of the page it's on.</param>
/// <param name="Keywords">Other words people may type for it.</param>
/// <param name="Feature">The monitor feature it needs; it's left out for monitors without it.</param>
/// <param name="NeedsMonitor">Only on a monitor page (no feature of its own, but the page needs a monitor).</param>
/// <param name="Card">The card to point at, when the setting is part of another card; otherwise <paramref name="Title"/>.</param>
/// <param name="SubPage">The sub-page it's on, such as <see cref="SettingsSearch.SixAxis"/>; null for the page itself.</param>
public sealed record SearchEntry(
    string Title, string Page, string Keywords = "", Feature? Feature = null, bool NeedsMonitor = false, string? Card = null,
    string? SubPage = null);

/// <summary>
/// The search box in the main window. Every entry names a card on a page; choosing one opens the page and points at
/// the card. Titles must match the pages: when one is renamed there, rename it here too.
/// </summary>
public static class SettingsSearch
{
    private static string Display => Strings.Page_Display;
    private static string Automation => Strings.Page_ProfilesAutomation;
    private static string OledCare => Strings.Page_OledCare;
    private static string GamePlus => Strings.Page_GamePlus;
    private static string Settings => Strings.Page_Settings;

    /// <summary>The Display page's six-axis color sub-page.</summary>
    public const string SixAxis = "six-axis";

    /// <summary>Target mode in Settings, also linked from OLED care.</summary>
    public static SearchEntry TargetMode { get; } = new(Strings.Settings_TargetMode, Settings, "focus dim spotlight");

    public static IReadOnlyList<SearchEntry> All { get; } =
    [
        new(Strings.Display_Brightness, Display, "backlight dim", FeatureCatalog.Brightness),
        new(Strings.Display_Contrast, Display, "", FeatureCatalog.Contrast),
        new(Strings.Display_PictureMode, Display, "gamevisual preset mode", FeatureCatalog.PictureMode),
        new(Strings.Display_UseHDR, Display, "high dynamic range windows hdr", NeedsMonitor: true),
        new(Strings.Display_HDRMode, Display, "high dynamic range preset dolby vision", FeatureCatalog.HdrMode),
        new(Strings.Display_ColorGamut, Display, "color richness srgb dci-p3 p3 wide gamut natural vivid space", FeatureCatalog.ColorGamut),
        new(Strings.Display_ColorTemperature, Display, "warmth white point kelvin", FeatureCatalog.ColorTemperature),
        new(Strings.Display_Red, Display, "rgb gain color", FeatureCatalog.RedGain),
        new(Strings.Display_Green, Display, "rgb gain color", FeatureCatalog.GreenGain),
        new(Strings.Display_Blue, Display, "rgb gain color", FeatureCatalog.BlueGain),
        new(Strings.Display_Gamma, Display, "", FeatureCatalog.Gamma),
        new(Strings.Display_Saturation, Display, "vibrance color", FeatureCatalog.Saturation),
        new(Strings.Display_Sharpness, Display, "vividpixel vivid pixel detail", FeatureCatalog.Sharpness),
        new(Strings.Page_SixAxis, Display, "hue saturation colors", FeatureCatalog.SaturationRed),
        new(FeatureCatalog.SaturationRed.DisplayName, Display, "six-axis color", FeatureCatalog.SaturationRed, Card: Strings.SixAxis_Red, SubPage: SixAxis),
        new(FeatureCatalog.SaturationYellow.DisplayName, Display, "six-axis color", FeatureCatalog.SaturationYellow, Card: Strings.SixAxis_Yellow, SubPage: SixAxis),
        new(FeatureCatalog.SaturationGreen.DisplayName, Display, "six-axis color", FeatureCatalog.SaturationGreen, Card: Strings.SixAxis_Green, SubPage: SixAxis),
        new(FeatureCatalog.SaturationCyan.DisplayName, Display, "six-axis color", FeatureCatalog.SaturationCyan, Card: Strings.SixAxis_Cyan, SubPage: SixAxis),
        new(FeatureCatalog.SaturationBlue.DisplayName, Display, "six-axis color", FeatureCatalog.SaturationBlue, Card: Strings.SixAxis_Blue, SubPage: SixAxis),
        new(FeatureCatalog.SaturationMagenta.DisplayName, Display, "six-axis color pink purple", FeatureCatalog.SaturationMagenta, Card: Strings.SixAxis_Magenta, SubPage: SixAxis),
        new(Strings.Search_ResetPictureMode, Display, "factory defaults restore", FeatureCatalog.PictureMode, Card: Strings.Display_PictureMode),
        new(Strings.Display_BlueLightFilter, Display, "night eye care tüv low blue light", FeatureCatalog.BlueLightFilter),
        new(Strings.Display_ShadowBoost, Display, "dark black detail dynamic", FeatureCatalog.ShadowBoost),
        new(Strings.Display_Overdrive, Display, "od response time ghosting trace free blur", FeatureCatalog.Overdrive),
        new(Strings.Display_VariableRefreshRate, Display, "vrr g-sync freesync adaptive-sync", FeatureCatalog.VariableRefreshRate),
        new(Strings.Display_UpscalingSharpnessSmartPixel, Display, "smart pixel upscale resolution 1080p detail", FeatureCatalog.UpscalingSharpness),
        new(Strings.Display_FrameRateBoost, Display, "dual mode resolution refresh", FeatureCatalog.FrameRateBoost),
        new(Strings.Display_AuraLighting, Display, "light rgb led glow back effect", FeatureCatalog.AuraEffect),
        new(Strings.Display_AuraColor, Display, "light rgb led", FeatureCatalog.AuraColor, Card: Strings.Display_AuraLighting),
        new(Strings.Display_Volume, Display, "sound mute speaker headphones audio", FeatureCatalog.Volume),
        new(Strings.Page_MonitorInformation, Display, "firmware model diagnostics capabilities about", NeedsMonitor: true),

        new(Strings.Automation_Profiles, Automation, "presets switch", NeedsMonitor: true),
        new(Strings.Automation_Automation, Automation, "rules schedule time app game power battery", NeedsMonitor: true),
        new(Strings.Automation_FollowTheSun, Automation, "sunrise sunset day night warmth brightness", NeedsMonitor: true),

        new(Strings.OledCare_PixelCleaning, OledCare, "burn-in image retention refresh", FeatureCatalog.PixelCleaning),
        new(Strings.OledCare_ScreenDimming, OledCare, "burn-in static", FeatureCatalog.ScreenDimming),
        new(Strings.OledCare_LogoDetection, OledCare, "burn-in static", FeatureCatalog.LogoDetection),
        new(Strings.OledCare_TaskbarDetection, OledCare, "burn-in static", FeatureCatalog.TaskbarDetection),
        new(Strings.OledCare_BoundaryDetection, OledCare, "burn-in static", FeatureCatalog.BoundaryDetection),
        new(Strings.OledCare_OuterDimming, OledCare, "", FeatureCatalog.OuterDimming),
        new(Strings.OledCare_GlobalDimming, OledCare, "abl", FeatureCatalog.GlobalDimming),
        new(Strings.OledCare_UniformBrightness, OledCare, "abl", FeatureCatalog.UniformBrightness),
        new(Strings.OledCare_AntiFlicker, OledCare, "flicker vrr", FeatureCatalog.OledAntiFlicker),
        new(Strings.OledCare_ScreenMove, OledCare, "pixel shift orbit burn-in", FeatureCatalog.ScreenMove),
        new(Strings.OledCare_TurnTheScreenOffWhenI, OledCare, "proximity sensor presence away", FeatureCatalog.ProximityDistance),

        new(Strings.GamePlus_Crosshair, GamePlus, "aim reticle", FeatureCatalog.Crosshair),
        new(Strings.GamePlus_FPSCounter, GamePlus, "frame rate refresh", FeatureCatalog.FpsCounter),
        new(Strings.GamePlus_Timer, GamePlus, "countdown", FeatureCatalog.Timer),
        new(Strings.GamePlus_Position, GamePlus, "move fps counter timer overlay gameplus position place", NeedsMonitor: true),
        new(Strings.GamePlus_DisplayAlignment, GamePlus, "lines multiple monitors", FeatureCatalog.DisplayAlignment),
        TargetMode,

        new(Strings.Settings_StartWithWindows, Settings, "startup login boot autostart"),
        new(Strings.Settings_AppTheme, Settings, "dark light mode"),
        new(Strings.Settings_Language, Settings, "language idioma english português portuguese translation"),
        new(Strings.Settings_Shortcuts, Settings, "hotkeys keyboard keys"),
        new(Strings.Shortcut_OpenQuickSettings, Settings, "shortcut hotkey flyout"),
        new(Strings.Settings_BrightnessStep, Settings, "increment percent hotkey shortcut mouse wheel"),
        new(Strings.Settings_ScrollOverTheTrayIcon, Settings, "mouse wheel brightness notification area"),
        new(Strings.Settings_ShowChangesFromShortcuts, Settings, "overlay hud"),
        new(Strings.Settings_BackUpSettings, Settings, "export import backup restore move"),
        new(Strings.Settings_LocationForSunriseAndSunset, Settings, "latitude longitude gps where"),
        new(Strings.Settings_PowerLight, Settings, "led indicator", FeatureCatalog.PowerIndicator),
        new(Strings.Settings_LockMenuButtons, Settings, "key lock osd joystick", FeatureCatalog.KeyLock),
        new(Strings.Settings_LockPowerButton, Settings, "key lock", FeatureCatalog.PowerKeyLock),
        new(Strings.Settings_MonitorMenu, Settings, "osd on-screen remote joystick buttons keys", NeedsMonitor: true),
        new(Strings.Settings_FindInputAutomatically, Settings, "auto input detection source", FeatureCatalog.InputAutoDetection),
        new(Strings.Settings_CheckForUpdates, Settings, "version new release download"),
        new(Strings.Settings_LogAndSettingsFolder, Settings, "logs bug report files portable data appdata"),
    ];

    /// <summary>
    /// The entries matching <paramref name="query"/>, best first: every word typed must start a word of the title or
    /// keywords. Titles that start with the query come first, then other title matches, then keyword matches.
    /// </summary>
    public static IReadOnlyList<SearchEntry> Find(string query, MonitorViewModel? monitor, int limit = 8)
    {
        var words = Words(query);
        if (words.Length == 0)
        {
            return [];
        }

        return [.. All
            .Where(entry => IsAvailable(entry, monitor))
            .Select(entry => (Entry: entry, Rank: Rank(entry, query.Trim(), words)))
            .Where(match => match.Rank >= 0)
            .OrderBy(match => match.Rank)
            .Select(match => match.Entry)
            .Take(limit)];
    }

    private static bool IsAvailable(SearchEntry entry, MonitorViewModel? monitor) =>
        entry.Feature is { } feature ? monitor?[feature] is { IsAvailable: true }
        : !entry.NeedsMonitor || monitor is not null;

    /// <summary>0: the title starts with the query; 1: all words in the title; 2: with the keywords; -1: no match.</summary>
    private static int Rank(SearchEntry entry, string query, string[] words)
    {
        if (entry.Title.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
        {
            return 0;
        }
        var titleWords = Words(entry.Title);
        if (words.All(word => titleWords.Any(title => title.StartsWith(word, StringComparison.Ordinal))))
        {
            return 1;
        }
        var allWords = titleWords.Concat(Words(entry.Keywords)).ToList();
        return words.All(word => allWords.Any(candidate => candidate.StartsWith(word, StringComparison.Ordinal))) ? 2 : -1;
    }

    private static string[] Words(string text) =>
        text.ToLower(CultureInfo.CurrentCulture).Split([' ', '-', ',', '&'], StringSplitOptions.RemoveEmptyEntries);
}
