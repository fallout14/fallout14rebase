// #Cythisiax Added - ported from fork Content.Shared/Nyanotrasen/NPC/Systems/FactionSystem.Items.cs
// Ported as a standalone system instead of a partial of NpcFactionSystem, so Wizden's NpcFactionSystem.Initialize is not touched.

using System.Diagnostics.CodeAnalysis;
using Content.Shared._ft14.NPC.Components.Faction;
using Content.Shared.Clothing.Components;
using Content.Shared.Inventory.Events;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Prototypes;
using Content.Shared.NPC.Systems;
using Content.Shared.PDA;
using Robust.Shared.Containers;
using Robust.Shared.Timing;
using Robust.Shared.Prototypes;

namespace Content.Shared._ft14.NPC.Systems;

/// <summary>
/// Adds the faction from <see cref="ClothingAddFactionComponent"/> to the wearer while the clothing is equipped.
/// </summary>
public sealed partial class ClothingAddFactionSystem : EntitySystem
{
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ClothingAddFactionComponent, GotEquippedEvent>(OnClothingEquipped);
        SubscribeLocalEvent<ClothingAddFactionComponent, GotUnequippedEvent>(OnClothingUnequipped);
        SubscribeLocalEvent<ClothingAddFactionComponent, EntGotInsertedIntoContainerMessage>(OnInsert);
        SubscribeLocalEvent<ClothingAddFactionComponent, EntGotRemovedFromContainerMessage>(OnEject);
    }

    private void OnClothingEquipped(EntityUid uid, ClothingAddFactionComponent component, GotEquippedEvent args)
    {
        if (!TryComp<ClothingComponent>(uid, out var clothing))
            return;

        if (!clothing.Slots.HasFlag(args.SlotFlags))
            return;

        if (!TryComp<NpcFactionMemberComponent>(args.EquipTarget, out var factionComponent))
            return;

        if (_npcFaction.IsMember((args.EquipTarget, factionComponent), component.Faction))
            return;

        component.IsActive = true;
        _npcFaction.AddFaction(args.EquipTarget, component.Faction);
        Dirty(uid, component);
    }

    private void OnClothingUnequipped(EntityUid uid, ClothingAddFactionComponent component, GotUnequippedEvent args)
    {
        if (!component.IsActive)
            return;

        component.IsActive = false;

        _npcFaction.RemoveFaction(args.EquipTarget, component.Faction);
        Dirty(uid, component);
    }

    /// <summary>
    /// check if an ID was put into a PDA.
    /// If inserted into PDA gives the PDA its faction/comp.
    /// If the PDA is already worn, the wearer gets it right away,
    /// No equip event
    /// </summary>
    private void OnInsert(Entity<ClothingAddFactionComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        var pda = args.Container.Owner;
        if (_timing.ApplyingState || args.Container.ID != PdaComponent.PdaIdSlotId || !HasComp<PdaComponent>(pda))
            return;

        var pdaFaction = EnsureComp<ClothingAddFactionComponent>(pda);
        pdaFaction.Faction = ent.Comp.Faction;
        Dirty(pda, pdaFaction);

        pdaFaction.IsActive = TryGetIdSlotWearer(pda, out var wearer);
        if(wearer.HasValue)
            _npcFaction.AddFaction(wearer.Value, ent.Comp.Faction);
    }
    /// <summary>
    /// for when comp is attached to id, check if id was inside a PDA.
    /// If was inside pda, overwrite pda's own faction comp and remove wearer from faction
    /// </summary>
    private void OnEject(Entity<ClothingAddFactionComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        var pda = args.Container.Owner;
        if (_timing.ApplyingState || args.Container.ID != PdaComponent.PdaIdSlotId || !TryComp<ClothingAddFactionComponent>(pda, out var pdaFaction))
            return;

        if(pdaFaction.IsActive && TryGetIdSlotWearer(pda, out var wearer))
            _npcFaction.RemoveFaction(wearer.Value, pdaFaction.Faction);

        pdaFaction.IsActive = false;
        pdaFaction.Faction = string.Empty;
        Dirty(pda, pdaFaction);
    }

    private bool TryGetIdSlotWearer(EntityUid pda,[NotNullWhen(true)] out EntityUid? wearer)
    {
        wearer = null;
        if (!_container.TryGetContainingContainer((pda, null, null), out var container) || container.ID != "id")
            return false;

        wearer = container.Owner;
        return true;
    }


}
