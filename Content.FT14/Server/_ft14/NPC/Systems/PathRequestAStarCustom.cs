// #Cythisiax Added - ported from fork Content.Server/_Misfits/NPC/Systems/PathRequestAStarCustom.cs
using System.Threading;
using Content.Server._ft14.NPC.Components;
using Robust.Shared.Map;

namespace Content.Server.NPC.Pathfinding;

// just like AStarPathRequest, but depends on a comp for yaml customization
public sealed class AStarCustomPathRequest : PathRequest
{

    public EntityCoordinates End;

    /// <summary>
    /// How close we need to be to the end node to be considered as arrived.
    /// </summary>
    public float Distance;

    // Misfit Change: comp
    // further custom stuff can be added here
    public PathfindingCustomizableComponent Comp;

    // #Astra Added - running totals and settings for the total expansion cap and the smashing cost floor.
    // The settings are copied from the CVars once, when the request first runs.
    /// <summary>
    /// How many tiles this request has checked across all of its time slices.
    /// </summary>
    public int Expansions;

    /// <summary>
    /// The request returns NoPath once <see cref="Expansions"/> reaches this. 0 means no limit.
    /// </summary>
    public int MaxExpansions;

    /// <summary>
    /// The least that breaking through an obstacle adds to a tile's cost.
    /// </summary>
    public float SmashCostFloor;

    public AStarCustomPathRequest(
        EntityCoordinates start,
        EntityCoordinates end,
        PathFlags flags,
        float distance,
        int layer,
        int mask,
        PathfindingCustomizableComponent comp,
        CancellationToken cancelToken) : base(start, flags, layer, mask, cancelToken)
    {
        Distance = distance;
        End = end;
        Comp = comp;
    }



}
