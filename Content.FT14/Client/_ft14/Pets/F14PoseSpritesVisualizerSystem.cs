// #Cythisiax Added - swaps in the sit and lay sprites for mobs that have them

using Content.Client.DamageState;
using Content.Shared._ft14.Pets;
using Content.Shared.Mobs;
using Content.Shared.Rotation;
using Robust.Client.GameObjects;

namespace Content.Client._ft14.Pets;

/// <summary>
/// Runs right after the damage state sprite swap, so the normal alive sprite gets
/// set first and then we swap it for the sit or lay sprite if the mob is sitting or lying.
/// Crit and dead are left alone so those sprites still show.
/// </summary>
public sealed partial class F14PoseSpritesVisualizerSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<F14PoseSpritesComponent, AppearanceChangeEvent>(OnAppearanceChange,
            after: new[] { typeof(DamageStateVisualizerSystem) });
    }

    private void OnAppearanceChange(Entity<F14PoseSpritesComponent> ent, ref AppearanceChangeEvent args)
    {
        if (args.Sprite is not { } sprite
            || !_sprite.LayerMapTryGet((ent.Owner, sprite), DamageStateVisualLayers.Base, out var layer, false))
            return;

        // only alive mobs get the poses. a dog that was never hurt has no mob state saved yet,
        // so treat that as alive too, otherwise healthy dogs never showed the poses
        if (args.TryGetData<MobState>(MobStateVisuals.State, out var mobState)
            && mobState != MobState.Alive)
            return;

        // lying down wins over sitting
        if (args.TryGetData<RotationState>(RotationVisuals.RotationState, out var rotation)
            && rotation == RotationState.Horizontal)
        {
            if (!string.IsNullOrEmpty(ent.Comp.LayState))
                _sprite.LayerSetRsiState((ent.Owner, sprite), layer, ent.Comp.LayState);
            return;
        }

        if (!string.IsNullOrEmpty(ent.Comp.SitState)
            && args.TryGetData<bool>(F14PoseVisuals.Sitting, out var sitting)
            && sitting)
        {
            _sprite.LayerSetRsiState((ent.Owner, sprite), layer, ent.Comp.SitState);
            return;
        }

        // standing again, so put the normal alive sprite back. the damage state swap can't be
        // trusted to do it, it skips dogs that were never hurt, which left them stuck in a pose
        if (TryComp<DamageStateVisualsComponent>(ent, out var damageVisuals)
            && damageVisuals.States.TryGetValue(MobState.Alive, out var aliveLayers)
            && aliveLayers.TryGetValue(DamageStateVisualLayers.Base, out var aliveState))
        {
            _sprite.LayerSetRsiState((ent.Owner, sprite), layer, aliveState);
        }
    }
}
