// #Cythisiax Added - fork NPC AI (keep distance, flee, reload, heal): HTN classes in _ft14; Wizden's HTN finds them by reflection
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared.Damage.Components; // #Cythisiax Edited - Wizden moved DamageableComponent; its total is read through DamageableSystem
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs; // #Astra Added
using Content.Shared.Mobs.Components; // #Astra Added
using Content.Shared.Mobs.Systems;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// #Cythisiax Added - true when this mob has taken more than the given share of the damage it takes to die.
/// #Astra Changed - the share is of the damage it takes to go critical, when the mob has a critical state.
/// It is opt in. If the mob has no value under the key then it never counts as hurt enough.
/// That is how raiders and animals can run away while super mutants, deathclaws and robots never do.
/// </summary>
public sealed partial class SelfHealthBelowPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    /// <summary>
    /// Blackboard key holding the fraction of health left (0 to 1) at which we count as hurt. No key means no.
    /// </summary>
    [DataField]
    public string ThresholdKey = "FleeHealthFraction";

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<float>(ThresholdKey, out var threshold, _entManager) || threshold <= 0f)
            return false;

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<DamageableComponent>(owner, out var damageable))
            return false;

        var thresholds = _entManager.System<MobThresholdSystem>();

        // #Astra Changed - C4 (FLOW-08): measured against going down, not dying. Raiders drop at 50 and die at 100,
        // so against the dead threshold "a quarter left" meant 75 damage and a standing raider never got there.
        // Mobs with no critical state still use the dead threshold.
        if (!_entManager.TryGetComponent<MobThresholdsComponent>(owner, out var mobThresholds))
            return false;

        if (!thresholds.TryGetThresholdForState(owner, MobState.Critical, out var limit, mobThresholds) &&
            !thresholds.TryGetThresholdForState(owner, MobState.Dead, out limit, mobThresholds))
        {
            return false;
        }

        var damage = _entManager.System<DamageableSystem>().GetTotalDamage((owner, damageable));
        return IsBelow(damage.Float(), limit.Value.Float(), threshold);
    }

    /// <summary>
    /// #Astra Added - is the share of health left, counted up to <paramref name="limit"/> damage, under <paramref name="fraction"/>.
    /// </summary>
    public static bool IsBelow(float damage, float limit, float fraction)
    {
        if (limit <= 0f)
            return false;

        return 1f - damage / limit < fraction;
    }
}
