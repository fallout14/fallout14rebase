// #Astra Added - HTN planner repairs kept out of the upstream file: plan ranking, a real force-replan,
// elapsed-time updates over the update cap, per-NPC exception isolation, the replan timer after a plan ends,
// and a failure trace for showhtn. HTNSystem.cs calls these from one-line hooks marked #Astra.
using System.Text;
using Content.Server.NPC.HTN.PrimitiveTasks;
using JetBrains.Annotations;
using Robust.Shared.Timing;

namespace Content.Server.NPC.HTN;

/// <summary>
/// Why an NPC's last plan ended badly, for showhtn and ViewVariables.
/// </summary>
public enum HTNFailureKind : byte
{
    None,

    /// <summary>
    /// The planner finished and no branch of the root task was usable.
    /// </summary>
    NoValidBranch,

    /// <summary>
    /// An operator in the running plan returned Failed.
    /// </summary>
    OperatorFailed,

    /// <summary>
    /// An operator threw and the plan was dropped (release builds only).
    /// </summary>
    OperatorException,
}

public sealed partial class HTNComponent
{
    /// <summary>
    /// When this NPC last had its plan updated. Zero until the first update.
    /// </summary>
    [ViewVariables]
    public TimeSpan LastUpdateTime;

    /// <summary>
    /// Set when ForceReplan is called on this NPC from inside its own update; done as soon as that update returns.
    /// </summary>
    [ViewVariables]
    public bool ForceReplanQueued;

    /// <summary>
    /// Plans of the same top branch that failed one after the other. Stretches the wait before the next plan.
    /// </summary>
    [ViewVariables]
    public int FailedPlanStreak;

    /// <summary>
    /// Top branch of the plan that failed last, -1 for none.
    /// </summary>
    [ViewVariables]
    public int FailedPlanBranch = -1;

    [ViewVariables]
    public HTNFailureKind LastFailureKind;

    /// <summary>
    /// The task whose operator failed or threw. Null for <see cref="HTNFailureKind.NoValidBranch"/>.
    /// </summary>
    public HTNPrimitiveTask? LastFailedTask;

    /// <summary>
    /// Branch record of the plan that failed.
    /// </summary>
    public List<int>? LastFailedBranch;

    [ViewVariables]
    public TimeSpan LastFailureTime;

    /// <summary>
    /// Readable form of the last failure. Built only when something reads it.
    /// </summary>
    [ViewVariables]
    public string LastFailure
    {
        get
        {
            var branch = LastFailedBranch == null ? "?" : string.Join(", ", LastFailedBranch);
            var op = LastFailedTask?.Operator.GetType().Name ?? "?";

            return LastFailureKind switch
            {
                HTNFailureKind.NoValidBranch => $"no valid branch (at {LastFailureTime})",
                HTNFailureKind.OperatorFailed => $"{op} failed in branch {branch} (at {LastFailureTime})",
                HTNFailureKind.OperatorException => $"{op} threw in branch {branch} (at {LastFailureTime})",
                _ => "none",
            };
        }
    }
}

public sealed partial class HTNSystem
{
    [Dependency] private IGameTiming _timingAstra = default!;

    /// <summary>
    /// Longest gap, in seconds, that is passed to an NPC as one update. A longer gap means the NPC was asleep,
    /// paused or stuck behind a slow plan job, not waiting its turn, so it gets one tick's worth instead.
    /// </summary>
    public const float MaxUpdateElapsed = 1f;

    /// <summary>
    /// Seconds an NPC waits to plan again after its plan finished or failed, so a plan that ends at once cannot be retried every tick.
    /// </summary>
    public const float FailedPlanRetryFloor = 0.1f;

    /// <summary>
    /// Seconds an NPC waits to plan again after its second failed plan in a row. From the third on it is the full PlanCooldown.
    /// </summary>
    public const float FailedPlanRetrySecond = 0.2f;

    /// <summary>
    /// Seconds an NPC waits to plan again after one of its operators threw.
    /// </summary>
    public const float ExceptionRetryDelay = 1f;

    // The NPC inside Update right now, so ForceReplan on it can wait until the operator loop has returned.
    private HTNComponent? _updating;

    /// <summary>
    /// Whether a freshly made plan should replace the running one.
    /// </summary>
    /// <remarks>
    /// Branch records are compared in order: the first index that differs decides, and the lower index wins,
    /// because branches are listed highest priority first. If the records are equal, or one is the start of the
    /// other, the new plan is not better and the running plan stays.
    /// A new plan that ranks lower is never adopted here, even though it means the running plan's branch could not
    /// be planned again just now. That is normal for a plan partway through (a move-then-attack plan stops being
    /// plannable once the mob is in range), so the running plan is left to finish or fail by itself.
    /// </remarks>
    public static bool IsBetterPlan(IReadOnlyList<int> oldRecord, IReadOnlyList<int> newRecord)
    {
        var shared = Math.Min(oldRecord.Count, newRecord.Count);

        for (var i = 0; i < shared; i++)
        {
            if (oldRecord[i] != newRecord[i])
                return newRecord[i] < oldRecord[i];
        }

        return false;
    }

    /// <summary>
    /// Drops the NPC's plan and any plan being worked out, so it plans from nothing on its next update.
    /// <see cref="Replan"/> only lets the next plan start early and keeps the running one.
    /// </summary>
    [PublicAPI]
    public void ForceReplan(EntityUid uid, HTNComponent? component = null)
    {
        if (!Resolve(uid, ref component, false))
            return;

        ForceReplan(component);
    }

    /// <summary>
    /// Drops the NPC's plan and any plan being worked out, so it plans from nothing on its next update.
    /// The running operator is shut down with status Failed, the same as when an HTN is disabled.
    /// </summary>
    [PublicAPI]
    public void ForceReplan(HTNComponent component)
    {
        // Called from one of this NPC's own operators: the operator loop still holds the plan, so wait for it to return.
        if (_updating == component)
        {
            component.ForceReplanQueued = true;
            return;
        }

        component.ForceReplanQueued = false;
        component.PlanningToken?.Cancel();
        component.PlanningToken = null;
        component.PlanningJob = null;

        if (component.Plan != null)
        {
            ShutdownTask(component.Plan.CurrentOperator, component.Blackboard, HTNOperatorStatus.Failed);
            ShutdownPlan(component);
        }

        component.PlanAccumulator = 0f;
    }

    /// <summary>
    /// Updates one NPC with the time since it last ran. In release builds a throwing operator costs only this NPC its plan.
    /// </summary>
    private void UpdateIsolated(EntityUid uid, HTNComponent comp, float frameTime)
    {
        var elapsed = GetElapsed(comp, frameTime);
        _updating = comp;

        try
        {
            Update(comp, elapsed);
        }
#if EXCEPTION_TOLERANCE
        catch (Exception e)
        {
            DropPlanAfterException(uid, comp, e);
        }
#endif
        finally
        {
            _updating = null;
        }

        if (comp.ForceReplanQueued)
            ForceReplan(comp);
    }

    /// <summary>
    /// Time since this NPC was last updated. Over the npc.max_updates cap NPCs take turns, so this is several ticks
    /// and their cooldowns and operator timers keep real time.
    /// </summary>
    private float GetElapsed(HTNComponent comp, float frameTime)
    {
        var now = _timingAstra.CurTime;
        var last = comp.LastUpdateTime;
        comp.LastUpdateTime = now;

        if (last == TimeSpan.Zero)
            return frameTime;

        var elapsed = (float) (now - last).TotalSeconds;

        if (elapsed <= frameTime || elapsed > MaxUpdateElapsed)
            return frameTime;

        return elapsed;
    }

    /// <summary>
    /// Leaves the NPC with no plan after its update threw, and holds off the next plan so it cannot throw every tick.
    /// </summary>
    [UsedImplicitly] // only called when EXCEPTION_TOLERANCE is defined
    private void DropPlanAfterException(EntityUid uid, HTNComponent comp, Exception e)
    {
        Log.Error($"HTN update threw for {ToPrettyString(uid)}, dropping its plan: {e}");

        var plan = comp.Plan;

        if (plan != null)
        {
            var task = plan.Index < plan.Tasks.Count ? plan.Tasks[plan.Index] : null;
            RecordFailure(comp, HTNFailureKind.OperatorException, task);

            try
            {
                if (task != null)
                    ShutdownTask(task.Operator, comp.Blackboard, HTNOperatorStatus.Failed);

                ShutdownPlan(comp);
            }
            catch (Exception inner)
            {
                Log.Error($"HTN plan shutdown also threw for {ToPrettyString(uid)}: {inner}");
            }
        }

        comp.Plan = null;
        comp.ForceReplanQueued = false;
        comp.PlanAccumulator = MathF.Max(comp.PlanAccumulator, ExceptionRetryDelay);
    }

    /// <summary>
    /// A plan has just finished or failed. Lets the NPC plan again without waiting out the rest of PlanCooldown.
    /// </summary>
    private void PlanEnded(HTNComponent component, bool failed)
    {
        // Counted before the early return below: a plan that failed is a failure whether or not the next one is on its way
        if (!failed)
        {
            component.FailedPlanStreak = 0;
            component.FailedPlanBranch = -1;
        }
        else
        {
            // RecordFailure has just noted the failed plan's branch record. A different top branch is a different
            // plan failing, not the same one again.
            var branch = component.LastFailedBranch is { Count: > 0 } record ? record[0] : -1;

            if (branch != component.FailedPlanBranch)
                component.FailedPlanStreak = 0;

            component.FailedPlanBranch = branch;
            component.FailedPlanStreak = Math.Min(component.FailedPlanStreak + 1, 3);
        }

        // A plan is already on its way; asking again would only plan twice.
        if (component.PlanningJob != null)
            return;

        // Finished plans get a short floor, stretched by the load governor. With no floor a plan that finishes at once
        // (a zero-length wait) was planned again every other tick.
        // A plan that keeps failing backs off: 0.1, 0.2, then the full cooldown (0.45 by default). At a flat 0.1 a mob
        // with an unreachable target asked for a plan, and often a path, ten times a second.
        var wait = component.FailedPlanStreak switch
        {
            <= 1 => FailedPlanRetryFloor,
            2 => MathF.Min(FailedPlanRetrySecond, component.PlanCooldown),
            _ => MathF.Max(component.PlanCooldown, FailedPlanRetryFloor),
        };

        component.PlanAccumulator = MathF.Min(component.PlanAccumulator, wait * _replanScale);
    }

    /// <summary>
    /// Notes why a plan ended. Stores references only, so it costs nothing when nobody is looking.
    /// </summary>
    private void RecordFailure(HTNComponent component, HTNFailureKind kind, HTNPrimitiveTask? task)
    {
        component.LastFailureKind = kind;
        component.LastFailedTask = task;
        component.LastFailedBranch = component.Plan?.BranchTraversalRecord;
        component.LastFailureTime = _timingAstra.CurTime;
    }

    /// <summary>
    /// Adds the last failure to the showhtn text. Only called while someone has the overlay open.
    /// </summary>
    private void AppendFailureTrace(HTNComponent component, StringBuilder text)
    {
        if (component.LastFailureKind == HTNFailureKind.None)
            return;

        text.AppendLine($"last failure: {component.LastFailure}");
    }
}
