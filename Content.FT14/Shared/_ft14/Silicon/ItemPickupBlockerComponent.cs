// #Cythisiax Added - ported from fork (replaces RobotWeaponPickupBlacklist)
using Content.Shared.Whitelist;

namespace Content.Shared._ft14.Silicon;

/// <summary>
/// Prevents entities from picking up items based on a blacklist and/or whitelist
/// by default need to pass both whitelist and blacklist
/// </summary>
[RegisterComponent]
public sealed partial class ItemPickupBlockerComponent : Component
{
    /// <summary>
    /// Entities in blacklist cancel pick-up attempts
    /// </summary>
    [DataField]
    public EntityWhitelist? Blacklist;

    /// <summary>
    /// Entities in whitelist allow pick-up attempts
    /// </summary>
    [DataField]
    public EntityWhitelist? Whitelist;
    /// <summary>
    /// We only prevent an item pickup when it is blacklisted
    /// so we dont care if whitelist is false
    /// still affected by WhitelistOverridesBlacklist
    /// </summary>
    [DataField]
    public bool BlockOnlyOnBlacklist = false;

    /// <summary>
    /// A whitelist can override the result of a blacklist
    /// </summary>
    [DataField]
    public bool WhitelistOverridesBlacklist = false;
    /// <summary>
    /// allow other entities to pass items over to our hands
    /// </summary>
    [DataField]
    public bool AllowHandOver = true;

}
