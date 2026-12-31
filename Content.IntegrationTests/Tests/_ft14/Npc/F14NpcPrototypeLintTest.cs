// #Astra Added - NPC prototype lint (HTN root fallback, gun and melee wiring)
// Prototype inspection only: nothing is spawned. See docs/GraphRepair-AIPrePlan.md stage A1 and finding TEST-01 in
// docs/GraphAudit-HTNReliability.md.
#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat.Melee;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat.Ranged;
using Content.Shared._ft14.NPC;
using Content.Shared.Hands.Components;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._ft14.Npc;

/// <summary>
/// Data lint for hostile NPC prototypes.
/// A "hostile mob" here is a concrete entity prototype that has both <see cref="HTNComponent"/> and
/// <see cref="ProximityNPCComponent"/> and whose root compound reaches a gun or melee operator.
/// Entity prototypes do not record which file they came from, so upstream mobs that match are linted too.
/// </summary>
public sealed class F14NpcPrototypeLintTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = false };

    /// <summary>
    /// How far compound tasks are followed. Fork roots nest three levels today.
    /// </summary>
    private const int MaxDepth = 12;

    /// <summary>
    /// Compounds that only do anything while an admin order stands. They hold gun and melee operators behind
    /// their own key and ammo preconditions and sit at the top of both fork hostile roots, so following them
    /// would make the melee root look ranged.
    /// </summary>
    private static readonly HashSet<string> OrderOnlyCompounds = new()
    {
        "NPCOrderedAttackCompound",
    };

    /// <summary>
    /// Compounds accepted as a fallback without looking inside.
    /// </summary>
    private static readonly HashSet<string> AcceptedFallbackCompounds = new()
    {
        // Upstream wander-and-wait. Its last branch is only blocked while the mob is buckled or pulled.
        "IdleCompound",
    };

    /// <summary>
    /// Roots that may end in a conditional branch.
    /// </summary>
    private static readonly HashSet<string> RootsWithoutFallback = new()
    {
        // Upstream rat servant: every branch is keyed on the rat king's current order and one order is always set.
        "RatServantCompound",
    };

    /// <summary>
    /// Mobs under these parents may use a ranged root with no gun and no hands. Matched against every ancestor.
    /// </summary>
    private static readonly HashSet<string> GunlessRangedParents = new()
    {
        // Animals, insects and plants share the ranged root. With no gun the ammo precondition fails and they
        // fall through to melee, so this is harmless.
        "N14MobBaseHostile",
        // Melee robots that set the ranged root themselves (Assaultron). Same fall through to melee.
        "N14MobRobotHostileMelee",
    };

    /// <summary>
    /// Mobs known to have a melee branch and nothing to hit with. Remove an entry once the mob is fixed.
    /// </summary>
    private static readonly HashSet<string> KnownNoMeleeWeapon = new()
    {
        // Empty: the four gun robots from audit section 3.3 got a melee weapon in the stage D3 data pass.
    };

    private sealed record HostileMob(EntityPrototype Proto, HTNCompoundPrototype Root, HashSet<Type> Operators);

    [Test]
    [Description("Every hostile root ends in a branch that can plan with no target, order or route.")]
    public async Task HostileRootsHaveFallbackBranch()
    {
        await Server.WaitAssertion(() =>
        {
            var offenders = new List<string>();

            foreach (var group in HostileMobs().GroupBy(mob => mob.Root.ID).OrderBy(group => group.Key))
            {
                if (RootsWithoutFallback.Contains(group.Key))
                    continue;

                var problem = FallbackProblem(group.First().Root, 0);
                if (problem == null)
                    continue;

                var users = group.Select(mob => mob.Proto.ID).ToList();
                offenders.Add($"{group.Key}: {problem}. Used by {users.Count} mob(s), e.g. {string.Join(", ", users.Take(3))}");
            }

            Assert.That(offenders,
                Is.Empty,
                $"Hostile HTN roots with no unconditional final branch, so the mob gets no plan when idle:\n{string.Join("\n", offenders)}");
        });
    }

    [Test]
    [Description("A mob on a ranged root has a gun, or hands to hold one.")]
    public async Task RangedMobsHaveGun()
    {
        await Server.WaitAssertion(() =>
        {
            var factory = SEntMan.ComponentFactory;
            var gun = factory.GetComponentName<GunComponent>();
            var hands = factory.GetComponentName<HandsComponent>();
            var offenders = new List<string>();

            foreach (var mob in HostileMobs())
            {
                if (!mob.Operators.Contains(typeof(GunOperator)))
                    continue;

                if (mob.Proto.Components.ContainsKey(gun) || mob.Proto.Components.ContainsKey(hands))
                    continue;

                if (HasAncestor(mob.Proto, GunlessRangedParents))
                    continue;

                offenders.Add($"{mob.Proto.ID} (root {mob.Root.ID})");
            }

            Assert.That(offenders,
                Is.Empty,
                $"Mobs on a ranged HTN root with no Gun and no Hands component:\n{string.Join("\n", offenders)}");
        });
    }

    [Test]
    [Description("A mob whose root has a melee branch has a melee weapon, or hands to hold one.")]
    public async Task MeleeMobsHaveMeleeWeapon()
    {
        await Server.WaitAssertion(() =>
        {
            var factory = SEntMan.ComponentFactory;
            var melee = factory.GetComponentName<MeleeWeaponComponent>();
            var hands = factory.GetComponentName<HandsComponent>();
            var offenders = new List<string>();

            foreach (var mob in HostileMobs())
            {
                if (!mob.Operators.Contains(typeof(MeleeOperator)))
                    continue;

                if (mob.Proto.Components.ContainsKey(melee) || mob.Proto.Components.ContainsKey(hands))
                    continue;

                if (KnownNoMeleeWeapon.Contains(mob.Proto.ID))
                    continue;

                offenders.Add($"{mob.Proto.ID} (root {mob.Root.ID})");
            }

            Assert.That(offenders,
                Is.Empty,
                $"Mobs with a melee HTN branch and no MeleeWeapon and no Hands component:\n{string.Join("\n", offenders)}");
        });
    }

    /// <summary>
    /// NPCTest.CompoundRecursion indexes most compound tasks as a side effect, but it skips the tasks of
    /// compounds marked AllowRecursion, the root tasks on entities and the fork's follower fields, which are
    /// plain strings that nothing else validates.
    /// </summary>
    [Test]
    [Description("Every compound an NPC can be sent to exists.")]
    public async Task CompoundReferencesResolve()
    {
        await Server.WaitAssertion(() =>
        {
            var offenders = new List<string>();

            foreach (var compound in SProtoMan.EnumeratePrototypes<HTNCompoundPrototype>().OrderBy(c => c.ID))
            {
                for (var i = 0; i < compound.Branches.Count; i++)
                {
                    foreach (var task in compound.Branches[i].Tasks)
                    {
                        if (task is HTNCompoundTask compoundTask && !HasCompound(compoundTask.Task.Id))
                            offenders.Add($"htnCompound {compound.ID} branch {i}: task {compoundTask.Task.Id}");
                    }
                }

                CheckFollower(compound, "followerFollow", compound.FollowerFollow, offenders);
                CheckFollower(compound, "followerPassive", compound.FollowerPassive, offenders);
                CheckFollower(compound, "followerNeutral", compound.FollowerNeutral, offenders);
            }

            var factory = SEntMan.ComponentFactory;
            foreach (var proto in SProtoMan.EnumeratePrototypes<EntityPrototype>().OrderBy(p => p.ID))
            {
                if (proto.Abstract || Pair.IsTestPrototype(proto))
                    continue;

                if (!proto.TryComp<HTNComponent>(out var htn, factory))
                    continue;

                if (!HasCompound(htn.RootTask.Task.Id))
                    offenders.Add($"entity {proto.ID}: rootTask {htn.RootTask.Task.Id}");
            }

            Assert.That(offenders,
                Is.Empty,
                $"References to htnCompound ids that do not exist:\n{string.Join("\n", offenders)}");
        });
    }

    private void CheckFollower(HTNCompoundPrototype compound, string field, string? target, List<string> offenders)
    {
        if (target != null && !HasCompound(target))
            offenders.Add($"htnCompound {compound.ID}: {field} {target}");
    }

    private bool HasCompound(string id)
    {
        return SProtoMan.HasIndex<HTNCompoundPrototype>(id);
    }

    /// <summary>
    /// Concrete mobs with HTN and ProximityNPC whose root reaches a gun or melee operator, sorted by id.
    /// Mobs whose root does not exist are left out, <see cref="CompoundReferencesResolve"/> reports those.
    /// </summary>
    private List<HostileMob> HostileMobs()
    {
        var factory = SEntMan.ComponentFactory;
        var proximity = factory.GetComponentName<ProximityNPCComponent>();
        var operatorsByRoot = new Dictionary<string, HashSet<Type>>();
        var mobs = new List<HostileMob>();

        foreach (var proto in SProtoMan.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || Pair.IsTestPrototype(proto))
                continue;

            if (!proto.Components.ContainsKey(proximity))
                continue;

            if (!proto.TryComp<HTNComponent>(out var htn, factory))
                continue;

            var rootId = htn.RootTask.Task.Id;
            if (!SProtoMan.TryIndex<HTNCompoundPrototype>(rootId, out var root))
                continue;

            if (!operatorsByRoot.TryGetValue(rootId, out var operators))
            {
                operators = new HashSet<Type>();
                CollectOperators(root, operators, new HashSet<string>(), 0);
                operatorsByRoot[rootId] = operators;
            }

            if (!operators.Contains(typeof(GunOperator)) && !operators.Contains(typeof(MeleeOperator)))
                continue;

            mobs.Add(new HostileMob(proto, root, operators));
        }

        mobs.Sort((a, b) => string.CompareOrdinal(a.Proto.ID, b.Proto.ID));
        return mobs;
    }

    /// <summary>
    /// Gathers the operator types of every primitive task reachable from a compound.
    /// </summary>
    private void CollectOperators(HTNCompoundPrototype compound, HashSet<Type> operators, HashSet<string> visited, int depth)
    {
        if (depth > MaxDepth || !visited.Add(compound.ID))
            return;

        foreach (var branch in compound.Branches)
        {
            foreach (var task in branch.Tasks)
            {
                switch (task)
                {
                    case HTNPrimitiveTask primitive:
                        operators.Add(primitive.Operator.GetType());
                        break;
                    case HTNCompoundTask compoundTask:
                        var id = compoundTask.Task.Id;
                        if (OrderOnlyCompounds.Contains(id))
                            break;

                        if (SProtoMan.TryIndex<HTNCompoundPrototype>(id, out var next))
                            CollectOperators(next, operators, visited, depth + 1);
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Says why a compound's last branch cannot be relied on as a fallback, or null if it can.
    /// The last branch must have no preconditions, and its first step must be unconditional too: a primitive
    /// task with no preconditions, or a compound that passes the same test. Only the first step is looked at
    /// because later steps often test a key that an earlier step in the same branch wrote (HoldPositionCompound
    /// does), which cannot be judged from the data. Whether an operator fails while planning is not known either.
    /// </summary>
    private string? FallbackProblem(HTNCompoundPrototype compound, int depth)
    {
        if (compound.Branches.Count == 0)
            return $"{compound.ID} has no branches";

        var last = compound.Branches[^1];

        if (last.Preconditions.Count > 0)
        {
            var names = string.Join(", ", last.Preconditions.Select(p => p.GetType().Name));
            return $"the last branch of {compound.ID} has preconditions ({names})";
        }

        if (last.Tasks.Count == 0)
            return $"the last branch of {compound.ID} has no tasks";

        switch (last.Tasks[0])
        {
            case HTNPrimitiveTask primitive:
                if (primitive.Preconditions.Count == 0)
                    return null;

                var names = string.Join(", ", primitive.Preconditions.Select(p => p.GetType().Name));
                return $"the last branch of {compound.ID} starts with a conditional {primitive.Operator.GetType().Name} ({names})";

            case HTNCompoundTask compoundTask:
                var id = compoundTask.Task.Id;
                if (AcceptedFallbackCompounds.Contains(id))
                    return null;

                if (depth >= MaxDepth)
                    return $"the fallback chain is still nested at {compound.ID} after {MaxDepth} levels";

                // A missing compound is reported by CompoundReferencesResolve.
                if (!SProtoMan.TryIndex<HTNCompoundPrototype>(id, out var next))
                    return $"the last branch of {compound.ID} points at missing compound {id}";

                return FallbackProblem(next, depth + 1);

            default:
                return $"the last branch of {compound.ID} starts with an unknown task type {last.Tasks[0].GetType().Name}";
        }
    }

    private bool HasAncestor(EntityPrototype proto, HashSet<string> ids)
    {
        foreach (var (id, _) in SProtoMan.EnumerateAllParents<EntityPrototype>(proto.ID))
        {
            if (ids.Contains(id))
                return true;
        }

        return false;
    }
}
