// Client visuals for reagent cryo pods: lid sprites and the occupant draw offset.
using System.Numerics;
using Content.Shared._ft14.Medical.Cryogenics;
using Robust.Client.GameObjects;

namespace Content.Client._ft14.Medical.Cryogenics;

public sealed partial class FT14CryoPodSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprite = default!;

    [SubscribeLocalEvent]
    private void OnInsideStartup(Entity<FT14InsideCryoPodComponent> ent, ref ComponentStartup args)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        ent.Comp.PreviousOffset = sprite.Offset;
        _sprite.SetOffset((ent, sprite), new Vector2(0, 1));
    }

    [SubscribeLocalEvent]
    private void OnInsideRemove(Entity<FT14InsideCryoPodComponent> ent, ref ComponentRemove args)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        _sprite.SetOffset((ent, sprite), ent.Comp.PreviousOffset);
    }

    [SubscribeLocalEvent]
    private void OnAppearanceChange(Entity<FT14CryoPodComponent> ent, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (!args.TryGetData<bool>(FT14CryoPodVisuals.Occupied, out var occupied)
            || !args.TryGetData<bool>(FT14CryoPodVisuals.Powered, out var powered))
        {
            return;
        }

        if (!occupied)
        {
            _sprite.LayerSetRsiState((ent, args.Sprite), FT14CryoPodVisualLayers.Base, "pod-open");
            _sprite.LayerSetVisible((ent, args.Sprite), FT14CryoPodVisualLayers.Cover, false);
            return;
        }

        _sprite.LayerSetRsiState((ent, args.Sprite), FT14CryoPodVisualLayers.Base, powered ? "pod-on" : "pod-off");
        _sprite.LayerSetRsiState((ent, args.Sprite), FT14CryoPodVisualLayers.Cover, powered ? "cover-on" : "cover-off");
        _sprite.LayerSetVisible((ent, args.Sprite), FT14CryoPodVisualLayers.Cover, true);
    }
}

public enum FT14CryoPodVisualLayers : byte
{
    Base,
    Cover,
}
