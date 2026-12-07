namespace DisplayToolkit.Core.Features;

/// <summary>One choice of an <see cref="EnumFeature"/>: the raw value written to the monitor and its English name.</summary>
public sealed record FeatureOption(uint Value, string Name)
{
    /// <summary>The name in the UI language (<see cref="Name"/> is English).</summary>
    public string DisplayName => FeatureText.Translate(Name);

    /// <summary>
    /// The monitor asks the user to confirm this choice in its on-screen menu before applying it (proximity
    /// "Tailored", which then calibrates). The register keeps its old value until then.
    /// </summary>
    public bool NeedsConfirmation { get; init; }

    /// <summary>
    /// Offered even when the monitor's capabilities don't list it. Some monitors advertise only the "on" choices and
    /// leave out "Off" (crosshair on the VG34VQL3A), although they read and accept it.
    /// </summary>
    public bool IsImplied { get; init; }
}
