using System.Globalization;
using System.Resources;

namespace DisplayToolkit.Core.Features;

/// <summary>
/// Translates the English names of features and their choices into the UI language. <c>Resources/FeatureNames.*.resx</c>
/// are keyed by the English name; a name without a translation stays in English.
/// </summary>
public static class FeatureText
{
    private static readonly ResourceManager Resources = new("DisplayToolkit.Core.Resources.FeatureNames", typeof(FeatureText).Assembly);

    /// <summary>
    /// The UI language; null follows the thread's UI culture. Set once at startup: the thread's culture can't hold it,
    /// because a culture set inside an async method is undone when the method yields.
    /// </summary>
    public static CultureInfo? Culture { get; set; }

    internal static string Translate(string englishName) =>
        Resources.GetString(englishName, Culture ?? CultureInfo.CurrentUICulture) ?? englishName;
}
