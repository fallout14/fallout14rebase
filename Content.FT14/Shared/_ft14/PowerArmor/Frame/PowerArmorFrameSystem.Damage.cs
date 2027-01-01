// #Cythisiax Added - Power armour frame damage routing, speed and HUD alert.
using Content.Shared._ft14.Medical.Targeting;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Effects;
using Content.Shared.FixedPoint;
using Content.Shared.Movement.Systems;
using Content.Shared.Rounding;
using Content.Shared.Throwing;
using Robust.Shared.Player;

namespace Content.Shared._ft14.PowerArmor.Frame;

public sealed partial class PowerArmorFrameSystem
{
    [Dependency] private SharedColorFlashEffectSystem _color = default!;

    private const int AlertLevels = 5;

    // Frames hit by a thrown thing this tick. As on a person, that lands on a random part.
    private readonly HashSet<EntityUid> _thrownAt = new();

    // Biological and internal damage skips the parts and goes straight to the pilot.
    private static readonly HashSet<string> BypassTypes = new()
    {
        "Asphyxiation",
        "Bloodloss",
        "Cellular",
        "Poison",
        "Radiation",
    };

    private void InitializeDamage()
    {
        SubscribeLocalEvent<PowerArmorFrameComponent, DamageModifyEvent>(OnDamageModify);
        SubscribeLocalEvent<PowerArmorFrameComponent, DamageDealtEvent>(OnUnresistedDamage);
        SubscribeLocalEvent<PowerArmorFrameComponent, ThrowHitByEvent>(OnFrameThrowHit);
        SubscribeLocalEvent<PowerArmorFrameComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
    }

    private void OnRefreshSpeed(Entity<PowerArmorFrameComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        var multiplier = 1f;

        foreach (var slot in PowerArmorFrameComponent.AllSlots)
        {
            if (!TryGetPart(ent.Owner, slot, out var part))
                continue; // a missing part costs nothing

            if (part.Value.Comp.Broken)
            {
                if (slot is PowerArmorPartSlot.LeftLeg or PowerArmorPartSlot.RightLeg)
                    multiplier *= ent.Comp.BrokenLegSpeedMultiplier;

                // A wrecked heavy part still weighs the same, so breaking it never speeds the frame up.
                multiplier *= MathF.Min(part.Value.Comp.SpeedMultiplier, 1f);
                continue;
            }

            multiplier *= part.Value.Comp.SpeedMultiplier;
        }

        if (ent.Comp.Coreless)
            multiplier = MathF.Min(multiplier, ent.Comp.CorelessSpeedMultiplier);
        else if (!ent.Comp.Powered)
            multiplier *= ent.Comp.UnpoweredSpeedMultiplier;

        args.ModifySpeed(multiplier);
    }

    private PowerArmorPartSlot RollSlot(PowerArmorFrameComponent comp)
    {
        var total = 0f;
        foreach (var weight in comp.HitWeights.Values)
        {
            total += weight;
        }

        if (total <= 0f)
            return PowerArmorPartSlot.Torso;

        var roll = _random.NextFloat() * total;
        foreach (var (slot, weight) in comp.HitWeights)
        {
            roll -= weight;
            if (roll <= 0f)
                return slot;
        }

        return PowerArmorPartSlot.Torso;
    }

    private void OnFrameThrowHit(Entity<PowerArmorFrameComponent> ent, ref ThrowHitByEvent args)
    {
        _thrownAt.Add(ent.Owner);
    }

    /// <summary>
    /// An aimed attack hits the part aimed at, the same as on a person. Attackers that cannot aim, thrown things and
    /// damage from no one roll <see cref="PowerArmorFrameComponent.HitWeights"/>.
    /// </summary>
    private PowerArmorPartSlot PickSlot(Entity<PowerArmorFrameComponent> ent, EntityUid? origin)
    {
        if (_thrownAt.Remove(ent.Owner) || origin is not { } attacker)
            return RollSlot(ent.Comp);

        // A frame punching with its own fist aims with its pilot.
        if (HasComp<PowerArmorFrameComponent>(attacker) && _vehicle.GetOperatorOrNull(attacker) is { } driver)
            attacker = driver;

        // Hitscan damage comes from the gun, so look at whoever holds it too.
        if (!TryComp<F14TargetingComponent>(attacker, out var aim) &&
            (!TryComp(attacker, out TransformComponent? xform) || !TryComp(xform.ParentUid, out aim)))
            return RollSlot(ent.Comp);

        return aim.Zone switch
        {
            F14TargetZone.Head => PowerArmorPartSlot.Helmet,
            F14TargetZone.ArmLeft or F14TargetZone.HandLeft => PowerArmorPartSlot.LeftArm,
            F14TargetZone.ArmRight or F14TargetZone.HandRight => PowerArmorPartSlot.RightArm,
            F14TargetZone.LegLeft or F14TargetZone.FootLeft => PowerArmorPartSlot.LeftLeg,
            F14TargetZone.LegRight or F14TargetZone.FootRight => PowerArmorPartSlot.RightLeg,
            _ => PowerArmorPartSlot.Torso,
        };
    }

    /// <summary>
    /// Damage that ignores resistances (.50 AP, gauss) never raises <see cref="DamageModifyEvent"/>, and
    /// <see cref="OnDamageModify"/> empties everything else, so only that damage arrives here. As with the old worn
    /// suit it goes straight through to the pilot.
    /// </summary>
    private void OnUnresistedDamage(Entity<PowerArmorFrameComponent> ent, ref DamageDealtEvent args)
    {
        if (!_net.IsServer || !args.AnyPositive || _vehicle.GetOperatorOrNull(ent.Owner) is not { } pilot)
            return;

        _damageable.TryChangeDamage(pilot,
            args.Damage,
            ignoreResistances: true,
            interruptsDoAfters: args.InterruptsDoAfters,
            origin: args.Origin,
            ignoreGlobalModifiers: true);
    }

    /// <summary>
    /// The frame never takes damage itself. The server picks the hit location, lets the part (or the bare frame) soak
    /// its share and sends the rest to the pilot. Clients only zero the damage and wait for the server.
    /// </summary>
    private void OnDamageModify(Entity<PowerArmorFrameComponent> ent, ref DamageModifyEvent args)
    {
        var incoming = args.Damage;
        args.Damage = new DamageSpecifier();

        if (!_net.IsServer || !incoming.AnyPositive())
            return;

        if (_vehicle.GetOperatorOrNull(ent.Owner) is not { } pilot)
            return;

        // The attacker's own systems see a hit for zero damage and skip the red flash, so it is raised here.
        // Only for hits by someone, not for heat, radiation and the like.
        if (args.Origin != null)
            _color.RaiseEffect(Color.Red, new List<EntityUid> { ent.Owner }, Filter.Pvs(ent.Owner, entityManager: EntityManager));

        var slot = PickSlot(ent, args.Origin);
        var hasPart = TryGetPart(ent.Owner, slot, out var part);
        var intact = hasPart && !part!.Value.Comp.Broken && GetIntegrity(part.Value) > FixedPoint2.Zero;

        // A broken part no longer soaks, but its plates still blunt the hit, as on the old suits.
        var modifiers = hasPart && part!.Value.Comp.MaxIntegrity > FixedPoint2.Zero
            ? part!.Value.Comp.Modifiers
            : ent.Comp.BareModifiers;
        var pilotRatio = intact ? ent.Comp.PilotBleedthrough : ent.Comp.BrokenBleedthrough;

        var bypass = new DamageSpecifier();
        var normal = new DamageSpecifier();
        foreach (var (type, amount) in incoming.DamageDict)
        {
            if (amount <= FixedPoint2.Zero)
                continue;

            if (BypassTypes.Contains(type))
                bypass.DamageDict[type] = amount;
            else
                normal.DamageDict[type] = amount;
        }

        if (modifiers != null && !normal.Empty)
            normal = DamageSpecifier.ApplyModifierSet(normal, modifiers);

        var pilotShare = bypass;
        var partShare = new DamageSpecifier();
        var remaining = intact ? GetIntegrity(part!.Value) : FixedPoint2.Zero;

        foreach (var (type, amount) in normal.DamageDict)
        {
            if (amount <= FixedPoint2.Zero)
                continue;

            var toPilot = amount * pilotRatio;
            var toPart = intact ? amount - toPilot : FixedPoint2.Zero;

            // A part cannot soak more than it has left; the excess goes to the pilot.
            if (toPart > remaining)
            {
                toPilot += toPart - remaining;
                toPart = remaining;
            }

            remaining -= toPart;

            if (toPilot > FixedPoint2.Zero)
                pilotShare.DamageDict[type] = pilotShare.DamageDict.GetValueOrDefault(type) + toPilot;

            if (toPart > FixedPoint2.Zero)
                partShare.DamageDict[type] = toPart;
        }

        if (partShare.AnyPositive())
            _damageable.TryChangeDamage(part!.Value.Owner, partShare, ignoreResistances: true, interruptsDoAfters: false);

        if (pilotShare.AnyPositive())
            _damageable.TryChangeDamage(pilot, pilotShare, origin: args.Origin);
    }

    /// <summary>Shows the integrity alert on the pilot, severity from the total integrity of the fitted parts.</summary>
    private void UpdateAlert(EntityUid frame)
    {
        if (!_net.IsServer || TerminatingOrDeleted(frame) || _vehicle.GetOperatorOrNull(frame) is not { } pilot)
            return;

        var current = FixedPoint2.Zero;
        var max = FixedPoint2.Zero;

        foreach (var slot in PowerArmorFrameComponent.AllSlots)
        {
            if (!TryGetPart(frame, slot, out var part))
                continue;

            max += part.Value.Comp.MaxIntegrity;
            current += GetIntegrity(part.Value);
        }

        if (max <= FixedPoint2.Zero)
        {
            _alerts.ClearAlert(pilot, IntegrityAlert);
            return;
        }

        var severity = (short) ContentHelpers.RoundToLevels((double) current, (double) max, AlertLevels);
        _alerts.ShowAlert(pilot, IntegrityAlert, severity);
    }
}
