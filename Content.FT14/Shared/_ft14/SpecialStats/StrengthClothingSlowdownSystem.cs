// #OperatorExi Added - reader for StrengthIgnoreClothingSlowdownComponent; before the rebase this lived inside ClothingSpeedModifierSystem.
using Content.Shared._ft14.Special;
using Content.Shared._ft14.Special.Components;
using Content.Shared._ft14.SpecialStats.Components;
using Content.Shared.Clothing;
using Content.Shared.Hands;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;

namespace Content.Shared._ft14.SpecialStats;

/// <summary>
/// Lets sufficiently strong wearers ignore (or reduce) the slowdown of clothing that carries
/// <see cref="StrengthIgnoreClothingSlowdownComponent"/>.
/// </summary>
/// <remarks>
/// <see cref="ClothingSpeedModifierSystem"/> applies the raw clothing modifier in the same relayed event. Speed
/// modifiers multiply, so this system multiplies in (relieved modifier / raw modifier) and the order of the two
/// handlers does not matter.
/// </remarks>
public sealed partial class StrengthClothingSlowdownSystem : EntitySystem
{
    [Dependency] private HeldSpeedModifierSystem _held = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedSpecialSystem _special = default!;
    [Dependency] private StandingStateSystem _standing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<StrengthIgnoreClothingSlowdownComponent, InventoryRelayedEvent<RefreshMovementSpeedModifiersEvent>>(OnRefreshMoveSpeed);
        SubscribeLocalEvent<StrengthIgnoreClothingSlowdownComponent, HeldRelayedEvent<RefreshMovementSpeedModifiersEvent>>(OnHeldRefreshMoveSpeed);
    }

    private void OnRefreshMoveSpeed(EntityUid uid, StrengthIgnoreClothingSlowdownComponent component, InventoryRelayedEvent<RefreshMovementSpeedModifiersEvent> args)
    {
        if (!TryComp<ClothingSpeedModifierComponent>(uid, out var clothing))
            return;

        // Same gates as ClothingSpeedModifierSystem: if it did not apply the slowdown there is nothing to relieve.
        if (clothing.RequireActivated && !_toggle.IsActivated(uid))
            return;

        if (clothing.Standing != null && !_standing.IsMatchingState(args.Owner, clothing.Standing.Value))
            return;

        if (!IsStrongEnough(args.Owner, component))
            return;

        args.Args.ModifySpeed(
            GetCompensation(component, clothing.WalkModifier, sprint: false),
            GetCompensation(component, clothing.SprintModifier, sprint: true));
    }

    /// <summary>
    /// The same relief for a bag carried in a hand, where <see cref="HeldSpeedModifierSystem"/> applies the slowdown.
    /// </summary>
    private void OnHeldRefreshMoveSpeed(EntityUid uid, StrengthIgnoreClothingSlowdownComponent component, HeldRelayedEvent<RefreshMovementSpeedModifiersEvent> args)
    {
        if (!TryComp<HeldSpeedModifierComponent>(uid, out var held))
            return;

        // The relayed event does not name the holder; a held item is parented to whoever holds it.
        if (!IsStrongEnough(Transform(uid).ParentUid, component))
            return;

        var (walk, sprint) = _held.GetHeldMovementSpeedModifiers(uid, held);
        args.Args.ModifySpeed(
            GetCompensation(component, walk, sprint: false),
            GetCompensation(component, sprint, sprint: true));
    }

    private bool IsStrongEnough(EntityUid user, StrengthIgnoreClothingSlowdownComponent component)
    {
        return TryComp<SpecialComponent>(user, out var special)
               && _special.GetEffective(user, SpecialStat.Strength, special) >= component.MinimumStrength;
    }

    private static float GetCompensation(StrengthIgnoreClothingSlowdownComponent component, float modifier, bool sprint)
    {
        // A zero (or negative) modifier cannot be undone by multiplying.
        if (modifier <= 0f)
            return 1f;

        return component.ApplyStrengthModifier(modifier, sprint) / modifier;
    }
}
