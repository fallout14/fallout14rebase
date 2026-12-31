using System.Linq;
using System.Runtime.CompilerServices;
using Content.Shared.NPC.Components;

namespace Content.Shared.NPC.Systems;

/// <summary>
/// check the chached faction relations in _factions
/// check for general or "global" faction stuff and not entity by entity comparisions
/// Still is mutable. Could be good for events if there are admin commands linked up for this
/// </summary>
public sealed partial class NpcFactionSystem
{

    #region Friendly Global
    /// <summary>
    /// Makes the source faction friendly to the target faction, 1-way.
    /// </summary>
    public void MakeFriendlyGlobal(string source, string target)
    {
        if (!_factions.TryGetValue(source, out var sourceFaction))
        {
            Log.Error($"Unable to find faction {source}");
            return;
        }

        if (!_factions.ContainsKey(target))
        {
            Log.Error($"Unable to find faction {target}");
            return;
        }

        sourceFaction.Friendly.Add(target);
        sourceFaction.Hostile.Remove(target);
        RefreshAllEntities(); // keep the change, don't reload from prototypes
    }
    /// <summary>
    /// Makes the source faction friendly to the target faction, 2-way.
    /// </summary>
    public void MakeFriendlyGlobalTwoWay(string fact1, string fact2)
    {
        if (!_factions.TryGetValue(fact1, out var f1))
        {
            Log.Error($"Unable to find faction {fact1}");
            return;
        }

        if (!_factions.TryGetValue(fact2, out var f2))
        {
            Log.Error($"Unable to find faction {fact2}");
            return;
        }

        f1.Friendly.Add(fact2);
        f1.Hostile.Remove(fact2);

        f2.Friendly.Add(fact1);
        f2.Hostile.Remove(fact1);
        RefreshAllEntities(); // keep the change, don't reload from prototypes
    }

    public bool IsFactionFriendlyGlobal(string target, Entity<NpcFactionMemberComponent?> with)
    {
        if (!Resolve(with, ref with.Comp, false))
            return false;

        return with.Comp.Factions.All(x => IsFactionFriendlyGlobal(target, x));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsFactionFriendlyGlobal(string target, string with)
    {
        return _factions[with].Friendly.Contains(target);
    }
    #endregion

    #region Hostile Global
    /// <summary>
    /// Makes the source faction hostile to the target faction, 1-way.
    /// </summary>
    public void MakeHostileGlobal(string source, string target)
    {
        if (!_factions.TryGetValue(source, out var sourceFaction))
        {
            Log.Error($"Unable to find faction {source}");
            return;
        }

        if (!_factions.ContainsKey(target))
        {
            Log.Error($"Unable to find faction {target}");
            return;
        }

        sourceFaction.Friendly.Remove(target);
        sourceFaction.Hostile.Add(target);
        RefreshAllEntities(); // keep the change, don't reload from prototypes
    }
    /// <summary>
    /// Makes the source faction hostile to the target faction, 2-way.
    /// </summary>
    public void MakeHostileGlobalTwoWay(string fact1, string fact2)
    {
        if (!_factions.TryGetValue(fact1, out var f1))
        {
            Log.Error($"Unable to find faction {fact1}");
            return;
        }

        if (!_factions.TryGetValue(fact2, out var f2))
        {
            Log.Error($"Unable to find faction {fact2}");
            return;
        }

        f1.Friendly.Remove(fact2);
        f1.Hostile.Add(fact2);

        f2.Friendly.Remove(fact1);
        f2.Hostile.Add(fact1);

        RefreshAllEntities(); // keep the change, don't reload from prototypes
    }
    public bool IsFactionHostileGlobal(string target, Entity<NpcFactionMemberComponent?> with)
    {
        if (!Resolve(with, ref with.Comp, false))
            return false;

        return with.Comp.Factions.All(x => IsFactionHostileGlobal(target, x));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsFactionHostileGlobal(string target, string with)
    {
        return _factions[with].Hostile.Contains(target);
    }

    #endregion

    #region Neutral Global
    public bool IsFactionNeutralGlobal(string target, Entity<NpcFactionMemberComponent?> with)
    {
        if (!Resolve(with, ref with.Comp, false))
            return false;

        return with.Comp.Factions.All(x => IsFactionNeutralGlobal(target, x));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsFactionNeutralGlobal(string target, string with)
    {
        return !IsFactionFriendlyGlobal(target, with) && !IsFactionHostileGlobal(target, with);
    }

    #endregion
}
