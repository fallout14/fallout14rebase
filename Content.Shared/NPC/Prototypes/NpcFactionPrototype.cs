using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Validation;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype.Array;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;

namespace Content.Shared.NPC.Prototypes;

/// <summary>
/// Contains data about this faction's relations with other factions.
/// </summary>
[Prototype, TypeSerializer]
public sealed partial class NpcFactionPrototype : IPrototype, IInheritingPrototype, ISerializationHooks
{
    [ParentDataField(typeof(AbstractPrototypeIdArraySerializer<NpcFactionPrototype>))]
    public string[]? Parents { get; private set; }

    [NeverPushInheritance]
    [AbstractDataField]
    public bool Abstract { get; private set; }

    [ViewVariables]
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// yurp
    /// </summary>
    [IncludeDataField(customTypeSerializer: typeof(FactionRelations)),AlwaysPushInheritance]
    public FactionRelations Relations;

    void ISerializationHooks.AfterDeserialization()
    {
        Relations.ProtoId = ID;
        if (!Relations.AllowSelfHate)
            Relations.Hostile.Remove(ID);
        if(Relations.FriendSelf && !Abstract)
            Relations.Friendly.Add(ID);
    }
}

[DataDefinition]
public partial struct FactionRelations : ITypeReader<FactionRelations, MappingDataNode>
{
    private static ProtoId<NpcFactionPrototype> _invalidId = new("Invalid");

    public ProtoId<NpcFactionPrototype> ProtoId = _invalidId;

    /// <summary>
    /// If true, friendly factions are removed from hostile. Otherwise hostile factions are removed from friendly.
    /// </summary>
    [DataField]
    public bool FriendlyOverwrites = true;
    /// <summary>
    /// If true faction adds itself as friend. Sometimes do not want this
    /// if we want them to hate/ignore eachother
    /// </summary>
    [DataField]
    public bool FriendSelf = true;

    /// <summary>
    /// If false, a faction can't be hostile to itself.
    /// </summary>
    [DataField]
    public bool AllowSelfHate = false;

    /// <summary>
    /// Fallback factions for an entity that has no other factions.
    /// </summary>
    [DataField, AlwaysPushInheritance]
    public List<ProtoId<NpcFactionPrototype>> BaseFactions = new();

    [DataField, AlwaysPushInheritance]
    public List<ProtoId<NpcFactionPrototype>> Friendly = new();

    [DataField, AlwaysPushInheritance]
    public List<ProtoId<NpcFactionPrototype>> Hostile = new();

    /// <summary>
    /// This is what applies the configurable yaml rules such as friendlies overwriting hostiles.
    /// </summary>
    public FactionRelations Read(
        ISerializationManager serializationManager,
        MappingDataNode node,
        IDependencyCollection dependencies,
        SerializationHookContext hookCtx,
        ISerializationContext? context = null,
        ISerializationManager.InstantiationDelegate<FactionRelations>? instanceProvider = null)
    {

        var friends = node.ContainsKey("friendly")
            ? serializationManager.Read<List<ProtoId<NpcFactionPrototype>>>(node.Get("friendly"), notNullableOverride: true)
            : new List<ProtoId<NpcFactionPrototype>>();
        var hostiles = node.ContainsKey("hostile")
            ? serializationManager.Read<List<ProtoId<NpcFactionPrototype>>>(node.Get("hostile"), notNullableOverride: true)
            : new List<ProtoId<NpcFactionPrototype>>();
        var baseFactions = node.ContainsKey("baseFactions")
            ? serializationManager.Read<List<ProtoId<NpcFactionPrototype>>>(node.Get("baseFactions"), notNullableOverride: true)
            : new List<ProtoId<NpcFactionPrototype>>();


        var friendlyOverwrites = !node.ContainsKey("friendlyOverwrites") || node.Get<ValueDataNode>("friendlyOverwrites").AsBool();
        var friendSelf = !node.ContainsKey("FriendSelf") || node.Get<ValueDataNode>("FriendSelf").AsBool();
        var selfHate = node.ContainsKey("allowSelfHate") && node.Get<ValueDataNode>("allowSelfHate").AsBool();

        if (friendlyOverwrites)
        {
            foreach (var friend in friends)
                hostiles.Remove(friend);
        }
        else
        {
            foreach (var hostile in hostiles)
                friends.Remove(hostile);
        }

        return new FactionRelations
        {
            FriendlyOverwrites = friendlyOverwrites,
            AllowSelfHate = selfHate,
            BaseFactions = baseFactions,
            FriendSelf = friendSelf,
            Friendly = friends,
            Hostile = hostiles,
        };

    }

    public ValidationNode Validate(ISerializationManager serializationManager,
        MappingDataNode node,
        IDependencyCollection dependencies,
        ISerializationContext? context = null)
    {
        return serializationManager.ValidateNode<FactionRelations>(node, context);
    }
}

/// <summary>
/// Cached data for the faction prototype. Is modified at runtime, whereas the prototype is not.
/// </summary>
public record struct FactionData
{
    [ViewVariables]
    public bool AllowSelfHate;

    [ViewVariables]
    public HashSet<ProtoId<NpcFactionPrototype>> BaseFactions;

    [ViewVariables]
    public HashSet<ProtoId<NpcFactionPrototype>> Friendly;

    [ViewVariables]
    public HashSet<ProtoId<NpcFactionPrototype>> Hostile;
}
