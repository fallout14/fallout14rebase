using Content.Shared._ft14.StealthBoy; // #Cythisiax Edited - Stealth Boy NPC detection
using Content.Shared.NPC.Components;
using Content.Shared.Stealth; // #Cythisiax Edited - Stealth Boy NPC detection
using Content.Shared.Stealth.Components; // #Cythisiax Edited - Stealth Boy NPC detection
using Robust.Shared.Timing; // #Cythisiax Edited - Stealth Boy NPC detection

namespace Content.Shared.NPC.Systems;

/// <summary>
/// Used by the NPC systems for detecting things like hostiles.
/// </summary>
public sealed partial class NpcFactionSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private StealthSystem _stealth = default!; // #Cythisiax Edited - Stealth Boy NPC detection

    // #Cythisiax Edited - Stealth Boy NPC detection: cloaked users above this visibility stay visible to NPCs.
    private const float NpcDetectionVisibility = 0.15f;

    public IEnumerable<EntityUid> GetNearbyHostiles(Entity<NpcFactionMemberComponent?> ent, float range)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return Array.Empty<EntityUid>();

        return GetNearbyHostiles(ent, ent.Comp, range);
    }

    public IEnumerable<EntityUid> GetNearbyFriendlies(Entity<NpcFactionMemberComponent?> ent, float range)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return Array.Empty<EntityUid>();

        return GetNearbyFriendlies(ent, ent.Comp, range);
    }

    private IEnumerable<EntityUid> GetNearbyHostiles(EntityUid entity, NpcFactionMemberComponent comp, float range)
    {
        foreach (var ent in GetDetectableMembers(entity, range))
        {
            if (IsEntityHostile(comp, ent))
                yield return ent.Owner;
        }
    }

    private IEnumerable<EntityUid> GetNearbyFriendlies(EntityUid entity, NpcFactionMemberComponent comp, float range)
    {
        foreach (var ent in GetDetectableMembers(entity, range))
        {
            if (IsEntityFriendly(comp, ent))
                yield return ent.Owner;
        }
    }
    /// TODO: this should just be something in npc utility query
    /// <summary>
    /// Faction members in range that an NPC is able to notice.
    /// </summary>
    private IEnumerable<Entity<NpcFactionMemberComponent>> GetDetectableMembers(EntityUid entity, float range)
    {
        var xform = Transform(entity);
        foreach (var ent in _lookup.GetEntitiesInRange<NpcFactionMemberComponent>(_xform.GetMapCoordinates((entity, xform)), range))
        {
            if (ent.Owner == entity)
                continue;

            // #Cythisiax Fixed - a pilot hidden in power armour can't be attacked, the frame is listed in their place
            if (_powerArmor.IsHiddenPilot(ent.Owner))
                continue;

            // #Cythisiax Edited - deeply cloaked Stealth Boy users don't show up on NPC senses,
            // unless a recent attack has given them away.
            if (HasComp<StealthBoyActiveComponent>(ent.Owner) &&
                _stealth.GetVisibility(ent.Owner) <= NpcDetectionVisibility)
                continue;

            yield return ent;
        }
    }
}
