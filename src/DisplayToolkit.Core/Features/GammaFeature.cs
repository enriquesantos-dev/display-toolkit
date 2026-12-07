using DisplayToolkit.Core.Capabilities;

namespace DisplayToolkit.Core.Features;

/// <summary>
/// The gamma (<c>0x72</c>), which ASUS stores in one of two encodings: ROG models put it in the high byte
/// (<c>7800</c> = 2.2), the VG34VQL3A in the low byte (<c>72(50 78 8C)</c>, reads <c>0x64</c>). The catalog lists
/// every choice in both, and each monitor is offered only one.
/// </summary>
public sealed class GammaFeature(string id, string name, byte code, IReadOnlyList<FeatureOption> options)
    : EnumFeature(id, name, code, options)
{
    /// <summary>
    /// The encoding the monitor advertises. A monitor that lists no values (the XG27ACDMS: <c>72</c> alone) is a ROG
    /// model, and gets the high-byte encoding rather than every choice twice.
    /// </summary>
    public override IReadOnlyList<FeatureOption> SupportedOptions(MonitorCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        return capabilities.ValuesOf(Code).Count == 0
            ? [.. Options.Where(option => option.Value > 0xFF)]
            : base.SupportedOptions(capabilities);
    }
}
