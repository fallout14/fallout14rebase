// #Astra Added - HTN planner repairs: plan ranking and force-replan (Content.FT14/Server/_ft14/NPC/HTNSystem.Astra.cs)
#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.NPC;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._ft14.Npc;

/// <summary>
/// The plan ranking rule on its own; needs no server.
/// </summary>
[TestFixture]
public sealed class F14NpcPlannerCompareTest
{
    // old record, new record, should the new plan replace the old one
    [TestCase(new[] { 0, 2 }, new[] { 1, 0 }, false, TestName = "LowerPriorityRootBranchIsNotBetter")]
    [TestCase(new[] { 1, 0 }, new[] { 0, 5 }, true, TestName = "HigherPriorityRootBranchIsBetter")]
    [TestCase(new[] { 0, 2 }, new[] { 0, 1 }, true, TestName = "SameRootHigherPriorityNestedIsBetter")]
    [TestCase(new[] { 0, 1 }, new[] { 0, 2 }, false, TestName = "SameRootLowerPriorityNestedIsNotBetter")]
    [TestCase(new[] { 0, 1 }, new[] { 0, 1 }, false, TestName = "EqualIsNotBetter")]
    [TestCase(new[] { 0, 1 }, new[] { 0 }, false, TestName = "NewIsPrefixOfOldIsNotBetter")]
    [TestCase(new[] { 0 }, new[] { 0, 1 }, false, TestName = "OldIsPrefixOfNewIsNotBetter")]
    [TestCase(new[] { 1 }, new[] { 0, 3 }, true, TestName = "ShorterOldLosesToHigherPriorityNew")]
    [TestCase(new[] { 0, 3 }, new[] { 1 }, false, TestName = "LongerOldKeptOverLowerPriorityNew")]
    [TestCase(new int[0], new int[0], false, TestName = "EmptyIsNotBetter")]
    public void IsBetterPlan(int[] oldRecord, int[] newRecord, bool expected)
    {
        Assert.That(HTNSystem.IsBetterPlan(oldRecord, newRecord), Is.EqualTo(expected));
    }
}

public sealed class F14NpcPlannerTest : GameTest
{
    // A plain string, not a static ProtoId: the YAML linter checks static id fields on the client too, and the
    // client has no HTN compound prototypes.
    private const string IdleCompound = "IdleCompound";

    [SidedDependency(Side.Server)] private HTNSystem _htn = default!;
    [SidedDependency(Side.Server)] private NPCSystem _npc = default!;

    [Test]
    [Description("ForceReplan drops the running plan and the plan being worked out, and the NPC plans again on its next update.")]
    public async Task ForceReplanDropsPlanAndPlansAgain()
    {
        await CreateTestMap();

        var mob = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            mob = SSpawnAtPosition("MobMouse", TestMap!.GridCoords);

            // The test map has no air, and nothing here should send the mob back to sleep.
            SEntMan.RemoveComponent<BarotraumaComponent>(mob);
            SEntMan.RemoveComponent<RespiratorComponent>(mob);
            SEntMan.RemoveComponent<ProximityNPCComponent>(mob);
        });

        await RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            var htn = SComp<HTNComponent>(mob);
            _npc.WakeNPC(mob, htn);
            Assert.That(SEntMan.HasComponent<ActiveNPCComponent>(mob), "mob did not wake");
            Assert.That(htn.Enabled);

            // Give it a known running plan: the wait task of the stock idle compound, whose operator is already set up.
            if (htn.Plan != null)
            {
                _htn.ShutdownTask(htn.Plan.CurrentOperator, htn.Blackboard, HTNOperatorStatus.Failed);
                _htn.ShutdownPlan(htn);
            }

            var wait = SProtoMan.Index<HTNCompoundPrototype>(IdleCompound)
                .Branches
                .SelectMany(b => b.Tasks)
                .OfType<HTNPrimitiveTask>()
                .First(t => t.Operator is WaitOperator);

            htn.Plan = new HTNPlan(
                new List<HTNPrimitiveTask> { wait },
                new List<int> { 0 },
                new List<Dictionary<string, object>?> { null });

            _htn.ForceReplan(mob, htn);

            Assert.That(htn.Plan, Is.Null, "plan was kept");
            Assert.That(htn.PlanningJob, Is.Null, "plan job was kept");
            Assert.That(htn.PlanningToken, Is.Null);
            Assert.That(htn.PlanAccumulator, Is.Zero, "NPC would wait before planning");
        });

        await RunTicksSync(1);

        await Server.WaitAssertion(() =>
        {
            var htn = SComp<HTNComponent>(mob);

            // Asking for a plan sets the cooldown, so any of these shows the planner was started.
            Assert.That(htn.PlanningJob != null || htn.Plan != null || htn.PlanAccumulator > 0f,
                "NPC did not ask for a plan after ForceReplan");
        });
    }

    [Test]
    [Description("Replan keeps its old meaning: the running plan stays.")]
    public async Task ReplanKeepsRunningPlan()
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var mob = SSpawnAtPosition("MobMouse", TestMap!.GridCoords);
            var htn = SComp<HTNComponent>(mob);

            if (htn.Plan != null)
            {
                _htn.ShutdownTask(htn.Plan.CurrentOperator, htn.Blackboard, HTNOperatorStatus.Failed);
                _htn.ShutdownPlan(htn);
            }

            var wait = SProtoMan.Index<HTNCompoundPrototype>(IdleCompound)
                .Branches
                .SelectMany(b => b.Tasks)
                .OfType<HTNPrimitiveTask>()
                .First(t => t.Operator is WaitOperator);

            var plan = new HTNPlan(
                new List<HTNPrimitiveTask> { wait },
                new List<int> { 0 },
                new List<Dictionary<string, object>?> { null });

            htn.Plan = plan;
            _htn.Replan(htn);

            Assert.That(htn.Plan, Is.SameAs(plan));
            Assert.That(htn.PlanAccumulator, Is.Zero);
        });
    }

    // No test here for "an operator that throws does not stop a second NPC updating": the catch only exists when
    // EXCEPTION_TOLERANCE is defined (Release and Tools builds). Tests build without it, so a throwing operator
    // fails the test run on purpose, the same as every other exception in a system update.
}
