// #Cythisiax - ported from fork (replaces RobotWeaponPickupBlacklist system)

using System.Runtime.CompilerServices;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.Events;
using Content.Shared.Item;

using Content.Shared.Whitelist;


namespace Content.Shared._ft14.Silicon;

/// <summary>
/// simple system to block picking up items.
/// By default doesnt block other entities
/// inserting item into your hand (ie someone else handing over an item via strip menu)
/// </summary>
public sealed partial class ItemPickupBlockerSystem : EntitySystem
{
    [Robust.Shared.IoC.Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Robust.Shared.IoC.Dependency] private SharedHandsSystem _hands = default!;

    /// <summary>
    /// blocks pickup attempts if <see cref="Passes"/> returns false
    /// </summary>
    [SubscribeLocalEvent]
    private void OnPickupAttempt(Entity<ItemPickupBlockerComponent> ent, ref PickupAttemptEvent ev)
    {
        if (ev.Cancelled)
            return;

        if (!Passes(ent, ev.Item))
            ev.Cancel();
    }
    /// <summary>
    /// allows equip events to be blocked via <see cref="Passes"/>
    /// if <see cref="ItemPickupBlockerComponent.AllowHandOver"/> is enabled
    /// only applies for hand slots. Use another comp/system for anything outside hands
    /// </summary>
    [SubscribeLocalEvent]
    private void OnHandEquipAttempt(Entity<ItemPickupBlockerComponent> ent, ref IsEquippingAttemptEvent ev)
    {
        if (!ent.Comp.AllowHandOver || ev.Cancelled || !_hands.TryGetHand(ent.Owner, ev.Slot, out _) )
            return;

        if (!Passes(ent, ev.Equipment))
            ev.Cancel();
    }
    /// <summary>
    /// whitelist logic based on <see cref="ItemPickupBlockerComponent"/>
    /// logic is configurable via comp
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Passes(Entity<ItemPickupBlockerComponent> ent, EntityUid item)
    {
        var comp = ent.Comp;

        bool blacklist = !_whitelist.IsWhitelistPass(comp.Blacklist, item);
        bool whitelist = _whitelist.IsWhitelistPass(comp.Whitelist, item);

        bool pass = blacklist && whitelist ||
                     comp.WhitelistOverridesBlacklist && whitelist ||
                     comp.BlockOnlyOnBlacklist && blacklist; // only care abt blacklist

        return pass;
    }
}
