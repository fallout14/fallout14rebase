// #Cythisiax Added - the fork's trait economy on Wizden traits. Wizden only caps points per category; the fork had
// one perk budget for all non-pet traits, a perk count limit, and a separate pet pool with size caps.
// Trait `cost` keeps the fork's EE `points` sign: negative spends points, positive (a drawback) gives them.
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Traits;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Shared._ft14.Traits;

[CVarDefs]
public sealed class TraitBudgetCVars : CVars
{
    /// <summary>How many non-pet traits a character can have at most.</summary>
    public static readonly CVarDef<int> TraitsMax =
        CVarDef.Create("game.traits_max", 18, CVar.REPLICATED);

    /// <summary>Perk points a character starts with.</summary>
    public static readonly CVarDef<int> TraitsDefaultPoints =
        CVarDef.Create("game.traits_default_points", 10, CVar.REPLICATED);

    /// <summary>Pet points a character starts with, separate from perk points.</summary>
    public static readonly CVarDef<int> PetsDefaultPoints =
        CVarDef.Create("game.pets_default_points", 10, CVar.REPLICATED);

    public static readonly CVarDef<int> PetsMaxSmall =
        CVarDef.Create("game.pets_max_small", 3, CVar.REPLICATED);

    public static readonly CVarDef<int> PetsMaxMedium =
        CVarDef.Create("game.pets_max_medium", 2, CVar.REPLICATED);

    public static readonly CVarDef<int> PetsMaxLarge =
        CVarDef.Create("game.pets_max_large", 1, CVar.REPLICATED);

    public static readonly CVarDef<int> PetsMaxTotal =
        CVarDef.Create("game.pets_max_total", 3, CVar.REPLICATED);
}

public static class TraitBudget
{
    public const string PetsSmall = "PetsSmall";
    public const string PetsMedium = "PetsMedium";
    public const string PetsLarge = "PetsLarge";

    public static bool IsPet(TraitPrototype trait)
    {
        return trait.Category is { } cat && (cat == PetsSmall || cat == PetsMedium || cat == PetsLarge);
    }

    /// <summary>Points left in the perk and pet pools for this selection (negative = over budget).</summary>
    public static (int PerkPoints, int PetPoints) PointsLeft(IEnumerable<TraitPrototype> traits, IConfigurationManager cfg)
    {
        var perk = cfg.GetCVar(TraitBudgetCVars.TraitsDefaultPoints);
        var pet = cfg.GetCVar(TraitBudgetCVars.PetsDefaultPoints);
        foreach (var trait in traits)
        {
            if (IsPet(trait))
                pet += trait.Cost;
            else
                perk += trait.Cost;
        }

        return (perk, pet);
    }

    public static bool IsValid(IReadOnlyCollection<TraitPrototype> traits, IConfigurationManager cfg)
    {
        var (perk, pet) = PointsLeft(traits, cfg);
        if (perk < 0 || pet < 0)
            return false;

        var pets = traits.Where(IsPet).ToList();
        if (traits.Count - pets.Count > cfg.GetCVar(TraitBudgetCVars.TraitsMax))
            return false;

        return pets.Count <= cfg.GetCVar(TraitBudgetCVars.PetsMaxTotal)
               && pets.Count(t => t.Category == PetsSmall) <= cfg.GetCVar(TraitBudgetCVars.PetsMaxSmall)
               && pets.Count(t => t.Category == PetsMedium) <= cfg.GetCVar(TraitBudgetCVars.PetsMaxMedium)
               && pets.Count(t => t.Category == PetsLarge) <= cfg.GetCVar(TraitBudgetCVars.PetsMaxLarge);
    }

    /// <summary>
    /// Keeps the traits that fit the budget, in order. Drawbacks are taken first so the points they give count
    /// before the perks that spend them.
    /// </summary>
    public static List<ProtoId<TraitPrototype>> Fit(IEnumerable<ProtoId<TraitPrototype>> traits, IPrototypeManager protos, IConfigurationManager cfg)
    {
        var kept = new List<TraitPrototype>();
        foreach (var trait in traits.Select(protos.Index).OrderByDescending(t => t.Cost))
        {
            kept.Add(trait);
            if (!IsValid(kept, cfg))
                kept.RemoveAt(kept.Count - 1);
        }

        return kept.Select(t => new ProtoId<TraitPrototype>(t.ID)).ToList();
    }
}
