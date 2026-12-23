// #Cythisiax Added - the lists that say which mobs and guns can stand in for each other when a map loads.
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._ft14.MapRolls;

/// <summary>
/// A bunch of mobs from one faction that are about as dangerous as each other. A mob spot on a map that has
/// one of these can turn into any of the others.
/// </summary>
[Prototype]
public sealed partial class F14MobRollPoolPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// The mobs, sorted into kinds, like one kind per animal or per raider gang. The kind gets picked first
    /// with even odds, then a mob from it, so having ten Securitron paint jobs doesn't make Securitrons common.
    /// </summary>
    [DataField(required: true)]
    public Dictionary<string, List<EntProtoId>> Kinds = new();

    /// <summary>
    /// Mobs that get swapped for one from this pool when a map has them, but that nothing ever turns into.
    /// </summary>
    [DataField]
    public List<EntProtoId> OnlyReplaced = new();

    /// <summary>
    /// Spots close to each other all get the same kind, so a nest is one animal and a camp is one gang.
    /// </summary>
    [DataField]
    public bool SameKindNearby;

    /// <summary>
    /// Pools with the same camp name share the kind too, so a gang's gunmen match its knife guys.
    /// Left empty, the pool only shares with itself.
    /// </summary>
    [DataField]
    public string? Camp;
}

/// <summary>
/// Guns of the same type and loot tier. A gun placed on a map can turn into any other one in its list.
/// </summary>
[Prototype]
public sealed partial class F14GunRollPoolPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// The loot tier. A gun that sits in more than one pool rolls from its lowest tier.
    /// </summary>
    [DataField(required: true)]
    public int Tier;

    [DataField(required: true)]
    public List<EntProtoId> Guns = new();
}

/// <summary>
/// The rules for what gets left alone, and which ammo goes with which round.
/// </summary>
[Prototype]
public sealed partial class F14MapRollRulesPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// Map files where the guns never change, like the Vault.
    /// </summary>
    [DataField]
    public List<ResPath> KeepGunsOn = new();

    /// <summary>
    /// Guns this close to where a job starts are that faction's own and never change.
    /// </summary>
    [DataField]
    public float JobStartRange = 35f;

    /// <summary>
    /// Jobs that start all over the place and don't own a base, so guns near them still roll.
    /// </summary>
    [DataField]
    public List<ProtoId<JobPrototype>> JobsWithoutBase = new();

    /// <summary>
    /// How close mob spots have to be to count as the same nest or camp.
    /// </summary>
    [DataField]
    public float CampRange = 15f;

    /// <summary>
    /// How close loose ammo has to be to a gun to change along with it.
    /// </summary>
    [DataField]
    public float AmmoRange = 2f;

    /// <summary>
    /// The ammo box and speed loader for each round.
    /// </summary>
    [DataField]
    public Dictionary<EntProtoId, F14RollAmmo> Ammo = new();
}

[DataDefinition]
public sealed partial class F14RollAmmo
{
    /// <summary>
    /// Boxes that hold this round. The first one is what another box turns into.
    /// </summary>
    [DataField(required: true)]
    public List<EntProtoId> Boxes = new();

    /// <summary>
    /// Handed out in place of a magazine when the gun has none.
    /// </summary>
    [DataField]
    public EntProtoId? Loader;
}
