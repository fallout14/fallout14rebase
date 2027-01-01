// #Misfits Change - Ported from Delta-V addiction system
// #Cythisiax Edited - runs on the StatusEffectAddicted status effect entity (Wizden StatusEffectNew): the addict is
// StatusEffectComponent.AppliedTo, the movement penalty arrives as a relayed event, and the addiction ending is the
// status effect's removal. The fork's withdrawal moods are gone: Wizden has no mood system.
using Content.Server.Chat.Managers;
using Content.Shared._ft14.Addictions;
using Content.Shared.Chat;
using Content.Shared.Damage.Systems;
using Content.Shared.Dataset;
using Content.Shared.Movement.Systems;
using Content.Shared.StatusEffectNew;
using Content.Shared.StatusEffectNew.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._ft14.Addictions;

public sealed partial class AddictionSystem : SharedAddictionSystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private DamageableSystem _damageable = default!;

    private static readonly ProtoId<LocalizedDatasetPrototype> AddictionEffects = "AddictionEffects";

    private const float MinEffectInterval = 120f;
    private const float MaxEffectInterval = 300f;

    // Remaining-time thresholds (seconds) for fading tier detection.
    private const double TierSevereThreshold   = 120.0;
    private const double TierModerateThreshold =  60.0;
    private const double TierMildThreshold     =  15.0;

    // #Misfits Change /Add:/ Interval between periodic withdrawal damage/stamina ticks.
    private const float WithdrawalTickInterval = 15.0f;

    // Fading messages are cosmetic: check them every 5 s, not every tick.
    private float _fadeCheckAccum;
    private const float FadeCheckInterval = 5f;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AddictedComponent, StatusEffectAppliedEvent>(OnApplied);
        SubscribeLocalEvent<AddictedComponent, StatusEffectRemovedEvent>(OnRemoved);
    }

    private void OnApplied(Entity<AddictedComponent> ent, ref StatusEffectAppliedEvent args)
    {
        var curTime = _timing.CurTime;
        ent.Comp.NextEffectTime = curTime + TimeSpan.FromSeconds(_random.NextFloat(MinEffectInterval, MaxEffectInterval));
        // #Misfits Change /Add:/ Stagger the first withdrawal tick so it doesn't fire right away
        ent.Comp.WithdrawalNextTick = curTime + TimeSpan.FromSeconds(WithdrawalTickInterval);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var curTime = _timing.CurTime;

        _fadeCheckAccum += frameTime;
        var doFadeCheck = _fadeCheckAccum >= FadeCheckInterval;
        if (doFadeCheck)
            _fadeCheckAccum -= FadeCheckInterval;

        var query = EntityQueryEnumerator<AddictedComponent, StatusEffectComponent>();
        while (query.MoveNext(out var uid, out var addicted, out var effect))
        {
            if (effect.AppliedTo is not { } addict)
                continue;

            UpdateSuppressed(addict, (uid, addicted), curTime);

            if (doFadeCheck)
                CheckAddictionFading(addict, addicted, effect, curTime);

            if (addicted.Suppressed)
                continue;

            // Random withdrawal flavour text
            if (addicted.NextEffectTime != null && curTime >= addicted.NextEffectTime)
            {
                DoAddictionEffect(addict);
                addicted.NextEffectTime = curTime + TimeSpan.FromSeconds(_random.NextFloat(MinEffectInterval, MaxEffectInterval));
            }

            // #Misfits Change /Add:/ Periodic withdrawal damage + stamina drain
            if (curTime >= addicted.WithdrawalNextTick)
            {
                DoWithdrawalTick(addict, addicted);
                addicted.WithdrawalNextTick = curTime + TimeSpan.FromSeconds(WithdrawalTickInterval);
            }
        }
    }

    /// <summary>Detects suppression transitions and refreshes the withdrawal speed penalty.</summary>
    private void UpdateSuppressed(EntityUid addict, Entity<AddictedComponent> addiction, TimeSpan curTime)
    {
        var component = addiction.Comp;
        var nowSuppressed = component.SuppressionEndTime != null && curTime < component.SuppressionEndTime;
        component.Suppressed = nowSuppressed;

        if (nowSuppressed == component.PreviousSuppressed)
            return;

        component.PreviousSuppressed = nowSuppressed;
        Dirty(addiction);

        if (component.WithdrawalSpeedPenalty < 1.0f)
            _movement.RefreshMovementSpeedModifiers(addict);
    }

    // #Misfits Change /Add:/ Applies a single periodic tick of withdrawal damage + stamina drain.
    private void DoWithdrawalTick(EntityUid addict, AddictedComponent component)
    {
        if (component.WithdrawalDamage != null)
            _damageable.TryChangeDamage(addict, component.WithdrawalDamage, interruptsDoAfters: false);

        if (component.WithdrawalStaminaDrain > 0.0f)
            _stamina.TakeStaminaDamage(addict, component.WithdrawalStaminaDrain, visual: false);
    }

    // #Misfits Change /Add:/ Drug-specific chat message when an addiction first takes hold.
    // Growing/deepening messages are left out: they would fire on every metabolism tick.
    protected override void OnAddictionApplied(Entity<AddictedComponent> addiction, EntityUid addict, bool isNew)
    {
        var addicted = addiction.Comp;
        if (string.IsNullOrEmpty(addicted.DrugName))
            return;

        if (isNew)
            SendAddictionChat(addict, "addiction-drug-first", addicted.DrugName);

        // Keep LastReportedTier current so fading messages fire correctly
        if (TryComp<StatusEffectComponent>(addiction, out var effect) && effect.EndEffectTime is { } end)
        {
            var tier = GetAddictionTier((end - _timing.CurTime).TotalSeconds);
            if (tier > addicted.LastReportedTier)
                addicted.LastReportedTier = tier;
        }
    }

    // #Misfits Change /Add:/ Checks for downward tier transitions and sends fading messages.
    private void CheckAddictionFading(EntityUid addict, AddictedComponent addicted, StatusEffectComponent effect, TimeSpan curTime)
    {
        if (string.IsNullOrEmpty(addicted.DrugName) || effect.EndEffectTime is not { } end)
            return;

        var remaining = end - curTime;
        if (remaining <= TimeSpan.Zero)
            return;

        var tier = GetAddictionTier(remaining.TotalSeconds);

        // First check, or a new dose raised the tier: adjust silently
        if (addicted.LastReportedTier == -1 || tier >= addicted.LastReportedTier)
        {
            addicted.LastReportedTier = tier;
            return;
        }

        SendAddictionChat(addict, GetFadingMessageKey(tier), addicted.DrugName);
        addicted.LastReportedTier = tier;
    }

    // #Misfits Change /Add:/ Fires when the addiction expires or is cured.
    private void OnRemoved(Entity<AddictedComponent> ent, ref StatusEffectRemovedEvent args)
    {
        // restore movement speed: the relay no longer reaches this effect
        if (ent.Comp.WithdrawalSpeedPenalty < 1.0f)
            _movement.RefreshMovementSpeedModifiers(args.Target);

        if (string.IsNullOrEmpty(ent.Comp.DrugName) || ent.Comp.LastReportedTier == -1)
            return;

        SendAddictionChat(args.Target, "addiction-drug-clean", ent.Comp.DrugName);
    }

    private static int GetAddictionTier(double remainingSeconds)
    {
        if (remainingSeconds >= TierSevereThreshold)   return 3;
        if (remainingSeconds >= TierModerateThreshold) return 2;
        if (remainingSeconds >= TierMildThreshold)     return 1;
        return 0;
    }

    private static string GetFadingMessageKey(int tier)
    {
        return tier switch
        {
            2 => "addiction-drug-fading-moderate",
            1 => "addiction-drug-fading-mild",
            _ => "addiction-drug-fading-nearly",
        };
    }

    /// <summary>Private chat line only the addict sees.</summary>
    private void SendPrivate(EntityUid addict, string text)
    {
        if (!_player.TryGetSessionByEntity(addict, out var session))
            return;

        _chat.ChatMessageToOne(ChatChannel.Local, text, text, EntityUid.Invalid, false, session.Channel);
    }

    private void SendAddictionChat(EntityUid addict, string locKey, string drugName)
    {
        SendPrivate(addict, Loc.GetString(locKey, ("drug", drugName)));
    }

    private void DoAddictionEffect(EntityUid addict)
    {
        if (!_proto.Resolve(AddictionEffects, out var dataset) || dataset.Values.Count == 0)
            return;

        // #Misfits Fix - Localize the picked key; Pick() returns a raw LocId, not the translated string
        SendPrivate(addict, Loc.GetString(_random.Pick(dataset.Values)));
    }
}
