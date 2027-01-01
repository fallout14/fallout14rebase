// #Misfits Change - Ported from Delta-V addiction system
// #Cythisiax Edited - addiction is a Wizden entity status effect (StatusEffectAddicted, Content.Shared.StatusEffectNew)
// instead of an EE StatusEffects key. AddictedComponent sits on the status effect entity; the addict is its
// StatusEffectComponent.AppliedTo. Exposure counting stays on the addict (AddictionExposureComponent).
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Movement.Systems;
using Content.Shared.StatusEffectNew;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Shared._ft14.Addictions;

/// <summary>
///     Shared addiction system. Applies, extends and suppresses addictions through Wizden's status effects.
///     The server system runs withdrawal.
/// </summary>
public abstract partial class SharedAddictionSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] protected StatusEffectsSystem StatusEffects = default!;

    private static readonly TimeSpan ExposureGap = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     While an addictive drug metabolizes, withdrawal stays suppressed this long after each dose tick.
    /// </summary>
    private static readonly TimeSpan MetabolismSuppression = TimeSpan.FromSeconds(10);

    /// <summary>Status effect entity carrying <see cref="AddictedComponent"/>.</summary>
    public static readonly EntProtoId StatusEffectAddicted = "StatusEffectAddicted";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AddictedComponent, StatusEffectRelayedEvent<RefreshMovementSpeedModifiersEvent>>(OnRefreshMoveSpeed);
    }

    private void OnRefreshMoveSpeed(Entity<AddictedComponent> ent, ref StatusEffectRelayedEvent<RefreshMovementSpeedModifiersEvent> args)
    {
        if (!ent.Comp.Suppressed && ent.Comp.WithdrawalSpeedPenalty < 1.0f)
            args.Args.ModifySpeed(ent.Comp.WithdrawalSpeedPenalty, ent.Comp.WithdrawalSpeedPenalty);
    }

    /// <summary>
    ///     Attempts to apply an addiction to the entity.
    ///     If the entity already has the effect, extends its duration.
    ///     If the entity is not yet addicted, repeated exposures to the specific reagent are tracked
    ///     until the configured threshold is reached.
    /// </summary>
    /// <param name="drugId">Prototype ID of the addictive reagent. Null falls back to immediate addiction.</param>
    /// <param name="drugName">Localized name of the drug (e.g. "hydra"). Empty skips chat messages.</param>
    /// <param name="addictionThreshold">Number of exposures required before addiction starts.</param>
    /// <returns>
    ///     The addiction status effect if the entity is addicted after this call; null if the exposure was only
    ///     recorded toward the threshold or the effect could not be applied.
    /// </returns>
    public Entity<AddictedComponent>? TryApplyAddiction(
        EntityUid uid,
        float addictionTime,
        ProtoId<ReagentPrototype>? drugId = null,
        string drugName = "",
        int addictionThreshold = 2,
        FixedPoint2? currentQuantity = null)
    {
        var isNew = !StatusEffects.TryGetStatusEffect(uid, StatusEffectAddicted, out _);

        if (isNew && !CountExposure(uid, drugId, addictionThreshold, currentQuantity))
            return null;

        if (!StatusEffects.TryAddStatusEffectDuration(uid, StatusEffectAddicted, out var effect, TimeSpan.FromSeconds(addictionTime))
            || !TryComp<AddictedComponent>(effect, out var addicted))
            return null;

        var ent = new Entity<AddictedComponent>(effect.Value, addicted);

        // the drug is in the system right now: no withdrawal until it is gone
        ExtendSuppression(ent, MetabolismSuppression);

        if (!string.IsNullOrEmpty(drugName))
            addicted.DrugName = drugName;
        addicted.DoseCount++;

        OnAddictionApplied(ent, uid, isNew);
        return ent;
    }

    /// <summary>Counts one exposure; true once the threshold is reached.</summary>
    private bool CountExposure(EntityUid uid, ProtoId<ReagentPrototype>? drugId, int addictionThreshold, FixedPoint2? currentQuantity)
    {
        var threshold = Math.Max(1, addictionThreshold);
        if (threshold <= 1 || drugId == null)
            return true;

        var exposure = EnsureComp<AddictionExposureComponent>(uid);
        var reagentId = drugId.Value;
        var now = _timing.CurTime;
        var isNewExposure = true;

        if (exposure.LastSeenTimes.TryGetValue(reagentId, out var lastSeen))
            isNewExposure = now - lastSeen > ExposureGap;

        if (!isNewExposure
            && currentQuantity != null
            && exposure.LastSeenQuantities.TryGetValue(reagentId, out var lastQuantity)
            && currentQuantity.Value > lastQuantity)
        {
            isNewExposure = true;
        }

        exposure.LastSeenTimes[reagentId] = now;

        if (currentQuantity != null)
            exposure.LastSeenQuantities[reagentId] = currentQuantity.Value;

        exposure.ExposureCounts.TryGetValue(reagentId, out var count);

        if (isNewExposure)
            count++;

        if (count < threshold)
        {
            exposure.ExposureCounts[reagentId] = count;
            return false;
        }

        exposure.ExposureCounts.Remove(reagentId);
        exposure.LastSeenTimes.Remove(reagentId);
        exposure.LastSeenQuantities.Remove(reagentId);
        return true;
    }

    // #Misfits Change /Add:/ Store per-drug withdrawal effect parameters on the component.
    /// <summary>
    ///     Stores withdrawal gameplay effect parameters on the addiction.
    ///     Only updates a field if the new value represents a stronger effect than what is already set,
    ///     preventing a milder drug from overriding a harsher one's withdrawal on a multi-drug user.
    /// </summary>
    public void SetWithdrawalEffects(
        Entity<AddictedComponent> addiction,
        DamageSpecifier? damage = null,
        float speedPenalty = 1.0f,
        float staminaDrain = 0.0f)
    {
        var addicted = addiction.Comp;

        if (damage != null)
            addicted.WithdrawalDamage = damage;

        // Take the lowest (most punishing) speed penalty
        if (speedPenalty < addicted.WithdrawalSpeedPenalty)
        {
            addicted.WithdrawalSpeedPenalty = speedPenalty;
            Dirty(addiction);
        }

        // Take the highest stamina drain
        if (staminaDrain > addicted.WithdrawalStaminaDrain)
            addicted.WithdrawalStaminaDrain = staminaDrain;
    }

    /// <summary>
    ///     Suppresses active withdrawal for a duration.
    /// </summary>
    public void TrySuppressAddiction(EntityUid uid, float duration)
    {
        if (!StatusEffects.TryGetStatusEffect(uid, StatusEffectAddicted, out var effect)
            || !TryComp<AddictedComponent>(effect, out var addicted))
            return;

        // #Cythisiax Fixed - the fork only set Suppressed, which the server overwrote on its next tick, so
        // SuppressAddiction did nothing; it now pushes the suppression end time out.
        ExtendSuppression(new Entity<AddictedComponent>(effect.Value, addicted), TimeSpan.FromSeconds(duration));
    }

    private void ExtendSuppression(Entity<AddictedComponent> addiction, TimeSpan duration)
    {
        var now = _timing.CurTime;
        addiction.Comp.LastMetabolismTime = now;

        var end = now + duration;
        if (addiction.Comp.SuppressionEndTime is { } current && current >= end)
            return;

        addiction.Comp.SuppressionEndTime = end;
        Dirty(addiction);
    }

    /// <summary>
    ///     Called after addiction is applied or extended.
    ///     Server override uses this to send drug-specific chat messages.
    /// </summary>
    protected virtual void OnAddictionApplied(Entity<AddictedComponent> addiction, EntityUid addict, bool isNew) { }
}
