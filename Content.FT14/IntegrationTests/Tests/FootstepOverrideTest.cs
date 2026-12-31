// Regression coverage for the fork footstep rules: armor in the outer-clothing slot sets the footstep sound,
// and a barefoot species with NoShoesSilentFootsteps makes none.
#nullable enable
using System.Reflection;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.Audio;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class FootstepOverrideTest : GameTest
{
    [SidedDependency(Side.Server)] private InventorySystem _inventory = default!;
    [SidedDependency(Side.Server)] private SharedMoverController _mover = default!;

    [Test]
    public async Task OuterClothingArmorSetsFootstepSound()
    {
        await Server.WaitAssertion(() =>
        {
            var human = SSpawn("MobHuman");
            var armor = SSpawn("ClothingC27ArmorHeavyGeneric");
            var expected = SEntMan.GetComponent<FootstepModifierComponent>(armor).FootstepSoundCollection;

            Assert.That(expected, Is.Not.Null, "The armor prototype no longer carries a footstep sound.");
            Assert.That(_mover.TryGetF14FootstepSound(human, out _), Is.False,
                "A human with no armor and no silent-footsteps trait must fall through to the normal lookup.");

            Assert.That(_inventory.TryEquip(human, armor, "outerClothing", silent: true, force: true), Is.True);

            Assert.That(_mover.TryGetF14FootstepSound(human, out var sound), Is.True);
            Assert.That(sound, Is.SameAs(expected));
        });
    }

    [Test]
    public async Task BarefootSilentSpeciesMakesNoFootstepSound()
    {
        await Server.WaitAssertion(() =>
        {
            var nightkin = SSpawn("N14MobNightkinPlayer");

            Assert.That(_inventory.TryGetSlotEntity(nightkin, "shoes", out _), Is.False,
                "The nightkin is expected to spawn without shoes.");
            Assert.That(_mover.TryGetF14FootstepSound(nightkin, out var sound), Is.True);
            Assert.That(sound, Is.Null);
        });
    }

    /// <summary>
    /// Goes through the inherited footstep lookup, so it fails if the one-line hook in SharedMoverController.cs is lost.
    /// </summary>
    [Test]
    public async Task FootstepLookupUsesOuterClothingArmor()
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var human = SSpawnAtPosition("MobHuman", TestMap!.GridCoords);
            var armor = SSpawnAtPosition("ClothingC27ArmorHeavyGeneric", TestMap!.GridCoords);
            var expected = SComp<FootstepModifierComponent>(armor).FootstepSoundCollection;
            Assert.That(_inventory.TryEquip(human, armor, "outerClothing", silent: true, force: true), Is.True);

            var mobMover = SComp<MobMoverComponent>(human);
            var xform = SComp<TransformComponent>(human);
            // Enough stored distance that the next lookup is due a step.
            mobMover.LastPosition = xform.Coordinates;
            mobMover.StepSoundDistance = 100f;

            var lookup = typeof(SharedMoverController).GetMethod("TryGetSound", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(lookup, Is.Not.Null, "SharedMoverController.TryGetSound was renamed; update this test.");

            var args = new object?[] { false, human, SComp<InputMoverComponent>(human), mobMover, xform, null, null };
            var found = (bool) lookup!.Invoke(_mover, args)!;

            Assert.That(found, Is.True);
            Assert.That(args[5] as SoundSpecifier, Is.SameAs(expected));
        });
    }
}
