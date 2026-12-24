// #Cythisiax Edited - ported from fork Content.Server/_Misfits/EntityEffects/Effects/TemperatureScaledHealthChange.cs onto Wizden's
// EntityEffectBase. The data class lives in Shared so the client can load the reagent prototypes; the system is on the server
// (Content.Server._ft14.EntityEffects.Effects.TemperatureScaledHealthChangeEntityEffectSystem).

using Content.Shared.Damage;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;

namespace Content.Shared._ft14.EntityEffects.Effects;

/// <summary>
/// Damage change that heals when the target is cold inside a cryo pod and harms when it is warm.
/// </summary>
public sealed partial class TemperatureScaledHealthChange : EntityEffectBase<TemperatureScaledHealthChange>
{
    [DataField(required: true)]
    public DamageSpecifier Damage = default!;

    [DataField]
    public bool IgnoreResistances = true;

    /// <summary>Temp (K) at or above which the effect is fully inverted into harm.</summary>
    [DataField]
    public float WarmPoint = 310f;

    /// <summary>Temp (K) at or below which the effect is fully healing.</summary>
    [DataField]
    public float ColdPoint = 250f;

    /// <summary>Magnitude of the multiplier at both extremes - full heal at ColdPoint, full harm at WarmPoint.</summary>
    [DataField]
    public float MaxMultiplier = 3f;

    [DataField]
    public float OutsidePodFraction = 0.01f;

    // The fork hid this effect from the guidebook, keep that.
    public override string? EntityEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys) => null;
}
