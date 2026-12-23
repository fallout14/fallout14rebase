// #Cythisiax Edited - ported from fork Content.Server/_Misfits/EntityEffects/Effects/TemperatureScaledHealthChange.cs onto
// Wizden's EntityEffectSystem. Dropped: the fork's ScaleByQuantity flag (Wizden hands effects a ready scale) and the
// Shitmed limb targeting arguments (nubody damages the whole mob).

using Content.Shared._ft14.EntityEffects.Effects;
using Content.Shared._ft14.Medical.Cryogenics;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.EntityEffects;
using Content.Shared.Temperature.Components;

namespace Content.Server._ft14.EntityEffects.Effects;

/// <inheritdoc cref="EntityEffectSystem{T,TEffect}"/>
public sealed partial class TemperatureScaledHealthChangeEntityEffectSystem : EntityEffectSystem<DamageableComponent, TemperatureScaledHealthChange>
{
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private EntityQuery<MisfitsInsideCryoPodComponent> _insideQuery = default!;
    [Dependency] private EntityQuery<MisfitsCryoPodComponent> _podQuery = default!;
    [Dependency] private EntityQuery<TemperatureComponent> _temperatureQuery = default!;

    protected override void Effect(Entity<DamageableComponent> ent, ref EntityEffectEvent<TemperatureScaledHealthChange> args)
    {
        var effect = args.Effect;

        var multiplier = -effect.MaxMultiplier * effect.OutsidePodFraction;
        if (IsInsideCryoPod(ent.Owner) && _temperatureQuery.TryComp(ent, out var temperature))
        {
            var span = effect.WarmPoint - effect.ColdPoint;
            multiplier = 0f;
            if (span > 0f)
            {
                var t = Math.Clamp((temperature.Temperature - effect.ColdPoint) / span, 0f, 1f);
                // t=0 at/below ColdPoint -> +MaxMultiplier (full heal); t=1 at/above WarmPoint -> -MaxMultiplier (full harm)
                multiplier = effect.MaxMultiplier * (1f - 2f * t);
            }
        }

        _damageable.TryChangeDamage(
            ent.AsNullable(),
            effect.Damage * args.Scale * multiplier,
            effect.IgnoreResistances,
            interruptsDoAfters: false);
    }

    private bool IsInsideCryoPod(EntityUid target)
    {
        if (!_insideQuery.HasComp(target))
            return false;

        var parent = Transform(target).ParentUid;
        return _podQuery.HasComp(parent);
    }
}
