// #Cythisiax Added - handles the sit button for mobs with sit and lay sprites

using Content.Shared.Actions;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Shared._ft14.Pets;

/// <summary>
/// Toggles sitting when the sit button is pressed, and gets the mob back up
/// when it walks off, lies down, or goes crit or dead.
/// Lying down itself is the normal R key, this just keeps sitting out of the way of it.
/// </summary>
public sealed partial class F14PoseSpritesSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedStunSystem _stun = default!; // #Cythisiax Added - Wizden knockdown owns lying down, so standing up goes through it

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<F14PoseSpritesComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<F14PoseSpritesComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<F14PoseSpritesComponent, F14SitActionEvent>(OnSitAction);
        SubscribeLocalEvent<F14PoseSpritesComponent, MoveEvent>(OnMove);
        SubscribeLocalEvent<F14PoseSpritesComponent, DownedEvent>(OnDowned);
        SubscribeLocalEvent<F14PoseSpritesComponent, MobStateChangedEvent>(OnMobStateChanged);
    }

    private void OnMapInit(Entity<F14PoseSpritesComponent> ent, ref MapInitEvent args)
    {
        // no sit sprite means no sit button
        if (string.IsNullOrEmpty(ent.Comp.SitState))
            return;

        _actions.AddAction(ent.Owner, ref ent.Comp.SitActionEntity, ent.Comp.SitAction);
        Dirty(ent);
    }

    private void OnShutdown(Entity<F14PoseSpritesComponent> ent, ref ComponentShutdown args)
    {
        _actions.RemoveAction(ent.Owner, ent.Comp.SitActionEntity);
    }

    private void OnSitAction(Entity<F14PoseSpritesComponent> ent, ref F14SitActionEvent args)
    {
        if (args.Handled || string.IsNullOrEmpty(ent.Comp.SitState))
            return;

        // can't sit while knocked out, dead, or already lying on the floor
        if (!_mobState.IsAlive(ent) || _standing.IsDown(ent.Owner))
            return;

        args.Handled = true;

        // server decides, the client just gets the result
        if (_net.IsClient)
            return;

        SetSitting(ent, !ent.Comp.Sitting);
    }

    private void OnMove(Entity<F14PoseSpritesComponent> ent, ref MoveEvent args)
    {
        // only actually walking stands it up, just turning around is fine
        if (!ent.Comp.Sitting || _net.IsClient || args.OldPosition == args.NewPosition)
            return;

        SetSitting(ent, false);
    }

    private void OnDowned(Entity<F14PoseSpritesComponent> ent, ref DownedEvent args)
    {
        // lying down swaps to the lay sprite, so drop the sit
        if (_net.IsServer)
            SetSitting(ent, false);
    }

    private void OnMobStateChanged(Entity<F14PoseSpritesComponent> ent, ref MobStateChangedEvent args)
    {
        if (_net.IsClient)
            return;

        if (args.NewMobState != MobState.Alive)
        {
            SetSitting(ent, false);
            return;
        }

        // lying down mobs stay on the floor after crit until they press R,
        // but a dog nobody is playing can't press R, so stand it back up for it
        if (!HasComp<ActorComponent>(ent) && _standing.IsDown(ent.Owner))
            _stun.ForceStandUp(ent.Owner, false); // #Cythisiax Edited - Wizden knockdown instead of the fork laying code
    }

    private void SetSitting(Entity<F14PoseSpritesComponent> ent, bool sitting)
    {
        if (ent.Comp.Sitting == sitting)
            return;

        ent.Comp.Sitting = sitting;
        Dirty(ent);
        _appearance.SetData(ent, F14PoseVisuals.Sitting, sitting);
    }
}
