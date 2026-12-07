using System.Globalization;

namespace DisplayToolkit.App.Resources;

/// <summary>A language the UI is translated into.</summary>
/// <param name="Code">The culture name, as stored in settings.</param>
/// <param name="Name">The language's name in that language, so anyone can find their own.</param>
public sealed record AppLanguage(string Code, string Name);

/// <summary>
/// Chooses the UI language and formats translated text. The text itself is in <c>Strings.resx</c> (English) and
/// <c>Strings.pt-BR.resx</c>. The language is chosen once at startup: changing it in Settings takes a restart.
/// </summary>
internal static class Loc
{
    /// <summary>The Windows display language, read before <see cref="Apply"/> replaces it.</summary>
    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;

    public static IReadOnlyList<AppLanguage> Languages { get; } =
    [
        new("en-US", "English"),
        new("pt-BR", "Português (Brasil)"),
    ];

    /// <summary>The language the UI shows, set by <see cref="Apply"/>.</summary>
    public static AppLanguage Current { get; private set; } = Languages[0];

    /// <summary>Day names in the UI language. Times and numbers keep the format of the Windows region.</summary>
    public static DateTimeFormatInfo DayNames => CultureInfo.GetCultureInfo(Current.Code).DateTimeFormat;

    /// <summary>
    /// Shows the UI in <paramref name="code"/>, or with null (the default) in the Windows display language when it's
    /// one we have, English otherwise. Call before any window is created.
    /// </summary>
    public static void Apply(string? code)
    {
        Current = Resolve(code);
        var culture = CultureInfo.GetCultureInfo(Current.Code);
        // Set on the resources themselves too: OnStartup is async, and a culture set inside an async method is undone
        // when it yields, so the UI thread would go back to the Windows language for everything created later.
        Strings.Culture = culture;
        Core.Features.FeatureText.Culture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>The language a setting stands for: <paramref name="code"/>, or for null the Windows display language.</summary>
    public static AppLanguage Resolve(string? code) => Find(code) ?? Match(SystemCulture) ?? Languages[0];

    /// <summary>The language for a Windows display language: the same, or the same language in another country.</summary>
    public static AppLanguage? Match(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return Find(culture.Name)
            ?? Languages.FirstOrDefault(language => CultureInfo.GetCultureInfo(language.Code).TwoLetterISOLanguageName == culture.TwoLetterISOLanguageName);
    }

    public static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>"segunda-feira" → "Segunda-feira", for a word that starts a sentence.</summary>
    public static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private static AppLanguage? Find(string? code) =>
        Languages.FirstOrDefault(language => string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase));
}
