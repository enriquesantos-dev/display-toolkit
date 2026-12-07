using DisplayToolkit.Core.Capabilities;
using DisplayToolkit.Core.Ddc;
using DisplayToolkit.Core.Features;
using DisplayToolkit.Core.Tests.Fakes;

namespace DisplayToolkit.Core.Tests.Features;

public sealed class FeatureCatalogTests
{
    private static readonly MonitorCapabilities Pg32ucwm = CapabilitiesParser.Parse(SimulatedMonitor.Pg32ucwmCapabilities);

    private static readonly MonitorCapabilities Vg34vql3a = CapabilitiesParser.Parse(SimulatedMonitor.Vg34vql3aCapabilities);

    [Fact]
    public void Vg34vql3a_has_game_visual_but_no_color_gamut_or_hdr_presets()
    {
        Assert.True(FeatureCatalog.PictureMode.IsSupportedBy(Vg34vql3a));
        Assert.Equal(["Cinema", "Scenery", "sRGB", "Racing", "RTS/RPG", "FPS", "MOBA"],
            FeatureCatalog.PictureMode.SupportedOptions(Vg34vql3a).Select(option => option.Name));
        Assert.False(FeatureCatalog.ColorGamut.IsSupportedBy(Vg34vql3a));
        Assert.False(FeatureCatalog.HdrMode.IsSupportedBy(Vg34vql3a));
    }

    [Fact]
    public void Crosshair_offers_off_even_when_only_the_crosshairs_are_listed()
    {
        var options = FeatureCatalog.Crosshair.SupportedOptions(Vg34vql3a);

        Assert.Equal([0u, 7, 8, 9, 10, 11, 12], options.Select(option => option.Value));
    }

    [Fact]
    public void Gamma_uses_the_encoding_each_monitor_advertises()
    {
        Assert.Equal([0x50u, 0x78, 0x8C], FeatureCatalog.Gamma.SupportedOptions(Vg34vql3a).Select(option => option.Value));
        Assert.Equal([0x5000u, 0x6400, 0x7800, 0x8C00, 0xA000], FeatureCatalog.Gamma.SupportedOptions(Pg32ucwm).Select(option => option.Value));
    }

    [Fact]
    public void Gamma_without_listed_values_is_offered_once_in_the_rog_encoding()
    {
        // The XG27ACDMS lists 72 without values.
        var xg27acdms = CapabilitiesParser.Parse("(prot(monitor)type(LCD)model(XG27ACDMS)vcp(10 12 72 87)mccs_ver(2.5))");

        Assert.Equal([0x5000u, 0x6400, 0x7800, 0x8C00, 0xA000], FeatureCatalog.Gamma.SupportedOptions(xg27acdms).Select(option => option.Value));
    }

    [Fact]
    public void Pg32ucwm_keeps_color_gamut_and_hdr_presets()
    {
        Assert.True(FeatureCatalog.ColorGamut.IsSupportedBy(Pg32ucwm));
        Assert.True(FeatureCatalog.HdrMode.IsSupportedBy(Pg32ucwm));
    }

    [Fact]
    public void Feature_ids_are_unique()
    {
        var ids = FeatureCatalog.All.Select(feature => feature.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Every_feature_is_listed_in_All()
    {
        var declared = typeof(FeatureCatalog).GetFields()
            .Where(field => field.IsStatic && typeof(Feature).IsAssignableFrom(field.FieldType))
            .Select(field => (Feature)field.GetValue(null)!);

        Assert.Equal(declared.ToHashSet(), FeatureCatalog.All.ToHashSet());
    }

    [Theory]
    [InlineData("brightness")]
    [InlineData("picture-mode")]
    [InlineData("hdr-mode")]
    [InlineData("vrr")]
    [InlineData("frame-rate-boost")]
    [InlineData("taskbar-detection")]
    [InlineData("global-dimming")]
    [InlineData("pixel-cleaning")]
    [InlineData("proximity-distance")]
    [InlineData("key-lock")]
    [InlineData("input-auto-detection")]
    public void Pg32ucwm_supports(string id)
    {
        Assert.True(FeatureCatalog.Find(id)!.IsSupportedBy(Pg32ucwm));
    }

    [Fact]
    public void Flag_support_follows_the_supported_bits_mask()
    {
        // Bit 12 (boundary detection) is missing from the PG32UCWM's 0xFD mask 0x6979.
        Assert.False(FeatureCatalog.BoundaryDetection.IsSupportedBy(Pg32ucwm));
        Assert.True(FeatureCatalog.OuterDimming.IsSupportedBy(Pg32ucwm));
    }

    [Fact]
    public void Picture_modes_follow_the_advertised_values()
    {
        var names = FeatureCatalog.PictureMode.SupportedOptions(Pg32ucwm).Select(option => option.Name);

        // The PG32UCWM advertises sRGB Cal (10) instead of plain sRGB (3).
        Assert.Equal(["Cinema", "Scenery", "User", "Racing", "RTS/RPG", "FPS", "MOBA", "Night vision", "sRGB Cal"], names);
    }

    [Fact]
    public void Hdr_presets_combine_advertised_groups_and_presets()
    {
        var values = FeatureCatalog.HdrMode.SupportedOptions(Pg32ucwm).Select(option => option.Value);

        Assert.Equal([0x0101u, 0x0102, 0x0103, 0x0104, 0x0205, 0x0206, 0x0207], values);
    }

    [Fact]
    public void Proximity_fields_split_the_register()
    {
        Assert.Equal([0u, 3, 2, 1, 0xFF], FeatureCatalog.ProximityDistance.SupportedOptions(Pg32ucwm).Select(option => option.Value));
        Assert.Equal([0u, 5, 10, 15], FeatureCatalog.ProximityScreenOff.SupportedOptions(Pg32ucwm).Select(option => option.Value));

        var reply = new VcpReply(0x0501, 0x0FFF);
        Assert.Equal(1u, FeatureCatalog.ProximityDistance.Decode(reply));
        Assert.Equal(5u, FeatureCatalog.ProximityScreenOff.Decode(reply));
        Assert.Equal(0x0A01u, FeatureCatalog.ProximityScreenOff.Encode(10, 0x0501));
        Assert.Equal(0x0503u, FeatureCatalog.ProximityDistance.Encode(3, 0x0501));
    }

    [Fact]
    public void Flags_decode_the_measured_oled_register()
    {
        var reply = new VcpReply(0x6829, 0x6979);

        Assert.Equal(1u, FeatureCatalog.VariableRefreshRate.Decode(reply));
        Assert.Equal(1u, FeatureCatalog.ScreenDimming.Decode(reply));
        Assert.Equal(1u, FeatureCatalog.LogoDetection.Decode(reply));
        Assert.Equal(0u, FeatureCatalog.UniformBrightness.Decode(reply));
        Assert.Equal(1u, FeatureCatalog.TaskbarDetection.Decode(reply));
        Assert.Equal(1u, FeatureCatalog.OuterDimming.Decode(reply));
        Assert.Equal(1u, FeatureCatalog.GlobalDimming.Decode(reply));
        Assert.Equal(0u, FeatureCatalog.PixelCleaning.Decode(reply));
    }

    [Fact]
    public void Flag_encoding_changes_only_its_bit()
    {
        Assert.Equal(0x6869u, FeatureCatalog.UniformBrightness.Encode(1, 0x6829));
        Assert.Equal(0x6829u, FeatureCatalog.UniformBrightness.Encode(0, 0x6869));
    }

    [Fact]
    public void Range_features_ignore_the_high_word()
    {
        // ASUS puts the factory default in the high word of the RGB gain registers.
        var reply = new VcpReply(0x0064_0032, 0x0064);

        Assert.Equal(0x32u, FeatureCatalog.RedGain.Decode(reply));
    }

    [Fact]
    public void Locked_replies_are_recognised()
    {
        Assert.True(new VcpReply(0xFE, 0xFE).IsLocked);
        Assert.False(new VcpReply(0xFE, 0xFF).IsLocked);
    }
}
