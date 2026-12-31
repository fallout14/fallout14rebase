// #Astra Added - the NPC awareness repair: post fallback, downed-target grace, wake on damage, pack assist
#nullable enable
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._ft14.NPC;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.NPC;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Content.Shared.NPC.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._ft14.Npc;

public sealed class F14NpcAwarenessTest : GameTest
{
    // A gun raider: N14RangedHostileCompound, ProximityNPC, NPCRetaliation, faction Raider
    private const string Raider = "N14MobRaiderPsychoRanged";
    private const string Human = "MobHuman";

    private const int FloorSize = 12;

    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    [SidedDependency(Side.Server)] private AwarenessNPCSystem _awareness = default!;
    [SidedDependency(Side.Server)] private DamageableSystem _damageable = default!;
    [SidedDependency(Side.Server)] private MobStateSystem _mobState = default!;
    [SidedDependency(Side.Server)] private NpcFactionSystem _faction = default!;
    [SidedDependency(Side.Server)] private NPCSystem _npc = default!;
    [SidedDependency(Side.Server)] private HTNSystem _htn = default!;
    [SidedDependency(Side.Server)] private SharedMapSystem _map = default!;
    [SidedDependency(Side.Server)] private SharedTransformSystem _transform = default!;

    [Test]
    [Description("A hostile with nobody to fight still gets a plan (it stands at its post), and one moved off its post plans the walk back.")]
    public async Task IdleHostileHoldsPostAndWalksBack()
    {
        // Tests run with pathfinding off
        await OverrideCVar(Side.Server, CCVars.PathfindingEnabled, true);
        await SetUpFloor();

        var mob = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            mob = SpawnMob(Raider, Tile(2, 2));

            var blackboard = SComp<HTNComponent>(mob).Blackboard;
            Assert.That(blackboard.TryGetValue<EntityCoordinates>(AwarenessNPCSystem.HomeKey, out var home, SEntMan), "no post was recorded");
            Assert.That(home.TryDistance(SEntMan, Tile(2, 2), out var off) && off < 0.1f, "the post is not where it spawned");

            // Nobody is near, so the sleep sweep would put it straight back to sleep
            SEntMan.RemoveComponent<ProximityNPCComponent>(mob);
            _npc.WakeNPC(mob);
        });

        Assert.That(await WaitForOperator(mob, op => op is WaitOperator or RandomOperator, 120),
            "a hostile with no target never got a plan to stand at its post");

        await Server.WaitPost(() =>
        {
            _transform.SetCoordinates(mob, Tile(9, 9));
            _htn.Replan(SComp<HTNComponent>(mob));
        });

        // Whether it then arrives depends on gravity and the path graph of the test grid, so only the decision is checked.
        Assert.That(await WaitForOperator(mob, op => op is MoveToOperator, 300),
            "a hostile moved off its post never planned the walk back");
    }

    [Test]
    [Description("Someone who was put in crit is ignored by the mob and its packmate, during crit and after getting up. Hurting the pack ends it.")]
    public async Task DownedTargetIsLeftAloneUntilItFightsBack()
    {
        await SetUpFloor();

        var first = EntityUid.Invalid;
        var second = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (first, second, human) = SpawnPackAndHuman();
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(first);
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(second);

            // Only the first raider is fighting the human, the second is a packmate standing near it
            _faction.AggroEntity(first, human);
            Assert.That(Seen(first), Does.Contain(human));

            _mobState.ChangeMobState(human, MobState.Critical, origin: first);

            Assert.That(_faction.IsIgnored(first, human), "the mob that downed it does not ignore it");
            Assert.That(_faction.IsIgnored(second, human), "the packmate does not ignore it");
            Assert.That(Seen(first), Does.Not.Contain(human), "it is ignored but still comes up as a target");
            Assert.That(Grudges(first), Does.Not.Contain(human), "the grudge against it was kept");
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Null, "the grace clock ran while it was still down");

            _mobState.ChangeMobState(human, MobState.Alive);

            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Not.Null, "getting up did not start the grace clock");
            Assert.That(_faction.IsIgnored(first, human), "the grace ended the moment it got up");
            Assert.That(Seen(second), Does.Not.Contain(human));

            // The human hits the packmate
            Hit(second, human);

            Assert.That(SEntMan.HasComponent<NPCDownedGraceTargetComponent>(human), Is.False, "fighting back did not end the grace");
            Assert.That(_faction.IsIgnored(first, human), Is.False);
            Assert.That(_faction.IsIgnored(second, human), Is.False);
            Assert.That(Grudges(second), Does.Contain(human), "the mob that was hit is not hostile to the one who hit it");
            Assert.That(Seen(second), Does.Contain(human), "the mob that was hit still can't target the one who hit it");
        });
    }

    [Test]
    [Description("The grace runs out by itself some seconds after the target is back up.")]
    public async Task DownedTargetGraceRunsOut()
    {
        await SetUpFloor();

        var raider = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (raider, var packmate, human) = SpawnPackAndHuman();
            // Both, the longest grace in the pack is the one that counts
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(raider).Grace = 1f;
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(packmate).Grace = 1f;

            _mobState.ChangeMobState(human, MobState.Critical, origin: raider);
            _mobState.ChangeMobState(human, MobState.Alive);
            Assert.That(_faction.IsIgnored(raider, human));
        });

        await RunSeconds(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_faction.IsIgnored(raider, human), Is.False, "still ignored after the grace ran out");
            Assert.That(SEntMan.HasComponent<NPCDownedGraceTargetComponent>(human), Is.False);
        });
    }

    [Test]
    [Description("A sleeping mob wakes when someone hurts it and is not put back to sleep straight away.")]
    public async Task DamageWakesSleepingMob()
    {
        await SetUpFloor();

        var raider = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (raider, _, human) = SpawnPackAndHuman();
            Assert.That(SEntMan.HasComponent<ActiveNPCComponent>(raider), Is.False, "the mob is not asleep, the test proves nothing");

            // Only a player's hit wakes a sleeping mob
            Server.PlayerMan.SetAttachedEntity(ServerSession!, human);
            Hit(raider, human);
            Assert.That(SEntMan.HasComponent<ActiveNPCComponent>(raider), "damage did not wake it");

            // No player near it from here on, so only having been attacked keeps it awake
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
        });

        // Longer than one sleep sweep (2 seconds), shorter than the attack memory (15 seconds)
        await RunSeconds(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<ActiveNPCComponent>(raider), "the sweep put it back to sleep");
        });
    }

    [Test]
    [Description("Hurting one raider makes a second raider near it hostile to the attacker, wakes it and tells it where the attacker is.")]
    public async Task PackmateJoinsIn()
    {
        await SetUpFloor();

        await Server.WaitAssertion(() =>
        {
            var (first, second, human) = SpawnPackAndHuman();
            Assert.That(Grudges(second), Does.Not.Contain(human));

            // Only a player's hit wakes sleeping mobs
            Server.PlayerMan.SetAttachedEntity(ServerSession!, human);
            Hit(first, human);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);

            Assert.That(Grudges(first), Does.Contain(human), "the raider that was hit did not turn on the attacker");
            Assert.That(Grudges(second), Does.Contain(human), "the packmate did not turn on the attacker");
            Assert.That(SEntMan.HasComponent<ActiveNPCComponent>(second), "the packmate was not woken");
            Assert.That(SComp<HTNComponent>(second).Blackboard.ContainsKey(AwarenessNPCSystem.AttackerKey),
                "the packmate was not told where the attacker is");
        });
    }

    [Test]
    [Description("Going down a second time during the grace stops the clock, and it starts over on getting back up.")]
    public async Task SecondDowningHoldsTheGrace()
    {
        await SetUpFloor();

        var raider = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (raider, var packmate, human) = SpawnPackAndHuman();
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(raider).Grace = 1f;
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(packmate).Grace = 1f;

            _mobState.ChangeMobState(human, MobState.Critical, origin: raider);
            _mobState.ChangeMobState(human, MobState.Alive);
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Not.Null);

            // Down again with nobody to blame, as when bleeding out. No mob is fighting it now.
            _mobState.ChangeMobState(human, MobState.Critical);
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Null, "the grace clock kept running after it went down again");

            // A shot it fired before it fell lands now. That is not fighting back.
            Hit(packmate, human);
            Assert.That(_faction.IsIgnored(packmate, human), "a hit from a downed target ended the grace");
        });

        // Well past the one second grace
        await RunSeconds(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_mobState.IsCritical(human), "it did not stay down, the test proves nothing");
            Assert.That(_faction.IsIgnored(raider, human), "the grace ran out while it was down");
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Null);

            _mobState.ChangeMobState(human, MobState.Alive);
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Not.Null, "getting up again did not restart the grace clock");
            Assert.That(_faction.IsIgnored(raider, human), "the grace ended the moment it got up again");
        });

        await RunSeconds(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_faction.IsIgnored(raider, human), Is.False, "still ignored after the restarted grace ran out");
            Assert.That(SEntMan.HasComponent<NPCDownedGraceTargetComponent>(human), Is.False);
        });
    }

    [Test]
    [Description("Dying does not end the grace: the clock stops, and someone who is revived is still left alone when they get up.")]
    public async Task DeathThenReviveKeepsTheGrace()
    {
        await SetUpFloor();

        var raider = EntityUid.Invalid;
        var packmate = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (raider, packmate, human) = SpawnPackAndHuman();
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(raider).Grace = 1f;
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(packmate).Grace = 1f;

            _faction.AggroEntity(raider, human);
            _mobState.ChangeMobState(human, MobState.Critical, origin: raider);
            Assert.That(_faction.IsIgnored(raider, human));

            _mobState.ChangeMobState(human, MobState.Dead, origin: raider);
            Assert.That(SEntMan.HasComponent<NPCDownedGraceTargetComponent>(human), "dying ended the grace, a revive has nothing to bring back");
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Null, "the grace clock runs on a dead body");
        });

        // Well past the one second grace
        await RunSeconds(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_mobState.IsDead(human), "it did not stay dead, the test proves nothing");
            Assert.That(_faction.IsIgnored(raider, human), "the grace ran out while it was dead");

            // Revived: back to crit first, then up
            _mobState.ChangeMobState(human, MobState.Critical);
            Assert.That(_faction.IsIgnored(raider, human), "the revive ended the grace");
            Assert.That(_faction.IsIgnored(packmate, human), "the revive ended the grace for the packmate");
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Null, "the grace clock ran while it was still down");

            _mobState.ChangeMobState(human, MobState.Alive);
            Assert.That(SComp<NPCDownedGraceTargetComponent>(human).EndTime, Is.Not.Null, "getting up after a revive did not start the grace clock");
            Assert.That(_faction.IsIgnored(raider, human), "the grace ended the moment the revived target got up");
            Assert.That(Seen(packmate), Does.Not.Contain(human));
        });

        await RunSeconds(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_faction.IsIgnored(raider, human), Is.False, "still ignored after the grace ran out");
            Assert.That(SEntMan.HasComponent<NPCDownedGraceTargetComponent>(human), Is.False);
        });
    }

    [Test]
    [Description("A mob of the pack's faction that turns up after the target went down is told to leave it alone too, within the rescan period and at once when it gets up.")]
    public async Task LateArrivalGetsTheGrace()
    {
        await SetUpFloor();

        var raider = EntityUid.Invalid;
        var late = EntityUid.Invalid;
        var human = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            (raider, _, human) = SpawnPackAndHuman();
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(raider);

            _faction.AggroEntity(raider, human);
            _mobState.ChangeMobState(human, MobState.Critical, origin: raider);
            Assert.That(_faction.IsIgnored(raider, human));

            // Was not there when it went down, and is after it for a reason of its own
            late = SpawnMob(Raider, Tile(6, 0));
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(late);
            _faction.AggroEntity(late, human);
            Assert.That(_faction.IsIgnored(late, human), Is.False, "the late mob is ignoring it already, the test proves nothing");
        });

        // The look around a downed target is once a second
        await RunSeconds(2.5f);

        await Server.WaitAssertion(() =>
        {
            Assert.That(_mobState.IsCritical(human), "it did not stay down, the test proves nothing");
            Assert.That(_faction.IsIgnored(late, human), "a packmate that arrived after the crit was never told to leave the target alone");
            Assert.That(Grudges(late), Does.Not.Contain(human), "the late packmate kept its grudge");
            Assert.That(Seen(late), Does.Not.Contain(human));

            // One more, a moment before it gets up: there is no waiting for the next look
            var last = SpawnMob(Raider, Tile(6, 2));
            SEntMan.EnsureComponent<NPCDownedTargetGraceComponent>(last);
            Assert.That(_faction.IsIgnored(last, human), Is.False);

            _mobState.ChangeMobState(human, MobState.Alive);
            Assert.That(_faction.IsIgnored(last, human), "a packmate that arrived just before it got up attacks it as it rises");

            // Fighting back ends it for the late ones as well
            Hit(late, human);
            Assert.That(_faction.IsIgnored(late, human), Is.False, "the late packmate still ignores a target that fought back");
            Assert.That(_faction.IsIgnored(last, human), Is.False);
            Assert.That(_faction.IsIgnored(raider, human), Is.False);
        });
    }

    [Test]
    [Description("When the walk to where a hit came from is over the memory ends, the spot stays on the blackboard, and the mob does not plan that walk again.")]
    public async Task EndedAttackerMemoryGivesNoWalk()
    {
        // Tests run with pathfinding off
        await OverrideCVar(Side.Server, CCVars.PathfindingEnabled, true);
        await SetUpFloor();

        var mob = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            mob = SpawnMob(Raider, Tile(2, 2));
            var attacker = SpawnMob(Human, Tile(9, 9));

            // Nobody is near, so the sleep sweep would put it straight back to sleep
            SEntMan.RemoveComponent<ProximityNPCComponent>(mob);
            _npc.WakeNPC(mob);

            _awareness.NoteAttacker(mob, attacker);
            Assert.That(_awareness.RemembersAttacker(mob), "an awake mob did not note who attacked it");

            // Gone, so there is nobody to fight and only the spot is left
            SEntMan.DeleteEntity(attacker);
        });

        // It stands on its post, so a walk can only be the one to the attacker's spot
        Assert.That(await WaitForOperator(mob, op => op is MoveToOperator, 300),
            "a mob that remembers an attacker it can't see never planned the walk to where the hit came from");

        await Server.WaitAssertion(() =>
        {
            // Ends the plan, as arriving, a blocked path, a better plan or being put to sleep would
            _htn.ForceReplan(mob);

            Assert.That(_awareness.RemembersAttacker(mob), Is.False, "the memory outlived the walk");
            Assert.That(SComp<HTNComponent>(mob).Blackboard.ContainsKey(AwarenessNPCSystem.AttackerKey),
                "the spot was removed, a plan made earlier that starts now would throw");
        });

        // An operator that throws fails the test by itself
        for (var i = 0; i < 90; i++)
        {
            await RunTicksSync(1);

            await Server.WaitAssertion(() =>
            {
                Assert.That(SComp<HTNComponent>(mob).Plan?.CurrentOperator, Is.Not.InstanceOf<MoveToOperator>(),
                    "it walked to the attacker's spot again after the memory ended");
            });
        }

        Assert.That(await WaitForOperator(mob, op => op is WaitOperator or RandomOperator, 120),
            "after the memory ended it never went back to standing at its post");
    }

    /// <summary>
    /// Two sleeping raiders a tile apart and a human three tiles from them. Nothing here needs them to walk.
    /// </summary>
    private (EntityUid First, EntityUid Second, EntityUid Human) SpawnPackAndHuman()
    {
        var first = SpawnMob(Raider, Tile(0, 0));
        var second = SpawnMob(Raider, Tile(1, 0));
        var human = SpawnMob(Human, Tile(3, 0));

        // Asleep whether or not the test's own player happens to be in wake range
        _npc.SleepNPC(first);
        _npc.SleepNPC(second);

        Assert.That(_faction.IsEntityFriendly(first, second), "the two raiders are not in one faction");
        Assert.That(_faction.IsEntityFriendly(first, human), Is.False, "raiders are friendly to the human, the test proves nothing");

        return (first, second, human);
    }

    private EntityUid SpawnMob(string prototype, EntityCoordinates coordinates)
    {
        var uid = SSpawnAtPosition(prototype, coordinates);

        // The test map has no air
        SEntMan.RemoveComponent<BarotraumaComponent>(uid);
        SEntMan.RemoveComponent<RespiratorComponent>(uid);

        return uid;
    }

    private void Hit(EntityUid target, EntityUid attacker)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict.Add(Blunt, 5);
        _damageable.TryChangeDamage(target, damage, ignoreResistances: true, origin: attacker);
    }

    /// <summary>
    /// Everything the mob's targeting can pick right now: faction enemies and grudges, minus whoever it ignores.
    /// </summary>
    private EntityUid[] Seen(EntityUid mob)
    {
        return _faction.GetNearbyHostiles(mob, 20f).ToArray();
    }

    /// <summary>
    /// Who the mob has turned on personally, which is what retaliation and pack assist add to.
    /// </summary>
    private EntityUid[] Grudges(EntityUid mob)
    {
        return _faction.GetHostiles(mob).ToArray();
    }

    private async Task<bool> WaitForOperator(EntityUid mob, Func<object, bool> wanted, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            var found = false;

            await Server.WaitPost(() =>
            {
                found = SComp<HTNComponent>(mob).Plan is { } plan && wanted(plan.CurrentOperator);
            });

            if (found)
                return true;

            await RunTicksSync(1);
        }

        return false;
    }

    // A floor to stand on, so nobody is left hanging off the test map's single tile
    private async Task SetUpFloor()
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var grid = TestMap!.Grid;
            var tile = TestMap.Tile.Tile;

            for (var x = 0; x < FloorSize; x++)
            {
                for (var y = 0; y < FloorSize; y++)
                {
                    _map.SetTile(grid.Owner, grid.Comp, new Vector2i(x, y), tile);
                }
            }
        });

        // The path graph is rebuilt 0.45 seconds after the tiles change
        await RunTicksSync(90);
    }

    private EntityCoordinates Tile(int x, int y)
    {
        return new EntityCoordinates(TestMap!.Grid.Owner, x + 0.5f, y + 0.5f);
    }
}
