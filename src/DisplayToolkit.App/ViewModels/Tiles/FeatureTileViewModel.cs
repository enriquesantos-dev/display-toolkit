using DisplayToolkit.Core.Features;

namespace DisplayToolkit.App.ViewModels.Tiles;

/// <summary>A tile backed by one feature. Its status (pending, failed, available) comes straight from the feature.</summary>
public abstract class FeatureTileViewModel : TileViewModel
{
    /// <param name="name">Short tile label; defaults to the feature name.</param>
    protected FeatureTileViewModel(string id, TileKind kind, string glyph, FeatureState state, string? name = null)
        : base(id, kind, glyph, name ?? state.Feature.DisplayName)
    {
        State = state;
        Track(state);
    }

    protected FeatureState State { get; }

    public override string Label => Name;

    // A locked register reads 0xFE, which isn't a level: show the tile as off (it only shows in edit mode then).
    public override bool IsOn => State.IsAvailable && State.IsOn;

    public override bool IsPending => State.IsPending;

    public override bool HasFailed => State.HasFailed;

    // A locked feature stays in the grid, greyed out, so the tile doesn't vanish when the monitor changes mode.
    public override bool IsVisible => State.IsKnown;

    public override bool IsLocked => State.IsLocked;

    public override IEnumerable<Feature> Features => [State.Feature];
}
