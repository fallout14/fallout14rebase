// #Cythisiax Added - Power armour pilots act with their own hands, not through the frame.
using Content.Shared._ft14.WastelandMap;
using Content.Shared.DragDrop;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Components;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Mech.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Projectiles;
using Content.Shared.StatusEffectNew;
using Content.Shared.Strip.Components;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Vehicle.Systems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Physics.Events;

namespace Content.Shared._ft14.PowerArmor.Frame;

public sealed partial class PowerArmorFrameSystem
{
    [Dependency] private NpcFactionSystem _npcFaction = default!;

    // Wizden's Mech relays every click of the pilot to the mech body, which acts through mech equipment. A frame has
    // no hands or equipment, so that relay made the pilot unable to pick anything up. Instead the pilot keeps their
    // own hands: the relay is dropped, the world the frame can reach counts as reachable, and the pilot's own
    // shots pass through the frame they fire from.

    private void InitializePilot()
    {
        SubscribeLocalEvent<PowerArmorPilotComponent, AccessibleOverrideEvent>(OnPilotAccessible);
        SubscribeLocalEvent<ProjectilePreventCollideEvent>(OnProjectilePreventCollide);
        SubscribeLocalEvent<PowerArmorFrameComponent, PreventCollideEvent>(OnFramePreventCollide);
        SubscribeLocalEvent<PowerArmorPilotComponent, BeforeStatusEffectAddedEvent>(OnPilotStatusEffect);
        SubscribeLocalEvent<PowerArmorPilotComponent, KnockDownAttemptEvent>(OnPilotKnockDown);
        // Before VehicleSystem, which only lets people be dragged onto a frame to get in.
        SubscribeLocalEvent<PowerArmorFrameComponent, CanDropTargetEvent>(OnFrameCanDropTarget, before: new[] { typeof(VehicleSystem) });
        // MechSystem always answers with the mech body. Run after it and put the held weapon back.
        SubscribeLocalEvent<PowerArmorPilotComponent, GetMeleeWeaponEvent>(OnPilotGetMeleeWeapon, after: new[] { typeof(MechSystem) });
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateUi();
        _thrownAt.Clear(); // a throw that did no damage must not scatter the next hit

        // Combat mode, aiming and interacting all turn the pilot, who is hidden inside the frame. Hand that turn to the
        // frame. The pilot's world rotation stays the same, so the mouse rotator keeps working from the right angle.
        var query = EntityQueryEnumerator<PowerArmorPilotComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var pilot, out var xform))
        {
            if (pilot.Frame is not { } frame || xform.ParentUid != frame || TerminatingOrDeleted(frame))
                continue;

            // In combat mode walking must not turn the frame away from the mouse, same as for the pilot on foot.
            if (HasComp<NoRotateOnMoveComponent>(uid))
                EnsureComp<NoRotateOnMoveComponent>(frame);
            else
                RemComp<NoRotateOnMoveComponent>(frame);

            if (xform.LocalRotation.EqualsApprox(Angle.Zero))
                continue;

            _transform.SetWorldRotation(frame, _transform.GetWorldRotation(xform));
            _transform.SetLocalRotation(uid, Angle.Zero, xform);
        }
    }

    /// <summary>
    /// Nobody in power armour can be stunned. Shocks, roars, drugs and running out of stamina all end in this one effect,
    /// and without it the pilot also does not fall over or drop what they hold.
    /// </summary>
    private void OnPilotStatusEffect(Entity<PowerArmorPilotComponent> ent, ref BeforeStatusEffectAddedEvent args)
    {
        if (args.Effect == SharedStunSystem.StunId)
            args.Cancelled = true;
    }

    /// <summary>Dragging someone onto your own frame searches them, same as dragging them onto yourself on foot.</summary>
    private void OnFrameCanDropTarget(Entity<PowerArmorFrameComponent> ent, ref CanDropTargetEvent args)
    {
        if (args.Handled || !IsOwnFrame(args.User, ent.Owner) ||
            !HasComp<StrippableComponent>(args.Dragged) || !HasComp<StrippingComponent>(args.User))
            return;

        args.Handled = true;
        args.CanDrop = true;
    }

    /// <summary>The frame holds its pilot upright.</summary>
    private void OnPilotKnockDown(Entity<PowerArmorPilotComponent> ent, ref KnockDownAttemptEvent args)
    {
        args.Cancelled = true;
        args.Drop = false;
    }

    /// <summary>
    /// True if this is the frame the user sits in. Rays start inside its body, so shots and swings have to skip it.
    /// </summary>
    public bool IsOwnFrame(EntityUid? user, EntityUid target)
    {
        return TryComp<PowerArmorPilotComponent>(user, out var pilot) && pilot.Frame == target;
    }

    /// <summary>True if someone sits in this power armour frame. Its parts and pilot take the damage of hits on it.</summary>
    public bool IsPiloted(EntityUid frame)
    {
        return HasComp<PowerArmorFrameComponent>(frame) && _vehicle.HasOperator(frame);
    }

    private void OnPilotGetMeleeWeapon(Entity<PowerArmorPilotComponent> ent, ref GetMeleeWeaponEvent args)
    {
        // Empty hands punch with the frame, which is what MechSystem already picked.
        if (!_hands.TryGetActiveItem(ent.Owner, out var held) || HasComp<VirtualItemComponent>(held))
            return;

        // Same rule as on foot: a held item that is no weapon means no attack.
        var usable = TryComp<MeleeWeaponComponent>(held, out var melee) && !melee.MustBeEquippedToUse;
        args.Weapon = usable ? held : null;
        args.Handled = true;
    }

    /// <summary>Called from OnOperatorSet, which runs after MechSystem has set up its interaction relay.</summary>
    private void UpdatePilot(EntityUid frame, EntityUid? newPilot, EntityUid? oldPilot)
    {
        if (oldPilot is { } old && TryComp<PowerArmorPilotComponent>(old, out var oldComp) && oldComp.Frame == frame)
        {
            RemComp<PowerArmorPilotComponent>(old);
            RemComp<NoRotateOnMoveComponent>(frame);
            DropPulled(frame);
            _zLevels.EndLookUpCycle(old); // looking up does nothing in the frame, then showed only sky on the way out
        }

        // NPCs see the frame, not the pilot inside it, so it takes the pilot's side while occupied.
        if (_net.IsServer && !TerminatingOrDeleted(frame))
            _npcFaction.CopyFactionsFull(newPilot, frame);

        if (newPilot is not { } pilot)
            return;

        if (TryComp<InteractionRelayComponent>(pilot, out var relay) && relay.RelayEntity == frame)
            RemComp<InteractionRelayComponent>(pilot);

        var pilotComp = EnsureComp<PowerArmorPilotComponent>(pilot);
        pilotComp.Frame = frame;
        Dirty(pilot, pilotComp);
    }

    /// <summary>An empty frame lets go of whatever its pilot was dragging.</summary>
    private void DropPulled(EntityUid frame)
    {
        if (_timing.ApplyingState)
            return;

        if (TryComp<PullerComponent>(frame, out var puller) &&
            puller.Pulling is { } pulled &&
            TryComp<PullableComponent>(pulled, out var pullable))
            _pulling.TryStopPull(pulled, pullable);
    }

    /// <summary>What the pilot throws starts inside the frame, so it has to pass through it.</summary>
    private void OnFramePreventCollide(Entity<PowerArmorFrameComponent> ent, ref PreventCollideEvent args)
    {
        if (args.Cancelled || !TryComp<ThrownItemComponent>(args.OtherEntity, out var thrown) || thrown.Thrower is not { } thrower)
            return;

        if (IsOwnFrame(thrower, ent.Owner))
            args.Cancelled = true;
    }

    private void OnPilotAccessible(Entity<PowerArmorPilotComponent> ent, ref AccessibleOverrideEvent args)
    {
        // The pilot sits in the frame's pilot container, so by default only the frame itself is "accessible".
        // Anything the frame could reach from where it stands, the pilot can reach too.
        if (args.Handled || args.User != ent.Owner || ent.Comp.Frame is not { } frame || args.Target == frame)
            return;

        // The fitted helmet's tactical map is a window on the part itself, which sits in one of the frame's containers.
        var ownMap = TryComp<PowerArmorPartComponent>(args.Target, out var part) &&
                     part.Frame == frame &&
                     HasComp<WastelandMapComponent>(args.Target);

        if (!ownMap && !_interaction.CanAccess(frame, args.Target))
            return;

        args.Handled = true;
        args.Accessible = true;
    }

    private void OnProjectilePreventCollide(ref ProjectilePreventCollideEvent args)
    {
        if (args.Cancelled || args.Projectile.Comp.Shooter is not { } shooter)
            return;

        if (!HasComp<PowerArmorFrameComponent>(args.OtherEntity) || _vehicle.GetOperatorOrNull(args.OtherEntity) != shooter)
            return;

        args.Cancelled = true;
    }
}
