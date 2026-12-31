// #Astra Added - NPC combat repairs: built-in guns refill like a magazine, and "am I hurt" is measured against going down
#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._ft14.NPC;
using Content.Server._ft14.NPC.HTN;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._ft14.NPC;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._ft14.Npc;

public sealed class F14NpcCombatTest : GameTest
{
    // A raider with a pistol built into the mob: 12 rounds, one back every 3 seconds, down at 50 damage, dead at 100.
    // Its root, N14RangedHostileCompound, has the reload branch.
    private const string Raider = "N14MobRaiderPsychoRanged";
    private const string ReloadRoot = "N14RangedHostileCompound";

    // One acid spit at a time, on a root with no reload branch.
    private const string Spitter = "MobXenoSpitter";
    private const string NoReloadRoot = "SimpleRangedHostileCompound";
    private const string FleeKey = "FleeHealthFraction";

    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    [SidedDependency(Side.Server)] private NPCCombatSystem _combat = default!;
    [SidedDependency(Side.Server)] private GunSystem _gun = default!;
    [SidedDependency(Side.Server)] private DamageableSystem _damageable = default!;
    [SidedDependency(Side.Server)] private MobThresholdSystem _thresholds = default!;
    [SidedDependency(Side.Server)] private MobStateSystem _mobState = default!;

    private EntityUid _mob;

    [Test]
    [Description("An emptied built-in gun counts as empty until it is full again, then the ammo check opens.")]
    public async Task EmptyBodyGunStaysShutUntilFull()
    {
        await SpawnRaider();

        // No ticks pass in here, so the gun's own recharge can't change the counts under the test.
        await Server.WaitAssertion(() =>
        {
            var hasAmmo = Precondition(new GunAmmoPrecondition { MinPercent = 0.001f });
            var isEmpty = Precondition(new GunAmmoPrecondition { MaxPercent = 0.001f });
            var blackboard = SComp<HTNComponent>(_mob).Blackboard;
            var capacity = SComp<BasicEntityAmmoProviderComponent>(_mob).Capacity;

            Assert.That(capacity, Is.Not.Null.And.GreaterThan(2), "the raider's gun has no fixed size, the test proves nothing");
            Assert.That(SEntMan.HasComponent<RechargeBasicEntityAmmoComponent>(_mob), "the raider's gun doesn't recharge");

            Assert.That(_combat.MagazineReloading(_mob), Is.False, "reloading with a full gun");
            Assert.That(hasAmmo.IsMet(blackboard), "full gun fails the ammo check");

            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), "empty gun didn't start a reload");
            Assert.That(SComp<NpcCombatGunStateComponent>(_mob).Reloading);
            Assert.That(hasAmmo.IsMet(blackboard), Is.False);
            Assert.That(isEmpty.IsMet(blackboard));

            // The old behaviour fired again here
            SetRounds(1);
            Assert.That(_combat.MagazineReloading(_mob), "reload ended at one round");
            Assert.That(hasAmmo.IsMet(blackboard), Is.False, "ammo check opened at one round");
            Assert.That(isEmpty.IsMet(blackboard), "reload branch closed at one round");

            SetRounds(capacity!.Value - 1);
            Assert.That(hasAmmo.IsMet(blackboard), Is.False, "ammo check opened one round short of full");

            SetRounds(capacity.Value);
            Assert.That(hasAmmo.IsMet(blackboard), "ammo check stayed shut with a full gun");
            Assert.That(isEmpty.IsMet(blackboard), Is.False);
            Assert.That(_combat.MagazineReloading(_mob), Is.False);
            Assert.That(SComp<NpcCombatGunStateComponent>(_mob).Reloading, Is.False);

            // Not empty, so no reload: it only starts at zero
            SetRounds(1);
            Assert.That(hasAmmo.IsMet(blackboard), "a gun that was never emptied is held shut");
        });
    }

    [Test]
    [Description("With the setting off a built-in gun fires again as soon as one round is back.")]
    public async Task MagazineReloadOffByCvar()
    {
        await OverrideCVar(Side.Server, NpcCombatCVars.MagazineReload, false);
        await SpawnRaider();

        await Server.WaitAssertion(() =>
        {
            var hasAmmo = Precondition(new GunAmmoPrecondition { MinPercent = 0.001f });
            var blackboard = SComp<HTNComponent>(_mob).Blackboard;

            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), Is.False);
            Assert.That(hasAmmo.IsMet(blackboard), Is.False);

            SetRounds(1);
            Assert.That(hasAmmo.IsMet(blackboard));
        });
    }

    [Test]
    [Description("A built-in gun with one round is never held shut: there is no magazine to wait for.")]
    public async Task OneRoundBodyGunIsNotReloaded()
    {
        await SpawnMob(Spitter);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<BasicEntityAmmoProviderComponent>(_mob).Capacity, Is.EqualTo(1), "the spitter's gun isn't one round, the test proves nothing");
            Assert.That(SEntMan.HasComponent<RechargeBasicEntityAmmoComponent>(_mob), "the spitter's gun doesn't recharge");
            Assert.That(SEntMan.HasComponent<HTNComponent>(_mob));

            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), Is.False, "one round gun started a reload");
            Assert.That(ReloadFlag(), Is.False);

            // On the raiders' root only the gun's size keeps it out
            SetRoot(ReloadRoot);
            Assert.That(_combat.MagazineReloading(_mob), Is.False, "one round gun started a reload on a root with a reload branch");
            Assert.That(ReloadFlag(), Is.False);
        });
    }

    [Test]
    [Description("A mob whose root has no reload branch keeps the old behaviour, also when it changes root mid reload.")]
    public async Task RootWithoutReloadBranchIsNotReloaded()
    {
        await SpawnRaider();

        await Server.WaitAssertion(() =>
        {
            var hasAmmo = Precondition(new GunAmmoPrecondition { MinPercent = 0.001f });
            var blackboard = SComp<HTNComponent>(_mob).Blackboard;

            SetRoot(NoReloadRoot);
            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), Is.False, "reload started on a root that can't reload");
            Assert.That(ReloadFlag(), Is.False);

            SetRounds(1);
            Assert.That(hasAmmo.IsMet(blackboard), "ammo check held shut on a root that can't reload");

            // Starts on its own root, then is moved (a recruited follower) with the gun still filling
            SetRoot(ReloadRoot);
            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), "empty gun didn't start a reload");

            SetRounds(1);
            SetRoot(NoReloadRoot);
            Assert.That(_combat.MagazineReloading(_mob), Is.False, "reload went on after the root changed");
            Assert.That(ReloadFlag(), Is.False);
            Assert.That(hasAmmo.IsMet(blackboard));
        });
    }

    [Test]
    [Description("A reload is called off after the longest allowed time, the mob fires with what has charged.")]
    public async Task ReloadEndsAtTheCap()
    {
        await OverrideCVar(Side.Server, NpcCombatCVars.MagazineReloadMax, 40f);
        await SpawnRaider();

        await Server.WaitAssertion(() =>
        {
            var hasAmmo = Precondition(new GunAmmoPrecondition { MinPercent = 0.001f });
            var blackboard = SComp<HTNComponent>(_mob).Blackboard;

            SetRounds(0);
            Assert.That(_combat.MagazineReloading(_mob), "empty gun didn't start a reload");
            var state = SComp<NpcCombatGunStateComponent>(_mob);

            // No ticks pass in here, so the time since the gun ran dry is moved instead
            SetRounds(3);
            state.ReloadStarted -= TimeSpan.FromSeconds(39);
            Assert.That(_combat.MagazineReloading(_mob), "reload ended before the cap");
            Assert.That(hasAmmo.IsMet(blackboard), Is.False);

            state.ReloadStarted -= TimeSpan.FromSeconds(2);
            Assert.That(_combat.MagazineReloading(_mob), Is.False, "reload went on past the cap");
            Assert.That(state.Reloading, Is.False);
            Assert.That(hasAmmo.IsMet(blackboard), "ammo check stayed shut past the cap");
        });
    }

    [Test]
    [Description("A standing raider counts as badly hurt close to going down, which the old sum against dying never reached.")]
    public async Task HurtIsMeasuredAgainstCrit()
    {
        await SpawnRaider();

        await Server.WaitAssertion(() =>
        {
            var hurt = Precondition(new SelfHealthBelowPrecondition { ThresholdKey = FleeKey });
            var blackboard = SComp<HTNComponent>(_mob).Blackboard;
            blackboard.SetValue(FleeKey, 0.25f);

            var crit = _thresholds.GetThresholdForState(_mob, MobState.Critical).Float();
            var dead = _thresholds.GetThresholdForState(_mob, MobState.Dead).Float();
            Assert.That(crit, Is.GreaterThan(0f), "the raider has no critical state, the test proves nothing");
            Assert.That(dead, Is.GreaterThan(crit));

            Assert.That(hurt.IsMet(blackboard), Is.False, "unhurt raider counts as hurt");

            // 60% of the way to going down: not under a quarter left by either sum
            Hit(crit * 0.6f);
            Assert.That(hurt.IsMet(blackboard), Is.False, "hurt too early");

            // 80% of the way to going down: a fifth left
            Hit(crit * 0.2f);
            var damage = Damage();
            Assert.That(damage, Is.LessThan(crit), "the raider went down, the test proves nothing");
            Assert.That(_mobState.IsAlive(_mob));
            Assert.That(SelfHealthBelowPrecondition.IsBelow(damage, dead, 0.25f), Is.False, "the old sum was already true here");
            Assert.That(hurt.IsMet(blackboard), "raider close to going down doesn't count as hurt");
        });
    }

    private Task SpawnRaider()
    {
        return SpawnMob(Raider);
    }

    private async Task SpawnMob(string prototype)
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            _mob = SSpawnAtPosition(prototype, TestMap!.GridCoords);

            // The test map has no air
            SEntMan.RemoveComponent<BarotraumaComponent>(_mob);
            SEntMan.RemoveComponent<RespiratorComponent>(_mob);
        });
    }

    private T Precondition<T>(T precondition) where T : HTNPrecondition
    {
        precondition.Initialize(SEntMan.EntitySysManager.DependencyCollection);
        return precondition;
    }

    private void SetRoot(string compound)
    {
        SComp<HTNComponent>(_mob).RootTask = new HTNCompoundTask { Task = compound };
    }

    private bool ReloadFlag()
    {
        return SEntMan.TryGetComponent<NpcCombatGunStateComponent>(_mob, out var state) && state.Reloading;
    }

    private void SetRounds(int count)
    {
        Assert.That(_gun.UpdateBasicEntityAmmoCount(_mob, count), $"couldn't set the gun to {count} rounds");
    }

    private void Hit(float amount)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict.Add(Blunt, amount);
        _damageable.TryChangeDamage(_mob, damage, ignoreResistances: true, ignoreGlobalModifiers: true);
    }

    private float Damage()
    {
        return _damageable.GetTotalDamage((_mob, SComp<DamageableComponent>(_mob))).Float();
    }
}
