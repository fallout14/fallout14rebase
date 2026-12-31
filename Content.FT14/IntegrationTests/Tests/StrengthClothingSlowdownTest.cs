// #OperatorExi Added - regression coverage: enough Strength relieves the slowdown of StrengthIgnoreClothingSlowdown clothing.
#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Shared._ft14.Special;
using Content.Shared._ft14.Special.Components;
using Content.Shared._ft14.SpecialStats.Components;
using Content.Shared.Clothing;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class StrengthClothingSlowdownTest : GameTest
{
    private const float Tolerance = 0.001f;

    [SidedDependency(Side.Server)] private SharedHandsSystem _hands = default!;
    [SidedDependency(Side.Server)] private InventorySystem _inventory = default!;
    [SidedDependency(Side.Server)] private MovementSpeedModifierSystem _movement = default!;
    [SidedDependency(Side.Server)] private SharedSpecialSystem _special = default!;

    [Test]
    public async Task StrongWearerIgnoresDuffelSlowdown()
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var human = SSpawnAtPosition("MobHuman", TestMap!.GridCoords);
            var duffel = SSpawnAtPosition("ClothingBackpackDuffel", TestMap!.GridCoords);

            var relief = SComp<StrengthIgnoreClothingSlowdownComponent>(duffel);
            var clothing = SComp<ClothingSpeedModifierComponent>(duffel);
            var special = SEntMan.EnsureComponent<SpecialComponent>(human);
            var move = SComp<MovementSpeedModifierComponent>(human);

            // The test needs a real sprint penalty and a floor that actually relieves it.
            Assert.That(clothing.SprintModifier, Is.LessThan(1f));
            Assert.That(relief.StrengthSprintModifier, Is.GreaterThan(clothing.SprintModifier));

            // Below the threshold: the duffel slows the wearer down.
            Assert.That(_special.TrySetBase(human, SpecialStat.Strength, relief.MinimumStrength - 1, special), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            var unencumbered = move.SprintSpeedModifier;

            Assert.That(_inventory.TryEquip(human, duffel, "back", silent: true, force: true), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            Assert.That(move.SprintSpeedModifier,
                Is.EqualTo(unencumbered * clothing.SprintModifier).Within(Tolerance),
                "A wearer below the Strength threshold must keep the duffel slowdown.");

            // At the threshold: the slowdown is relieved up to the configured floor.
            Assert.That(_special.TrySetBase(human, SpecialStat.Strength, relief.MinimumStrength, special), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            Assert.That(move.SprintSpeedModifier,
                Is.EqualTo(unencumbered * relief.StrengthSprintModifier).Within(Tolerance),
                "A wearer at the Strength threshold must have the duffel slowdown relieved.");

            // Dropping back below the threshold restores the penalty.
            Assert.That(_special.TrySetBase(human, SpecialStat.Strength, relief.MinimumStrength - 1, special), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            Assert.That(move.SprintSpeedModifier,
                Is.EqualTo(unencumbered * clothing.SprintModifier).Within(Tolerance));
        });
    }

    [Test]
    public async Task StrongHolderIgnoresHeldDuffelSlowdown()
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var human = SSpawnAtPosition("MobHuman", TestMap!.GridCoords);
            var duffel = SSpawnAtPosition("ClothingBackpackDuffel", TestMap!.GridCoords);

            var relief = SComp<StrengthIgnoreClothingSlowdownComponent>(duffel);
            var clothing = SComp<ClothingSpeedModifierComponent>(duffel);
            var special = SEntMan.EnsureComponent<SpecialComponent>(human);
            var move = SComp<MovementSpeedModifierComponent>(human);

            Assert.That(_special.TrySetBase(human, SpecialStat.Strength, relief.MinimumStrength - 1, special), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            var unencumbered = move.SprintSpeedModifier;

            Assert.That(_hands.TryPickupAnyHand(human, duffel, checkActionBlocker: false), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            Assert.That(move.SprintSpeedModifier,
                Is.EqualTo(unencumbered * clothing.SprintModifier).Within(Tolerance),
                "A holder below the Strength threshold must keep the held duffel slowdown.");

            Assert.That(_special.TrySetBase(human, SpecialStat.Strength, relief.MinimumStrength, special), Is.True);
            _movement.RefreshMovementSpeedModifiers(human);
            Assert.That(move.SprintSpeedModifier,
                Is.EqualTo(unencumbered * relief.StrengthSprintModifier).Within(Tolerance),
                "A holder at the Strength threshold must have the held duffel slowdown relieved.");
        });
    }
}
