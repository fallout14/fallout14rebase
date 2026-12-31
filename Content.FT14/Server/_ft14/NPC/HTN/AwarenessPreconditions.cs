// #Astra Added - HTN checks for the awareness repair: is the mob away from its post, does it remember an attacker
using Content.Server._ft14.NPC.Routes;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Robust.Shared.Map;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// #Astra Added - true when the mob has a post and is standing further from it than the range.
/// False for mobs on a waypoint route, those go where the route says.
/// </summary>
public sealed partial class AwayFromPostPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>
    /// Blackboard key that holds the post.
    /// </summary>
    [DataField]
    public string TargetKey = AwarenessNPCSystem.HomeKey;

    /// <summary>
    /// Blackboard key a mob can set to choose how far it may stand from its post.
    /// </summary>
    [DataField]
    public string RangeKey = "HomeRange";

    /// <summary>
    /// How far from the post still counts as being at it, for mobs that don't set the key.
    /// Keep it above the range the walk back stops at, or the mob shuffles on the edge.
    /// </summary>
    [DataField]
    public float Range = 2.5f;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var home, _entManager) ||
            !blackboard.TryGetValue<EntityCoordinates>(NPCBlackboard.OwnerCoordinates, out var coordinates, _entManager))
        {
            return false;
        }

        // The grid the post was on is gone
        if (!_entManager.EntityExists(home.EntityId))
            return false;

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_entManager.HasComponent<NPCRouteFollowerComponent>(owner))
            return false;

        var range = blackboard.GetValueOrDefault<float>(RangeKey, _entManager);

        if (range <= 0f)
            range = Range;

        // Different maps: nothing to walk to
        if (!coordinates.TryDistance(_entManager, _transform, home, out var distance))
            return false;

        var awareness = _entManager.System<AwarenessNPCSystem>();

        if (distance <= range)
        {
            awareness.AtPost(blackboard);
            return false;
        }

        // False once the walk back has been going nowhere for a while, see the method
        return awareness.CheckReturn(owner, distance);
    }
}

/// <summary>
/// #Astra Added - true while the mob remembers where it was last hit from and has not gone to look yet.
/// </summary>
public sealed partial class AttackerRememberedPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    /// <summary>
    /// Blackboard key that holds where the hit came from.
    /// </summary>
    [DataField]
    public string TargetKey = AwarenessNPCSystem.AttackerKey;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var spot, _entManager) ||
            !_entManager.EntityExists(spot.EntityId))
        {
            return false;
        }

        return _entManager.System<AwarenessNPCSystem>().RemembersAttacker(blackboard);
    }
}
