using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._ft14.Materials;

/// <summary>
/// fresh reclaimer output, blacklisted so it doesnt eat it instantly
/// </summary>
[RegisterComponent, NetworkedComponent, Access(typeof(FT14ReclaimerRefinerSystem))]
[AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class FT14ReclaimerRefinedOutputComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan IgnoreUntil;
}
