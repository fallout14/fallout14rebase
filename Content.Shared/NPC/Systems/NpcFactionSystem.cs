using System.Collections.Frozen;
using System.Linq;
using System.Runtime.CompilerServices;
using Content.Shared._ft14.PowerArmor.Frame; // #Cythisiax Fixed - NPCs target piloted power armour
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared.NPC.Systems;

/// <summary>
///     Outlines faction relationships with each other.
///     F14: refactored. All faction relations and ally/enemy exceptions are handled here.
///
///     _factions stores all "global" but still mutable faction relations data.
///     NpcFactionMemberComponent is mainly used to check faction relations and is meant to be very mutable.
///
///     General rules applied when comps are refreshed are that any overlaps between friendly and hostile factions
///     are removed, so at most any mixes between 2+ factions makes you neutral.
///
///     The custom serializer can have friendlies overwrite hostiles and vice versa,
///     and by default it doesn't allow a faction to have itself as hostile (can be changed).
///
///     Neutrality is if you are NOT in both hostile and friendly sets.
///     Relations are one-way: A can be allied to B while B only knows that A is hostile in its own POV.
///
///     Hostiles: kill whoever is here
///     Neutral: do not care
///     Friendly: should care if attacked (retaliation system may need to be reworked still)
/// </summary>
public sealed partial class NpcFactionSystem : EntitySystem
{
    [Robust.Shared.IoC.Dependency] private PowerArmorTargetSystem _powerArmor = default!; // #Cythisiax Fixed - NPCs target piloted power armour

    /// <summary>
    /// To avoid prototype mutability we store an intermediary data class that gets used instead.
    /// Referred to as global or cached faction relations.
    /// </summary>
    private FrozenDictionary<string, FactionData> _factions = FrozenDictionary<string, FactionData>.Empty;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<NpcFactionMemberComponent, ComponentStartup>(OnFactionStartup);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnProtoReload);

        ResetAllFactions();
    }

    private void OnProtoReload(PrototypesReloadedEventArgs obj)
    {
        if (obj.WasModified<NpcFactionPrototype>())
            ResetAllFactions();
    }

    private void OnFactionStartup(Entity<NpcFactionMemberComponent> ent, ref ComponentStartup args)
    {
        RefreshEntityFactions(ent);
    }

    private void LoadFactionData()
    {
        _factions = ProtoMan.EnumeratePrototypes<NpcFactionPrototype>().ToFrozenDictionary(
            faction => faction.ID,
            faction => new FactionData
            {
                AllowSelfHate = faction.Relations.AllowSelfHate,
                BaseFactions = faction.Relations.BaseFactions.ToHashSet(),
                Friendly = faction.Relations.Friendly.ToHashSet(),
                Hostile = faction.Relations.Hostile.ToHashSet(),
            });
    }

    /// <summary>
    /// Major reset of factions, resetting the global and cached data back to what is written in yaml.
    /// Then refresh is called on all ents with NpcFactionMemberComponent.
    /// Doesn't reset an entity back to its original faction, need another comp for that.
    /// </summary>
    private void ResetAllFactions()
    {
        LoadFactionData();
        RefreshAllEntities();
    }

    private void RefreshAllEntities()
    {
        var query = AllEntityQuery<NpcFactionMemberComponent>();
        while (query.MoveNext(out var uid, out var comp))
            RefreshEntityFactions((uid, comp));
    }

    /// <summary>
    /// Refreshes the cached factions for this component.
    /// BaseFactions are not refreshed since they are meant to be a fallback
    /// if ent has no factions. Prevents ents being untargetable by NPCs.
    /// </summary>
    private void RefreshEntityFactions(Entity<NpcFactionMemberComponent> ent)
    {
        ent.Comp.FriendlyFactions.Clear();
        ent.Comp.HostileFactions.Clear();

        if (ent.Comp.Factions.Count == 0)
            ent.Comp.Factions.UnionWith(ent.Comp.BaseFactions);

        // get rid of baseFaction once any non-baseFaction is added
        if (!ent.Comp.Factions.IsSubsetOf(ent.Comp.BaseFactions))
            ent.Comp.Factions.ExceptWith(ent.Comp.BaseFactions);

        foreach (var faction in ent.Comp.Factions)
        {
            // YAML Linter already yells about this, don't need to log an error here
            if (!_factions.TryGetValue(faction, out var factionData))
                continue;

            ent.Comp.FriendlyFactions.UnionWith(factionData.Friendly);
            ent.Comp.HostileFactions.UnionWith(factionData.Hostile);

            // base faction an NPC starts with must stay around even between refreshes
            // also 0 when just init'd
            if (ent.Comp.BaseFactions.Count == 0)
                ent.Comp.BaseFactions.UnionWith(factionData.BaseFactions);
        }
        // this can happen on init when comp adds a base faction onto you
        if (!ent.Comp.Factions.IsSubsetOf(ent.Comp.BaseFactions))
            ent.Comp.Factions.ExceptWith(ent.Comp.BaseFactions);
        ResolveOverlaps(ent);
    }

    /// <summary>
    /// Factions that are both friendly and hostile
    /// </summary>
    private void ResolveOverlaps(Entity<NpcFactionMemberComponent> ent)
    {
        var intersect = new HashSet<ProtoId<NpcFactionPrototype>>(ent.Comp.FriendlyFactions);
        intersect.IntersectWith(ent.Comp.HostileFactions);
        ent.Comp.FriendlyFactions.ExceptWith(intersect);
        ent.Comp.HostileFactions.ExceptWith(intersect);

        if (!ent.Comp.AllowSelfHate)
            ent.Comp.HostileFactions.ExceptWith(ent.Comp.Factions);

    }

    /// <summary>
    /// Returns whether an entity is a member of a faction.
    /// </summary>
    public bool IsMember(Entity<NpcFactionMemberComponent?> ent, [ForbidLiteral] ProtoId<NpcFactionPrototype> faction)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return false;

        return ent.Comp.Factions.Contains(faction);
    }

    public bool IsMemberOfAny(Entity<NpcFactionMemberComponent?> ent, HashSet<ProtoId<NpcFactionPrototype>> factions)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return false;

        return ent.Comp.Factions.Overlaps(factions);
    }


    /// <summary>
    /// Adds this entity to the particular faction.
    /// </summary>
    public void AddFaction(Entity<NpcFactionMemberComponent?> ent, [ForbidLiteral] ProtoId<NpcFactionPrototype> faction, bool dirty = true)
    {
        if (faction == string.Empty)
            return;

        if (!ProtoMan.HasIndex<NpcFactionPrototype>(faction))
        {
            Log.Error($"Unable to find faction {faction}");
            return;
        }

        ent.Comp ??= EnsureComp<NpcFactionMemberComponent>(ent);
        // if (!ent.Comp.Factions.Add(faction))
        //     return;
        ent.Comp.Factions.Add(faction);
        if (dirty)
            RefreshEntityFactions((ent, ent.Comp));
    }

    /// <summary>
    /// Adds this entity to the particular factions.
    /// </summary>
    public void AddFactions(Entity<NpcFactionMemberComponent?> ent, HashSet<ProtoId<NpcFactionPrototype>> factions, bool dirty = true)
    {
        ent.Comp ??= EnsureComp<NpcFactionMemberComponent>(ent);

        foreach (var faction in factions)
        {
            if (!ProtoMan.HasIndex(faction))
            {
                Log.Error($"Unable to find faction {faction}");
                continue;
            }

            ent.Comp.Factions.Add(faction);
        }

        if (dirty)
            RefreshEntityFactions((ent, ent.Comp));
    }

    /// <summary>
    /// Removes this entity from the particular faction.
    /// </summary>
    public void RemoveFaction(Entity<NpcFactionMemberComponent?> ent, [ForbidLiteral] ProtoId<NpcFactionPrototype> faction, bool dirty = true)
    {
        if (faction == string.Empty)
            return;

        if (!ProtoMan.HasIndex<NpcFactionPrototype>(faction))
        {
            Log.Error($"Unable to find faction {faction}");
            return;
        }

        if (!Resolve(ent, ref ent.Comp, false))
            return;

        if (!ent.Comp.Factions.Remove(faction))
            return;

        if (dirty)
            RefreshEntityFactions((ent, ent.Comp));
    }

    /// <summary>
    /// Remove this entity from all factions.
    /// Entities with no factions are neutral to everyone, so most faction prototypes
    /// have a baseFaction to fall back to so hostile NPCs will still target them.
    /// </summary>
    public void ClearFactions(Entity<NpcFactionMemberComponent?> ent, bool dirty = true)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.Factions.Clear();

        if (dirty)
            RefreshEntityFactions((ent, ent.Comp));
    }

    // #Cythisiax Added - a piloted power armour frame counts as its pilot's side.
    /// <summary>
    /// Copies and replaces the factions of <paramref name="copy"/> with those of <paramref name="source"/>
    /// includes exceptions too
    /// </summary>
    public void CopyFactionsFull(EntityUid? source, EntityUid copy)
    {
        if (source is null || !TryComp<NpcFactionMemberComponent>(source, out var sourceComp))
            return;

        var compCopy = EnsureComp<NpcFactionMemberComponent>(copy);
        compCopy.Factions = sourceComp.Factions;

        compCopy.ExceptionalFriendlies.Clear();
        compCopy.ExceptionalFriendlies.UnionWith(sourceComp.ExceptionalFriendlies);

        compCopy.ExceptionalHostiles.Clear();
        compCopy.ExceptionalHostiles.UnionWith(sourceComp.ExceptionalHostiles);

        compCopy.ExceptionalIgnored.Clear();
        compCopy.ExceptionalIgnored.UnionWith(sourceComp.ExceptionalIgnored);

        compCopy.AllowSelfHate = sourceComp.AllowSelfHate;

        // refresh does the rest
        RefreshEntityFactions((copy, compCopy));
    }

    /// <summary>
    /// Whether the source sees the target as a friend, by faction or by exception. One-way.
    /// </summary>
    public bool IsEntityFriendly(Entity<NpcFactionMemberComponent?> source, Entity<NpcFactionMemberComponent?> target)
    {
        if (!Resolve(source, ref source.Comp, false) || !Resolve(target, ref target.Comp, false))
            return false;

        return IsEntityFriendly(source.Comp, (target.Owner, target.Comp));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsEntityFriendly(NpcFactionMemberComponent source, Entity<NpcFactionMemberComponent> target)
    {
        // var subject = _powerArmor.Occupant(target); // exceptions on a pilot cover their frame

        return (source.FriendlyFactions.Overlaps(target.Comp.Factions) ||
                source.ExceptionalFriendlies.Contains(target)) &&
            !source.ExceptionalIgnored.Contains(target);
    }

    /// <summary>
    /// Whether the source sees the target as hostile, by faction or by exception. One-way.
    /// </summary>
    public bool IsEntityHostile(Entity<NpcFactionMemberComponent?> source, Entity<NpcFactionMemberComponent?> target)
    {
        if (!Resolve(source, ref source.Comp, false) || !Resolve(target, ref target.Comp, false))
            return false;

        return IsEntityHostile(source.Comp, (target.Owner, target.Comp));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsEntityHostile(NpcFactionMemberComponent source, Entity<NpcFactionMemberComponent> target)
    {
        // var subject = _powerArmor.Occupant(target); // a grudge against a pilot is taken out on the frame

        return (source.HostileFactions.Overlaps(target.Comp.Factions) ||
                source.ExceptionalHostiles.Contains(target)) &&
            !source.ExceptionalIgnored.Contains(target);
    }

    /// <summary>
    /// For testing. Very explicit full reset that removes even baseFactions and exceptions.
    /// Uses whatever factions the comp has at the time, so it won't reset an entity to its original faction.
    /// </summary>
    public void FullFactionReset()
    {
        LoadFactionData();

        var query = AllEntityQuery<NpcFactionMemberComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            comp.BaseFactions.Clear();
            comp.ExceptionalFriendlies.Clear();
            comp.ExceptionalHostiles.Clear();
            comp.ExceptionalIgnored.Clear();
            RefreshEntityFactions((uid, comp));
        }
    }
}
