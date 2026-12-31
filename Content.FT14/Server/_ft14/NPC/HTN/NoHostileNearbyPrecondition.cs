// #Cythisiax Added - fork NPC AI (keep distance, flee, reload, heal): HTN classes in _ft14; Wizden's HTN finds them by reflection
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.Mobs;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// #Cythisiax Added - true when no living enemy is within the range. Used so a hurt mob only stops to heal when it is safe to.
/// </summary>
public sealed partial class NoHostileNearbyPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    /// <summary>
    /// Blackboard key for the range to check.
    /// </summary>
    [DataField]
    public string RangeKey = "HealSafeRange";

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var range = blackboard.GetValueOrDefault<float>(RangeKey, _entManager);

        if (range <= 0f)
            range = 3f;

        return !NpcHelpers.AnyLivingHostile(_entManager, owner, range);
    }
}

/// <summary>
/// #Cythisiax Added - small shared helper for the heal check and the heal operator.
/// </summary>
public static partial class NpcHelpers
{
    public static bool AnyLivingHostile(IEntityManager entManager, EntityUid owner, float range)
    {
        if (!entManager.TryGetComponent<NpcFactionMemberComponent>(owner, out var faction))
            return false;

        var factions = entManager.System<NpcFactionSystem>();
        var powerArmor = entManager.System<PowerArmorTargetSystem>();

        foreach (var hostile in factions.GetNearbyHostiles((owner, faction), range))
        {
            if (powerArmor.TryGetTargetState(hostile, out var state) && state == MobState.Alive)
                return true;
        }

        return false;
    }
}
