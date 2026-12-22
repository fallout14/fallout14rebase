// #Cythisiax Added - marks a server bullet whose shooter already drew their own copy of it when they pulled the trigger
using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Shared._ft14.Weapons.Ranged.Prediction;

/// <summary>
/// Put on every bullet fired by a player's trigger pull. The shooter's game matches it to the copy it drew by the
/// tick of the shot and the bullet's place in the volley, and hides this one while the two agree.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class PredictedBulletComponent : Component
{
    /// <summary>Who fired it.</summary>
    [ViewVariables, AutoNetworkedField]
    public EntityUid? Shooter;

    /// <summary>The shooter's tick when they pulled the trigger.</summary>
    [ViewVariables, AutoNetworkedField]
    public GameTick Tick;

    /// <summary>Which bullet of the volley this is.</summary>
    [ViewVariables, AutoNetworkedField]
    public int Index;

    // Everything below is only filled in on the server.

    [ViewVariables]
    public NetUserId User;

    /// <summary>Where the bullet left the gun.</summary>
    [ViewVariables]
    public MapCoordinates Origin;

    /// <summary>Which way it flew off, length one.</summary>
    [ViewVariables]
    public Vector2 Direction;

    /// <summary>Tiles per second.</summary>
    [ViewVariables]
    public float Speed;

    /// <summary>What it already hit, so a late hit report can't count twice.</summary>
    [ViewVariables]
    public HashSet<EntityUid> Struck = new();

    /// <summary>The hit the shooter reported. Only the first report counts.</summary>
    public PredictedBulletClaim? Claim;
}

/// <summary>
/// A hit reported by the shooter, waiting for the server's bullet to get there.
/// </summary>
/// <param name="Target">What they hit.</param>
/// <param name="SeenTime">The moment in the server's past that they were looking at.</param>
/// <param name="Expires">When to give up waiting.</param>
public readonly record struct PredictedBulletClaim(EntityUid Target, TimeSpan SeenTime, TimeSpan Expires);

/// <summary>
/// Sent by the shooter when their copy of a bullet touches something that can move. Never trusted, only checked.
/// </summary>
[Serializable, NetSerializable]
public sealed class PredictedBulletHitEvent : EntityEventArgs
{
    /// <summary>The tick of the shot.</summary>
    public GameTick Tick;

    /// <summary>Which bullet of the volley.</summary>
    public int Index;

    public NetEntity Target;

    /// <summary>The newest server tick the shooter had when it hit, so the server knows what they saw.</summary>
    public GameTick SeenTick;
}
