using Content.Shared.Tools;
using Content.Shared.Whitelist;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._ft14.Materials;

/// <summary>
/// works like a tool on whitelisted items
/// </summary>
[RegisterComponent, NetworkedComponent, Access(typeof(FT14ReclaimerRefinerSystem))]
public sealed partial class FT14ReclaimerRefinerComponent : Component
{
    [DataField]
    public ProtoId<ToolQualityPrototype> Quality = "Slicing";

    [DataField(required: true)]
    public EntityWhitelist Whitelist = new();

    [DataField]
    public TimeSpan OutputIgnoreTime = TimeSpan.FromSeconds(3);
}
