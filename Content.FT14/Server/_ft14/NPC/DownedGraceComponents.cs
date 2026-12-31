// #Astra Added - downed-target grace: a mob leaves someone it put in crit alone for a while after they get back up
using Content.Shared.NPC.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._ft14.NPC;

/// <summary>
/// A mob with this stops "crit camping". When someone it is fighting goes into crit, it and its packmates with
/// this component ignore them until <see cref="Grace"/> seconds after they are back on their feet.
/// The grace ends early if they hurt any mob of the pack's faction. See <see cref="DownedGraceSystem"/>.
/// </summary>
[RegisterComponent]
public sealed partial class NPCDownedTargetGraceComponent : Component
{
    /// <summary>
    /// Seconds the target is left alone after it returns to Alive.
    /// </summary>
    [DataField]
    public float Grace = 30f;

    /// <summary>
    /// Packmates within this many tiles of the mob give the same grace.
    /// </summary>
    [DataField]
    public float Range = 14f;
}

/// <summary>
/// Put on whoever was downed, for as long as mobs are leaving them alone. Not meant for prototypes.
/// </summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class NPCDownedGraceTargetComponent : Component
{
    /// <summary>
    /// The mobs this system told to ignore us. Mobs that already ignored us for another reason are not in here.
    /// </summary>
    [ViewVariables]
    public HashSet<EntityUid> Mobs = new();

    /// <summary>
    /// Factions of those mobs. Hurting any mob of these ends the grace.
    /// </summary>
    [ViewVariables]
    public HashSet<ProtoId<NpcFactionPrototype>> Factions = new();

    /// <summary>
    /// Seconds of grace once we are back up, the longest any of the mobs asked for.
    /// </summary>
    [ViewVariables]
    public float Grace;

    /// <summary>
    /// When the grace runs out. Null while we are still down or dead.
    /// </summary>
    [ViewVariables]
    public TimeSpan? EndTime;

    /// <summary>
    /// When we died, null while alive or in crit. A body that stays dead too long is dropped.
    /// </summary>
    [ViewVariables]
    public TimeSpan? DeadSince;

    /// <summary>
    /// When the system next looks around us for mobs of the pack that arrived after we went down.
    /// </summary>
    [ViewVariables]
    public TimeSpan NextScan;
}
