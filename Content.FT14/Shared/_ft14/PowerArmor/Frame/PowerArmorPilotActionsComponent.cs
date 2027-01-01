// #Cythisiax Added - Power armour frame: remembers what the frame granted its pilot so it can be taken back.
namespace Content.Shared._ft14.PowerArmor.Frame;

/// <summary>
/// Runtime bookkeeping on the pilot while inside a power armour frame. Server side only, never saved or networked.
/// Removed when the pilot leaves.
/// </summary>
[RegisterComponent]
public sealed partial class PowerArmorPilotActionsComponent : Component
{
    public EntityUid? Frame;

    /// <summary>The helmet part the pilot currently holds actions from.</summary>
    public EntityUid? Helmet;

    public EntityUid? LightAction;

    public EntityUid? MapAction;

    /// <summary>True when this system added SwitchableNightVision to the pilot, so it is also the one to remove it.</summary>
    public bool AddedNightVision;

    public bool AddedThermalVision;

    /// <summary>The torso part the pilot currently holds the climate action from.</summary>
    public EntityUid? Torso;

    public EntityUid? ClimateAction;
}
