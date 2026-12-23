// Client visuals for reagent cryo pods: lid sprites and the occupant draw offset.
using System.Numerics;
using Content.Shared._ft14.Medical.Cryogenics;
using Robust.Client.GameObjects;

namespace Content.Client._ft14.Medical.Cryogenics;

public sealed partial class MisfitsCryoPodSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MisfitsInsideCryoPodComponent, ComponentStartup>(OnInsideStartup);
        SubscribeLocalEvent<MisfitsInsideCryoPodComponent, ComponentRemove>(OnInsideRemove);
        SubscribeLocalEvent<MisfitsCryoPodComponent, AppearanceChangeEvent>(OnAppearanceChange);
    }

    private void OnInsideStartup(Entity<MisfitsInsideCryoPodComponent> ent, ref ComponentStartup args)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        ent.Comp.PreviousOffset = sprite.Offset;
        _sprite.SetOffset((ent, sprite), new Vector2(0, 1));
    }

    private void OnInsideRemove(Entity<MisfitsInsideCryoPodComponent> ent, ref ComponentRemove args)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        _sprite.SetOffset((ent, sprite), ent.Comp.PreviousOffset);
    }

    private void OnAppearanceChange(Entity<MisfitsCryoPodComponent> ent, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (!args.TryGetData<bool>(MisfitsCryoPodVisuals.Occupied, out var occupied)
            || !args.TryGetData<bool>(MisfitsCryoPodVisuals.Powered, out var powered))
        {
            return;
        }

        if (!occupied)
        {
            _sprite.LayerSetRsiState((ent, args.Sprite), MisfitsCryoPodVisualLayers.Base, "pod-open");
            _sprite.LayerSetVisible((ent, args.Sprite), MisfitsCryoPodVisualLayers.Cover, false);
            return;
        }

        _sprite.LayerSetRsiState((ent, args.Sprite), MisfitsCryoPodVisualLayers.Base, powered ? "pod-on" : "pod-off");
        _sprite.LayerSetRsiState((ent, args.Sprite), MisfitsCryoPodVisualLayers.Cover, powered ? "cover-on" : "cover-off");
        _sprite.LayerSetVisible((ent, args.Sprite), MisfitsCryoPodVisualLayers.Cover, true);
    }
}

public enum MisfitsCryoPodVisualLayers : byte
{
    Base,
    Cover,
}
