// #Cythisiax Added - ported from fork Content.Shared/Nyanotrasen/NPC/Components/Faction/ClothingAddFactionComponent.cs
using Content.Shared.NPC.Prototypes;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._ft14.NPC.Components.Faction;

/// <summary>
/// Allows clothing to add a faction to you when you wear it.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ClothingAddFactionComponent : Component
{
    /// <summary>
    /// Whether this clothing currently holds the faction on its wearer.
    /// </summary>
    [AutoNetworkedField]
    public bool IsActive = false;

    /// <summary>
    /// Faction added
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite),
     DataField("faction", required: true),
     AutoNetworkedField]
    public ProtoId<NpcFactionPrototype> Faction = "";
}
