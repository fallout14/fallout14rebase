using Content.Shared.NPC.Components;

namespace Content.Shared.NPC.Systems;

/// <summary>
/// Methods purely meant to supply the "Exceptional" fields in comp NpcFactionMemberComponent
/// these are checked alongside normal faction relations and circumvent them if applied
/// Exceptional works on an entity per entity basis.
///
/// ignore overwrites ally/enemy
///
/// Every method takes the entity holding the exception first, then the entity it applies to.
///
/// Ensures NpcFactionMemberComponent on methods adding entity as ally/enemy/ignored
/// to help out other implementations that may not have NpcFactionMemberComponent set up
/// </summary>
public sealed partial class NpcFactionSystem
{
    /// <summary>
    /// Returns whether the entity from an enemy faction won't be attacked
    /// </summary>
    public bool IsIgnored(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return false;

        return ent.Comp.ExceptionalIgnored.Contains(target);
    }

    /// <summary>
    /// target will ignore entity even if enemy or ally. Effectively "invisible"
    /// </summary>
    public void IgnoreEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        ent.Comp ??= EnsureComp<NpcFactionMemberComponent>(ent);
        ent.Comp.ExceptionalIgnored.Add(target);
    }

    /// <summary>
    /// normal faction relations apply again for that ent
    /// </summary>
    public void UnignoreEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.ExceptionalIgnored.Remove(target);
    }

    /// <summary>
    /// Makes an entity always be considered hostile.
    /// </summary>
    public void AggroEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        ent.Comp ??= EnsureComp<NpcFactionMemberComponent>(ent);
        ent.Comp.ExceptionalHostiles.Add(target);
    }

    /// <summary>
    /// target not longer is forced to see ent as hostile
    /// wont do anything if faction views them as hostile
    /// </summary>
    public void DeAggroEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.ExceptionalHostiles.Remove(target);
    }

    /// <summary>
    /// target views ent as ally
    /// </summary>
    public void AllyEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        ent.Comp ??= EnsureComp<NpcFactionMemberComponent>(ent);
        ent.Comp.ExceptionalFriendlies.Add(target);
    }

    /// <summary>
    /// Makes an entity no longer be considered hostile, if it was.
    /// Doesn't apply to regular faction hostilities.
    /// </summary>
    public void DeAllyEntity(Entity<NpcFactionMemberComponent?> ent, EntityUid target)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.ExceptionalFriendlies.Remove(target);
    }
}
