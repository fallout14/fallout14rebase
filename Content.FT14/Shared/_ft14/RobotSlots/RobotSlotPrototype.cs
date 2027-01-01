// #Cythisiax Added - faction robot slots, one lobby job per faction where the player picks their robot body after spawning
using System.Linq;
using System.Numerics;
using Content.Shared.Dataset;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype.Array;

namespace Content.Shared._ft14.RobotSlots;

/// <summary>
/// Ties a robot job to the list of robot bodies a player can pick from when they spawn into it.
/// They pick a body and a name before they spawn, the first body is picked to start with. #Cythisiax Edited - the pick now happens before spawning
/// Faction slots usually parent the shared list and only set their job and faction mark.
/// </summary>
[Prototype]
public sealed partial class RobotSlotPrototype : IPrototype, IInheritingPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [ParentDataField(typeof(AbstractPrototypeIdArraySerializer<RobotSlotPrototype>))]
    public string[]? Parents { get; private set; }

    [NeverPushInheritance]
    [AbstractDataField]
    public bool Abstract { get; private set; }

    /// <summary>
    /// The job that opens this picker. Left empty on the shared base lists.
    /// </summary>
    [DataField]
    public ProtoId<JobPrototype>? Job;

    /// <summary>
    /// Every robot body the player can pick, in the order shown.
    /// </summary>
    [DataField]
    public List<RobotSlotChoice> Choices = new();

    /// <summary>
    /// Extra bodies only this faction gets, added after the shared list. Handy for faction painted C-27s.
    /// </summary>
    [DataField]
    public List<RobotSlotChoice> ExtraChoices = new();

    /// <summary>
    /// Bodies from the shared list this faction doesn't get.
    /// </summary>
    [DataField]
    public List<ProtoId<SpeciesPrototype>> RemovedSpecies = new();

    private List<RobotSlotChoice>? _allChoices;

    /// <summary>
    /// The shared list and the faction extras together, in the order the popup shows them.
    /// </summary>
    public IReadOnlyList<RobotSlotChoice> AllChoices => _allChoices ??= Choices
        .Where(choice => choice.Species is not { } species || !RemovedSpecies.Contains(species))
        .Concat(ExtraChoices)
        .ToList();

    /// <summary>
    /// The sprite file holding the faction badge drawn on top of the robot, or empty for no badge.
    /// </summary>
    [DataField]
    public string? MarkRsi;

    /// <summary>
    /// Which badge inside that sprite file to use.
    /// </summary>
    [DataField]
    public string? MarkState;
}

/// <summary>
/// One robot body on the picker. Give it a robot species, or a plain mob for bodies that aren't a species like an Eyebot.
/// </summary>
[DataDefinition]
public sealed partial class RobotSlotChoice
{
    /// <summary>
    /// Robot species to spawn as. This gets the full job spawn with the nav card and everything.
    /// </summary>
    [DataField]
    public ProtoId<SpeciesPrototype>? Species;

    /// <summary>
    /// A plain mob to spawn instead of a species, for robots with no species of their own.
    /// </summary>
    [DataField]
    public EntProtoId? Entity;

    /// <summary>
    /// Button text, if the species or mob name doesn't read well on its own.
    /// </summary>
    [DataField]
    public LocId? Name;

    /// <summary>
    /// If set the robot gets a random name from this list instead of the character's name.
    /// </summary>
    [DataField]
    public ProtoId<DatasetPrototype>? NameDataset;

    /// <summary>
    /// Where the faction badge sits on this body, in tiles from the middle of the sprite.
    /// </summary>
    [DataField]
    public Vector2 MarkOffset = Vector2.Zero;

    /// <summary>
    /// Extra components put on this body after it spawns, on top of the job's own extras.
    /// Handy when two bodies on one slot need different settings, like their own call sign format.
    /// Server only, so server only components like the robot call sign don't trip up the client.
    /// </summary>
    [DataField(serverOnly: true)]
    public ComponentRegistry Components = new();

    // #Cythisiax Added - lets a body bring its own clothes, like a C-27 picked on a slot whose job has no gear for it
    /// <summary>
    /// Extra gear put on this body after it spawns, on top of anything the job already gave.
    /// </summary>
    [DataField]
    public ProtoId<StartingGearPrototype>? StartingGear;
}
