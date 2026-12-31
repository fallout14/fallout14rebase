// #Astra Added - what an NPC remembers about its gun between shots: refilling, failing shots, a blocked fire line, a sidestep
using Robust.Shared.Map;

namespace Content.Server._ft14.NPC;

/// <summary>
/// Added by <see cref="Content.Server.NPC.Systems.NPCCombatSystem"/> the first time an NPC needs it. Nothing here is saved.
/// Only NPC code reads it, so it does nothing to a player controlling the same mob.
/// </summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class NpcCombatGunStateComponent : Component
{
    /// <summary>
    /// The built-in gun ran dry and is filling up. The NPC holds fire until it is full.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public bool Reloading;

    /// <summary>
    /// When the gun ran dry. The reload is called off ft14.npc.magazine_reload_max seconds after this, full or not.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan ReloadStarted;

    /// <summary>
    /// When the current run of failed shots started. Null while shots work.
    /// </summary>
    [ViewVariables]
    public TimeSpan? FailingSince;

    [ViewVariables]
    public TimeSpan LastFailedShot;

    /// <summary>
    /// Shots kept failing, so "do I have ammo" checks say no until this time.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan JammedUntil;

    /// <summary>
    /// Something the bullet would hit is between us and the target. Read by NpcCombatFireLineClearPrecondition.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan FireLineBlockedUntil;

    /// <summary>
    /// The bullet path is only checked until this time. Pushed forward by NpcCombatFireLineClearPrecondition every
    /// time it is looked at, so only mobs whose plan has a branch for a blocked path are checked.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan BulletCheckOptIn;

    /// <summary>
    /// When the bullet path became blocked and has stayed blocked since. Null while it is clear.
    /// </summary>
    [ViewVariables]
    public TimeSpan? BulletBlockedSince;

    [ViewVariables]
    public TimeSpan LastBulletBlocked;

    /// <summary>
    /// While walking with a blocked path the answer is reused until this time.
    /// </summary>
    [ViewVariables]
    public TimeSpan BulletRecheck;

    /// <summary>
    /// The gun operator was failed once for this blocked path, so the plan has had its chance to move somewhere better.
    /// </summary>
    [ViewVariables]
    public bool RepositionTried;

    /// <summary>
    /// Gave up on a clear shot. Until this time the bullet path is not checked and the NPC shoots at whatever is in the way.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan FireAnywayUntil;

    /// <summary>
    /// A friend is in the line of fire. Until this time the check is not repeated and the NPC holds fire.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan AllyBlockedUntil;

    /// <summary>
    /// Where we are stepping to get a friend out of the line of fire. Null when not sidestepping.
    /// </summary>
    [ViewVariables]
    public EntityCoordinates? SidestepCoordinates;

    [ViewVariables]
    public TimeSpan SidestepEnd;

    [ViewVariables]
    public TimeSpan NextSidestep;
}
