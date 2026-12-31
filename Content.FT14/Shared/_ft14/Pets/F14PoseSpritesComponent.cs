// #Cythisiax Added - lets dogs sit and lie down with their own sit and lay sprites

using Content.Shared.Actions;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._ft14.Pets;

/// <summary>
/// Gives a mob a sitting sprite and a lying down sprite. Lying down uses the normal R key,
/// sitting uses the sit action button. Moving gets the mob back up from sitting.
/// The sprites only show while the mob is alive, crit and dead still use their own sprites.
/// Leave a state empty if that mob has no sprite for it, like a dog that inherits this but has its own art.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class F14PoseSpritesComponent : Component
{
    /// <summary>
    /// Sprite state to show while sitting, from the same rsi as the mob's normal sprite.
    /// Empty means no sit button at all.
    /// </summary>
    [DataField]
    public string SitState = string.Empty;

    /// <summary>
    /// Sprite state to show while lying down, from the same rsi as the mob's normal sprite.
    /// Empty means it just tips over on its side like people do.
    /// </summary>
    [DataField]
    public string LayState = string.Empty;

    /// <summary>
    /// The sit button it gets
    /// </summary>
    [DataField]
    public EntProtoId SitAction = "F14ActionSit";

    [DataField]
    public EntityUid? SitActionEntity;

    /// <summary>
    /// True while the mob is sitting
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool Sitting;
}

/// <summary>
/// Raised when the mob presses its sit button
/// </summary>
public sealed partial class F14SitActionEvent : InstantActionEvent;

[Serializable, NetSerializable]
public enum F14PoseVisuals : byte
{
    Sitting
}
