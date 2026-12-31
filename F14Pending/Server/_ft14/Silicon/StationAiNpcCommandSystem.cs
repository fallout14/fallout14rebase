// #Cythisiax Added - ported from fork Content.Server/_Misfits/Silicon/StationAiNpcCommandSystem.cs onto Wizden StationAi/HTN.
// Changes from the fork:
//  - NPCSystem.SetBlackboard / SleepNPC(removeSound) do not exist on Wizden: orders write htn.Blackboard directly (as the
//    live FollowerSystem does) and use SleepNPC(uid, htn);
//  - NpcFactionSystem.IsEntityHostile is a fork method: ported as a private helper (same as FollowerSystem);
//  - DamageChangedEvent is obsolete on Wizden: retaliation reads DamageDealtEvent (Origin / AnyPositive) on the victim;
//  - EntityCoordinates.ToMap/FromMap are obsolete: SharedTransformSystem.ToMapCoordinates/ToCoordinates;
//  - Station AI core lookup reuses SharedStationAiSystem.TryGetCore; the Zax shunt branch stays.
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Server.Ghost.Roles.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.C27;
using Content.Shared._ft14.Silicon;
using Content.Shared.Damage.Systems; // #Cythisiax Added - DamageDealtEvent
using Content.Shared.Examine;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Popups;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Silicons.StationAi;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;

namespace Content.Server._ft14.Silicon;

/// <summary>
/// [Changed by MisfitsCrew/Operator] Coordinates Station AI selection and order control for ZAX NPC units.
/// </summary>
public sealed partial class StationAiNpcCommandSystem : EntitySystem // #Cythisiax Edited - partial (RA0049)
{
    private const string MoveRoot = "StationAiOrderedMoveCompound";
    private const string MoveAndAttackRoot = "StationAiOrderedMoveAndAttackCompound";
    private const string EngageRoot = "StationAiOrderedEngageCompound";
    private const string HoldRoot = "StationAiOrderedHoldCompound";
    private const float MoveRange = 0.75f;
    private const float MoveRangeSquared = MoveRange * MoveRange;

    // #Cythisiax Edited - no readonly on [Dependency] fields (RA0051); one map system, Wizden shared StationAi system, shared UI system
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private SharedStationAiSystem _stationAi = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private StationAiVisionSystem _vision = default!;
    [Dependency] private ExamineSystemShared _examine = default!;

    [Dependency] private EntityQuery<BroadphaseComponent> _broadphaseQuery = default!;
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;
    private readonly Dictionary<EntityUid, List<TrackedMoveTarget>> _activeMoveOrders = new();

    public override void Initialize()
    {
        base.Initialize();

        // [Changed by MisfitsCrew/Operator] Registers Station AI command actions and lifecycle cleanup for commanded ZAX units.
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiSelectNpcActionEvent>(OnSelectNpc);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiClearNpcSelectionActionEvent>(OnClearSelection);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiMoveSelectedNpcsActionEvent>(OnMoveSelected);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiFormationMoveSelectedNpcsActionEvent>(OnFormationMoveSelected);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiMoveAndAttackSelectedNpcsActionEvent>(OnMoveAndAttackSelected);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiEngageSelectedNpcsActionEvent>(OnEngageSelected);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, StationAiHoldSelectedNpcsActionEvent>(OnHoldSelected);
        SubscribeLocalEvent<StationAiNpcCommanderComponent, ComponentShutdown>(OnCommanderShutdown);
        SubscribeLocalEvent<ZaxUnitComponent, DamageDealtEvent>(OnZaxDamaged); // #Cythisiax Edited - DamageChangedEvent is obsolete on Wizden
        SubscribeLocalEvent<StationAiCommandedNpcComponent, MobStateChangedEvent>(OnCommandedNpcMobStateChanged);
        SubscribeLocalEvent<StationAiCommandedNpcComponent, EntityTerminatingEvent>(OnCommandedNpcTerminating);
        SubscribeLocalEvent<StationAiCommandedNpcComponent, ComponentShutdown>(OnCommandedNpcShutdown);

        Subs.BuiEvents<StationAiNpcCommanderComponent>(ZaxLinkedUnitsUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnLinkedUnitsOpened);
            subs.Event<ZaxLinkedUnitsRefreshMessage>(OnLinkedUnitsRefresh);
            subs.Event<ZaxLinkedUnitsWarpMessage>(OnLinkedUnitsWarp);
        });
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_activeMoveOrders.Count == 0)
            return;

        foreach (var (commanderUid, targets) in _activeMoveOrders.ToArray())
        {
            if (!TryComp(commanderUid, out StationAiNpcCommanderComponent? commander))
            {
                _activeMoveOrders.Remove(commanderUid);
                continue;
            }

            if (targets.Count > 0 && !IsMoveOrderComplete(targets))
                continue;

            ClearMoveTargetState((commanderUid, commander));
        }
    }

    private void OnSelectNpc(Entity<StationAiNpcCommanderComponent> ent, ref StationAiSelectNpcActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner) || !CanSee(ent.Owner, Transform(args.Target).Coordinates))
            return;

        args.Handled = true;

        PruneSelection(ent);

        if (ent.Comp.SelectedNpcs.Remove(args.Target))
        {
            RestoreNpc(args.Target, ent.Owner);
            ClearMoveTargetState(ent);
            Dirty(ent);
            return;
        }

        if (ent.Comp.SelectedNpcs.Count >= ent.Comp.MaxSelected)
        {
            _popup.PopupEntity(Loc.GetString("station-ai-npc-command-selection-full"), ent.Owner, ent.Owner, PopupType.SmallCaution);
            return;
        }

        if (!TryGetCommandableNpc(args.Target, ent.Owner, out var htn))
            return;

        EnsureCommandedNpc(args.Target, ent.Owner, htn);
        ent.Comp.SelectedNpcs.Add(args.Target);
        ClearMoveTargetState(ent);
        Dirty(ent);
    }

    private void OnClearSelection(Entity<StationAiNpcCommanderComponent> ent, ref StationAiClearNpcSelectionActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner))
            return;

        args.Handled = true;
        ClearSelection(ent);
    }

    private void OnMoveSelected(Entity<StationAiNpcCommanderComponent> ent, ref StationAiMoveSelectedNpcsActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner) || !CanSee(ent.Owner, args.Target))
            return;

        args.Handled = true;

        var selected = GetValidSelectedNpcs(ent);
        if (selected.Count == 0)
        {
            ClearMoveTargetState(ent);
            SendMoveTargetingFinished(ent.Owner);
            return;
        }

        if (ent.Comp.PendingMoveTargets.Count >= selected.Count)
            ent.Comp.PendingMoveTargets.Clear();

        _activeMoveOrders.Remove(ent.Owner);
        ent.Comp.PendingMoveTargets.Add(GetNetCoordinates(args.Target));
        ent.Comp.MoveTargetPreviews.Clear();
        ent.Comp.MoveTargetPreviews.AddRange(ent.Comp.PendingMoveTargets);
        Dirty(ent);

        if (ent.Comp.PendingMoveTargets.Count < selected.Count)
            return;

        var targets = ent.Comp.PendingMoveTargets
            .Take(selected.Count)
            .Select(netCoords => GetCoordinates(netCoords)) // #Cythisiax Edited - lambda, GetCoordinates method group is ambiguous
            .ToList();

        ApplyMoveTargets(ent.Owner, selected, AssignMoveTargetsByNearest(selected, targets), MoveRoot);
        ent.Comp.PendingMoveTargets.Clear();
        Dirty(ent);
        SendMoveTargetingFinished(ent.Owner);
    }

    private void OnFormationMoveSelected(Entity<StationAiNpcCommanderComponent> ent, ref StationAiFormationMoveSelectedNpcsActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner) || !CanSee(ent.Owner, args.Target))
            return;

        args.Handled = true;
        var selected = GetValidSelectedNpcs(ent);
        var targets = GetFormationMoveTargets(selected, args.Target);

        SetMoveTargetPreviews(ent, targets);
        ApplyMoveTargets(ent.Owner, selected, targets, MoveRoot);
    }

    private void OnMoveAndAttackSelected(Entity<StationAiNpcCommanderComponent> ent, ref StationAiMoveAndAttackSelectedNpcsActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner) || !CanSee(ent.Owner, args.Target))
            return;

        args.Handled = true;
        ClearMoveTargetState(ent);
        ApplyMove(ent, args.Target, formation: false, MoveAndAttackRoot);
    }

    private void OnEngageSelected(Entity<StationAiNpcCommanderComponent> ent, ref StationAiEngageSelectedNpcsActionEvent args)
    {
        if (args.Handled ||
            !ValidateAi(ent.Owner) ||
            !CanSee(ent.Owner, Transform(args.Target).Coordinates) ||
            !HasComp<MobStateComponent>(args.Target) ||
            !_mobState.IsAlive(args.Target))
        {
            return;
        }

        args.Handled = true;
        ClearMoveTargetState(ent);
        foreach (var (npc, htn) in GetValidSelectedNpcs(ent))
        {
            PrepareOrder(npc, ent.Owner, htn, EngageRoot);
            ClearOrderBlackboard(htn);
            htn.Blackboard.SetValue(NPCBlackboard.CurrentOrderedTarget, args.Target); // #Cythisiax Edited - NPCSystem.SetBlackboard does not exist
            _npcFaction.AggroEntity(npc, args.Target);
            Comp<StationAiCommandedNpcComponent>(npc).ForcedHostile = args.Target;
            Replan(npc, htn);
        }
    }

    private void OnHoldSelected(Entity<StationAiNpcCommanderComponent> ent, ref StationAiHoldSelectedNpcsActionEvent args)
    {
        if (args.Handled || !ValidateAi(ent.Owner))
            return;

        args.Handled = true;
        ClearMoveTargetState(ent);
        foreach (var (npc, htn) in GetValidSelectedNpcs(ent))
        {
            PrepareOrder(npc, ent.Owner, htn, HoldRoot);
            ClearOrderBlackboard(htn);
            ClearForcedHostiles(npc, all: true);
            Replan(npc, htn);
        }
    }

    private void OnZaxDamaged(Entity<ZaxUnitComponent> ent, ref DamageDealtEvent args)
    {
        if (!args.AnyPositive || // #Cythisiax Edited - DamageDealtEvent.AnyPositive replaces DamageChangedEvent.DamageIncreased
            args.Origin is not { } attacker ||
            attacker == ent.Owner ||
            Deleted(attacker) ||
            !HasComp<MobStateComponent>(attacker) ||
            !_mobState.IsAlive(attacker) ||
            !TryComp(ent.Owner, out HTNComponent? htn) ||
            !TryComp(ent.Owner, out MobStateComponent? mobState) ||
            !_mobState.IsAlive(ent.Owner, mobState))
        {
            return;
        }

        if (IsZaxFriendlyFire(ent.Owner, attacker))
        {
            ClearMutualZaxAggro(ent.Owner, attacker);
            return;
        }

        // [Changed by MisfitsCrew/Operator] Hold order is absolute: ZAX units do not retaliate while holding.
        if (TryComp(ent.Owner, out StationAiCommandedNpcComponent? commanded) && commanded.HoldingCommand)
        {
            ClearForcedHostiles(ent.Owner, all: true);
            return;
        }

        if (!CanZaxRetaliateAgainst(ent.Owner, attacker))
        {
            ClearSpecificHostile(ent.Owner, attacker);
            return;
        }

        if (htn.Plan != null)
            _htn.ShutdownPlan(htn);

        ClearOrderBlackboard(htn);
        ClearForcedHostiles(ent.Owner);
        htn.RootTask.Task = EngageRoot;
        htn.Blackboard.SetValue(NPCBlackboard.CurrentOrderedTarget, attacker); // #Cythisiax Edited - NPCSystem.SetBlackboard does not exist
        _npcFaction.AggroEntity(ent.Owner, attacker);

        if (commanded != null)
            commanded.ForcedHostile = attacker;

        Replan(ent.Owner, htn);
    }

    private void OnCommanderShutdown(Entity<StationAiNpcCommanderComponent> ent, ref ComponentShutdown args)
    {
        ClearSelection(ent);
    }

    private void OnCommandedNpcMobStateChanged(Entity<StationAiCommandedNpcComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Dead)
            return;

        // [Changed by MisfitsCrew/Operator] Drops dead units from selections so later AI orders can target surviving ZAX units.
        ReleaseDeadOrDeletedNpc(ent.Owner);
        RemCompDeferred<StationAiCommandedNpcComponent>(ent.Owner);
    }

    private void OnCommandedNpcTerminating(Entity<StationAiCommandedNpcComponent> ent, ref EntityTerminatingEvent args)
    {
        ReleaseDeadOrDeletedNpc(ent.Owner);
    }

    private void OnCommandedNpcShutdown(Entity<StationAiCommandedNpcComponent> ent, ref ComponentShutdown args)
    {
        ReleaseDeadOrDeletedNpc(ent.Owner);
    }

    private void OnLinkedUnitsOpened(Entity<StationAiNpcCommanderComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!ValidateAi(ent.Owner))
            return;

        UpdateLinkedUnitsUi(ent.Owner);
    }

    private void OnLinkedUnitsRefresh(Entity<StationAiNpcCommanderComponent> ent, ref ZaxLinkedUnitsRefreshMessage args)
    {
        if (args.Actor != ent.Owner || !ValidateAi(ent.Owner))
            return;

        UpdateLinkedUnitsUi(ent.Owner);
    }

    private void OnLinkedUnitsWarp(Entity<StationAiNpcCommanderComponent> ent, ref ZaxLinkedUnitsWarpMessage args)
    {
        if (args.Actor != ent.Owner ||
            !ValidateAi(ent.Owner) ||
            !TryGetEntity(args.Target, out var target) ||
            !TryGetLinkedUnit(target.Value, out _))
        {
            return;
        }

        if (!TryComp(ent.Owner, out StationAiHeldComponent? held) ||
            !TryGetCore((ent.Owner, held), out var core))
        {
            _popup.PopupEntity(Loc.GetString("zax-linked-units-warp-failed"), ent.Owner, ent.Owner, PopupType.SmallCaution);
            return;
        }

        _stationAi.SwitchRemoteEntityMode((core.Value.Owner, core.Value.Comp), true); // #Cythisiax Fixed - CS8620, the API takes Entity<StationAiCoreComponent?>

        if (core.Value.Comp.RemoteEntity == null)
        {
            _popup.PopupEntity(Loc.GetString("zax-linked-units-warp-failed"), ent.Owner, ent.Owner, PopupType.SmallCaution);
            return;
        }

        _transform.SetCoordinates(core.Value.Comp.RemoteEntity.Value, Transform(target.Value).Coordinates);
        _popup.PopupEntity(Loc.GetString("zax-linked-units-warped", ("unit", Name(target.Value))), ent.Owner, ent.Owner);
        UpdateLinkedUnitsUi(ent.Owner);
    }

    private void ApplyMove(
        Entity<StationAiNpcCommanderComponent> ent,
        EntityCoordinates target,
        bool formation,
        string rootTask = MoveRoot)
    {
        var selected = GetValidSelectedNpcs(ent);
        var targets = formation
            ? GetFormationMoveTargets(selected, target)
            : Enumerable.Repeat(target, selected.Count).ToList();

        ApplyMoveTargets(ent.Owner, selected, targets, rootTask);
    }

    private void ApplyMoveTargets(
        EntityUid commander,
        List<(EntityUid Uid, HTNComponent Htn)> selected,
        List<EntityCoordinates> targets,
        string rootTask)
    {
        var activeMoveTargets = rootTask == MoveRoot
            ? new List<TrackedMoveTarget>()
            : null;

        for (var i = 0; i < selected.Count && i < targets.Count; i++)
        {
            var (npc, htn) = selected[i];
            var moveTarget = targets[i];

            // [Changed by MisfitsCrew/Operator] Applies direct or preserved formation offsets as HTN follow targets for selected ZAX units.
            PrepareOrder(npc, commander, htn, rootTask);
            ClearOrderBlackboard(htn);
            ClearForcedHostiles(npc, all: true);
            // #Cythisiax Edited - NPCSystem.SetBlackboard does not exist: write htn.Blackboard directly
            htn.Blackboard.SetValue(NPCBlackboard.FollowTarget, moveTarget);
            htn.Blackboard.SetValue("FollowCloseRange", MoveRange);
            htn.Blackboard.SetValue("FollowRange", MoveRange);
            Replan(npc, htn);
            activeMoveTargets?.Add(new TrackedMoveTarget(npc, GetNetCoordinates(moveTarget)));
        }

        TrackActiveMoveOrder(commander, activeMoveTargets);
    }

    private List<EntityCoordinates> AssignMoveTargetsByNearest(
        List<(EntityUid Uid, HTNComponent Htn)> selected,
        List<EntityCoordinates> targets)
    {
        if (targets.Count == 0)
            return new List<EntityCoordinates>();

        var remaining = selected.Select((entry, index) => index).ToList();
        var assigned = new EntityCoordinates[selected.Count];

        foreach (var target in targets)
        {
            if (remaining.Count == 0)
                break;

            var selectedIndex = FindNearestSelectedIndex(remaining, selected, target);
            assigned[selectedIndex] = target;
            remaining.Remove(selectedIndex);
        }

        foreach (var index in remaining)
            assigned[index] = targets[Math.Min(index, targets.Count - 1)];

        return assigned.ToList();
    }

    private int FindNearestSelectedIndex(
        List<int> remaining,
        List<(EntityUid Uid, HTNComponent Htn)> selected,
        EntityCoordinates target)
    {
        var targetMap = _transform.ToMapCoordinates(target); // #Cythisiax Edited - EntityCoordinates.ToMap is obsolete
        var bestIndex = remaining[0];
        var bestDistance = float.MaxValue;

        foreach (var index in remaining)
        {
            var npcMap = _transform.GetMapCoordinates(selected[index].Uid);
            var distance = npcMap.MapId == targetMap.MapId
                ? Vector2.DistanceSquared(npcMap.Position, targetMap.Position)
                : float.MaxValue;

            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
        }

        return bestIndex;
    }

    private void SetMoveTargetPreviews(Entity<StationAiNpcCommanderComponent> ent, List<EntityCoordinates> targets)
    {
        ent.Comp.PendingMoveTargets.Clear();
        ent.Comp.MoveTargetPreviews.Clear();

        foreach (var target in targets)
            ent.Comp.MoveTargetPreviews.Add(GetNetCoordinates(target));

        Dirty(ent);
    }

    private void ClearMoveTargetState(Entity<StationAiNpcCommanderComponent> ent)
    {
        _activeMoveOrders.Remove(ent.Owner);

        if (ent.Comp.PendingMoveTargets.Count == 0 && ent.Comp.MoveTargetPreviews.Count == 0)
            return;

        ent.Comp.PendingMoveTargets.Clear();
        ent.Comp.MoveTargetPreviews.Clear();
        Dirty(ent);
    }

    private void TrackActiveMoveOrder(EntityUid commander, List<TrackedMoveTarget>? targets)
    {
        if (targets == null)
            return;

        if (targets.Count == 0)
        {
            if (TryComp(commander, out StationAiNpcCommanderComponent? commanderComp))
                ClearMoveTargetState((commander, commanderComp));
            else
                _activeMoveOrders.Remove(commander);

            return;
        }

        _activeMoveOrders[commander] = targets;
    }

    private bool IsMoveOrderComplete(List<TrackedMoveTarget> targets)
    {
        foreach (var target in targets)
        {
            if (!IsMoveTargetComplete(target))
                return false;
        }

        return true;
    }

    private bool IsMoveTargetComplete(TrackedMoveTarget target)
    {
        if (Deleted(target.Npc) ||
            !TryComp(target.Npc, out MobStateComponent? mobState) ||
            !_mobState.IsAlive(target.Npc, mobState))
        {
            return true;
        }

        var npcMap = _transform.GetMapCoordinates(target.Npc);
        var targetMap = _transform.ToMapCoordinates(GetCoordinates(target.Target)); // #Cythisiax Edited - EntityCoordinates.ToMap is obsolete
        return npcMap.MapId == targetMap.MapId &&
            Vector2.DistanceSquared(npcMap.Position, targetMap.Position) <= MoveRangeSquared;
    }

    private void SendMoveTargetingFinished(EntityUid commander)
    {
        if (TryComp<ActorComponent>(commander, out var actor))
            RaiseNetworkEvent(new StationAiNpcMoveTargetingFinishedEvent(), actor.PlayerSession);
    }

    private List<(EntityUid Uid, HTNComponent Htn)> GetValidSelectedNpcs(Entity<StationAiNpcCommanderComponent> ent)
    {
        var selected = new List<(EntityUid, HTNComponent)>();
        var stale = PruneSelection(ent);

        foreach (var uid in ent.Comp.SelectedNpcs)
        {
            if (!TryGetCommandableNpc(uid, ent.Owner, out var htn))
                continue;

            selected.Add((uid, htn));
        }

        if (stale)
            Dirty(ent);

        return selected;
    }

    private bool PruneSelection(Entity<StationAiNpcCommanderComponent> ent)
    {
        var stale = new List<EntityUid>();

        foreach (var uid in ent.Comp.SelectedNpcs)
        {
            if (!TryGetCommandableNpc(uid, ent.Owner, out _))
            {
                stale.Add(uid);
                continue;
            }
        }

        foreach (var uid in stale)
        {
            ent.Comp.SelectedNpcs.Remove(uid);
            // [Changed by MisfitsCrew/Operator] Restore out-of-view shunted selections instead of leaving their HTN command active.
            if (!Deleted(uid) && !HasComp<ActorComponent>(uid))
                RestoreNpc(uid, ent.Owner);
        }

        // [Changed by MisfitsCrew/Operator] Enforce the lowered cap on state loaded from older or externally modified commanders.
        while (ent.Comp.SelectedNpcs.Count > ent.Comp.MaxSelected)
        {
            var uid = ent.Comp.SelectedNpcs.Last();
            ent.Comp.SelectedNpcs.Remove(uid);
            RestoreNpc(uid, ent.Owner);
            stale.Add(uid);
        }

        return stale.Count > 0;
    }

    private bool TryGetCommandableNpc(EntityUid uid, EntityUid commander, [NotNullWhen(true)] out HTNComponent? htn)
    {
        htn = null;

        if (Deleted(uid) ||
            HasComp<ActorComponent>(uid) ||
            !HasComp<ZaxUnitComponent>(uid) ||
            !TryComp(uid, out htn) ||
            !TryComp(uid, out MobStateComponent? mobState) ||
            !_mobState.IsAlive(uid, mobState))
        {
            return false;
        }

        // [Changed by MisfitsCrew/Operator] Shunted bodies may only retain NPCs that remain in local line of sight.
        if (HasComp<ZaxShuntedComponent>(commander) && !CanSee(commander, Transform(uid).Coordinates))
            return false;

        return !TryComp(uid, out StationAiCommandedNpcComponent? commanded) || IsSameCommander(commander, commanded);
    }

    /// <summary>
    /// [Changed by MisfitsCrew/Operator] Reuses commandability and ownership validation before a core visits an NPC body.
    /// </summary>
    public bool CanTakeDirectControl(EntityUid commander, EntityUid npc)
    {
        return TryGetCommandableNpc(npc, commander, out _);
    }

    private List<EntityCoordinates> GetFormationMoveTargets(
        List<(EntityUid Uid, HTNComponent Htn)> selected,
        EntityCoordinates target)
    {
        var targets = new List<EntityCoordinates>(selected.Count);
        var offsets = GetCurrentFormationOffsets(selected, target);

        for (var i = 0; i < selected.Count && i < offsets.Count; i++)
            targets.Add(OffsetTargetInMap(target, offsets[i]));

        return targets;
    }

    private List<Vector2> GetCurrentFormationOffsets(
        List<(EntityUid Uid, HTNComponent Htn)> selected,
        EntityCoordinates target)
    {
        var offsets = new List<Vector2>(selected.Count);
        if (selected.Count <= 1)
        {
            if (selected.Count == 1)
                offsets.Add(Vector2.Zero);

            return offsets;
        }

        var targetMap = _transform.ToMapCoordinates(target); // #Cythisiax Edited - EntityCoordinates.ToMap is obsolete
        var positions = new List<Vector2>(selected.Count);
        var center = Vector2.Zero;

        foreach (var (uid, _) in selected)
        {
            var mapCoordinates = _transform.GetMapCoordinates(uid);
            if (mapCoordinates.MapId != targetMap.MapId)
            {
                positions.Add(targetMap.Position);
                center += targetMap.Position;
                continue;
            }

            positions.Add(mapCoordinates.Position);
            center += mapCoordinates.Position;
        }

        center /= selected.Count;

        foreach (var position in positions)
            offsets.Add(position - center);

        return offsets;
    }

    private EntityCoordinates OffsetTargetInMap(EntityCoordinates target, Vector2 offset)
    {
        // #Cythisiax Edited - EntityCoordinates.ToMap/FromMap are obsolete: SharedTransformSystem equivalents
        var mapTarget = _transform.ToMapCoordinates(target);
        return _transform.ToCoordinates(new MapCoordinates(mapTarget.Position + offset, mapTarget.MapId));
    }

    // #Cythisiax Edited - public so the camera hack system reuses the same power/core validation
    public bool ValidateAi(EntityUid uid)
    {
        Entity<StationAiCoreComponent>? core;
        // [Changed by MisfitsCrew/Operator] Resolve a shunted commander through its still-inserted brain and original core.
        if (TryComp(uid, out ZaxShuntedComponent? shunted))
        {
            if (!TryComp(shunted.Core, out StationAiCoreComponent? coreComp) ||
                !TryComp(shunted.Brain, out StationAiHeldComponent? brainHeld) ||
                !TryGetCore((shunted.Brain, brainHeld), out var insertedCore) ||
                insertedCore.Value.Owner != shunted.Core)
                return false;

            core = new Entity<StationAiCoreComponent>(shunted.Core, coreComp);
        }
        else if (!TryComp(uid, out StationAiHeldComponent? held) ||
                 !TryGetCore((uid, held), out core))
        {
            return false;
        }

        return _power.IsPowered(core.Value.Owner); // #Cythisiax Edited - EntityUid converts to Entity<SharedApcPowerReceiverComponent?>
    }

    private void UpdateLinkedUnitsUi(EntityUid commander)
    {
        _ui.SetUiState(commander, ZaxLinkedUnitsUiKey.Key, BuildLinkedUnitsState());
    }

    private ZaxLinkedUnitsBoundUserInterfaceState BuildLinkedUnitsState()
    {
        var units = new List<ZaxLinkedUnitEntry>();
        var query = EntityQueryEnumerator<ZaxLinkedUnitComponent, TransformComponent, MetaDataComponent>();

        while (query.MoveNext(out var uid, out _, out var xform, out var meta))
        {
            if (!TryGetLinkedUnit(uid, out var kind))
                continue;

            var mapCoords = _transform.GetMapCoordinates(uid, xform);
            var location = $"{MathF.Round(mapCoords.Position.X)}, {MathF.Round(mapCoords.Position.Y)}";
            units.Add(new ZaxLinkedUnitEntry(
                GetNetEntity(uid),
                meta.EntityName,
                kind,
                location,
                GetNetCoordinates(xform.Coordinates)));
        }

        return new ZaxLinkedUnitsBoundUserInterfaceState(units
            .OrderBy(unit => unit.Kind)
            .ThenBy(unit => unit.Name)
            .ToArray());
    }

    private bool TryGetLinkedUnit(EntityUid uid, out ZaxLinkedUnitKind kind)
    {
        kind = ZaxLinkedUnitKind.Npc;

        if (Deleted(uid) ||
            !HasComp<ZaxLinkedUnitComponent>(uid) ||
            (TryComp(uid, out MobStateComponent? mobState) && _mobState.IsDead(uid, mobState)))
        {
            return false;
        }

        if (HasComp<ActorComponent>(uid))
        {
            kind = ZaxLinkedUnitKind.Player;
            return true;
        }

        if (HasComp<ZaxUnitComponent>(uid))
        {
            kind = ZaxLinkedUnitKind.Npc;
            return true;
        }

        if (HasComp<GhostRoleComponent>(uid) || HasComp<GhostTakeoverAvailableComponent>(uid))
        {
            kind = ZaxLinkedUnitKind.GhostRole;
            return true;
        }

        kind = ZaxLinkedUnitKind.Npc;
        return true;
    }

    /// <summary>
    /// [Changed by MisfitsCrew/Operator] Exposes authoritative core lookup to the shunt lifecycle system.
    /// </summary>
    public bool TryGetCore(
        Entity<StationAiHeldComponent> ai,
        [NotNullWhen(true)] out Entity<StationAiCoreComponent>? core)
    {
        core = null;

        // [Changed by MisfitsCrew/Operator] Resolve the physical core recorded by a shunted controller.
        if (TryComp(ai.Owner, out ZaxShuntedComponent? shunted) &&
            TryComp(shunted.Core, out StationAiCoreComponent? shuntedCore))
        {
            core = new Entity<StationAiCoreComponent>(shunted.Core, shuntedCore);
            return true;
        }

        // #Cythisiax Edited - Wizden SharedStationAiSystem.TryGetCore replaces the fork's container lookup
        if (!_stationAi.TryGetCore(ai.Owner, out var wizdenCore) ||
            wizdenCore.Comp is not { } coreComp)
        {
            return false;
        }

        core = new Entity<StationAiCoreComponent>(wizdenCore.Owner, coreComp);
        return true;
    }

    /// <summary>
    /// [Changed by MisfitsCrew/Operator] Uses local occluded range while shunted and the camera network while in-core.
    /// </summary>
    public bool CanSee(EntityUid ai, EntityCoordinates coordinates)
    {
        if (TryComp(ai, out ZaxShuntedComponent? shunted))
        {
            var viewer = _transform.GetMapCoordinates(ai);
            var target = _transform.ToMapCoordinates(coordinates); // #Cythisiax Edited - EntityCoordinates.ToMap is obsolete
            return viewer.MapId == target.MapId &&
                Vector2.DistanceSquared(viewer.Position, target.Position) <= shunted.CommandRange * shunted.CommandRange &&
                _examine.InRangeUnOccluded(ai, coordinates, shunted.CommandRange);
        }

        // #Cythisiax Edited - TryComp instead of Comp: CanSee can be asked about any entity (hack/command/shunt validation)
        if (!TryComp(ai, out StationAiHeldComponent? aiHeld) ||
            !TryGetCore(new Entity<StationAiHeldComponent>(ai, aiHeld), out var core))
        {
            return false;
        }

        var targetMap = _transform.ToMapCoordinates(coordinates); // #Cythisiax Edited - EntityCoordinates.ToMap is obsolete
        if (!TryGetGrid(coordinates, targetMap, out var gridUid, out var grid) ||
            !_broadphaseQuery.TryComp(gridUid, out var broadphase))
        {
            return false;
        }

        if (Transform(core.Value.Owner).GridUid != gridUid)
            return false;

        var targetTile = _map.LocalToTile(gridUid, grid, coordinates);
        lock (_vision)
        {
            return _vision.IsAccessible((gridUid, broadphase, grid), targetTile);
        }
    }

    private bool TryGetGrid(
        EntityCoordinates coordinates,
        MapCoordinates mapCoordinates,
        out EntityUid gridUid,
        [NotNullWhen(true)] out MapGridComponent? grid)
    {
        gridUid = EntityUid.Invalid;
        grid = null;

        if (_gridQuery.TryComp(coordinates.EntityId, out grid))
        {
            gridUid = coordinates.EntityId;
            return true;
        }

        var resolvedGrid = _transform.GetGrid(coordinates);
        if (resolvedGrid != null && _gridQuery.TryComp(resolvedGrid.Value, out grid))
        {
            gridUid = resolvedGrid.Value;
            return true;
        }

        return _map.TryFindGridAt(mapCoordinates, out gridUid, out grid); // #Cythisiax Edited - SharedMapSystem.TryFindGridAt
    }

    private void PrepareOrder(EntityUid uid, EntityUid commander, HTNComponent htn, string rootTask)
    {
        // [Changed by MisfitsCrew/Operator] Mirrors the existing NPC follower lifecycle so HTN orders restart movement reliably.
        var commanded = EnsureCommandedNpc(uid, commander, htn);
        commanded.HoldingCommand = rootTask == HoldRoot;
        _npc.SleepNPC(uid, htn); // #Cythisiax Edited - Wizden SleepNPC has no removeSound parameter
        htn.RootTask.Task = rootTask;
    }

    private void RestoreNpc(EntityUid uid, EntityUid commander)
    {
        if (!TryComp(uid, out StationAiCommandedNpcComponent? commanded) || !IsSameCommander(commander, commanded))
            return;

        if (TryComp(uid, out HTNComponent? htn))
        {
            if (htn.Plan != null)
                _htn.ShutdownPlan(htn);

            ClearOrderBlackboard(htn);
            ClearForcedHostiles(uid, all: true);

            if (!string.IsNullOrEmpty(commanded.OriginalRootTask))
                htn.RootTask.Task = commanded.OriginalRootTask;

            Replan(uid, htn);
        }

        RemComp<StationAiCommandedNpcComponent>(uid);
    }

    private void ClearSelection(Entity<StationAiNpcCommanderComponent> ent)
    {
        foreach (var uid in new List<EntityUid>(ent.Comp.SelectedNpcs))
            RestoreNpc(uid, ent.Owner);

        _activeMoveOrders.Remove(ent.Owner);
        ent.Comp.SelectedNpcs.Clear();
        ent.Comp.PendingMoveTargets.Clear();
        ent.Comp.MoveTargetPreviews.Clear();
        Dirty(ent);
    }

    private void ClearOrderBlackboard(HTNComponent htn)
    {
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.FollowTarget);
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.MovementTarget);
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        htn.Blackboard.Remove<EntityUid>(NPCBlackboard.CurrentOrderedTarget);
        htn.Blackboard.Remove<EntityUid>("Target");
        htn.Blackboard.Remove<EntityCoordinates>("TargetCoordinates");
        htn.Blackboard.Remove<float>("IdleTime");
        htn.Blackboard.Remove<EntityCoordinates>("FollowIdleTarget");
        htn.Blackboard.Remove<PathResultEvent>("TargetPathfind");
        htn.Blackboard.Remove<PathResultEvent>(NPCBlackboard.PathfindKey);
    }

    private StationAiCommandedNpcComponent EnsureCommandedNpc(EntityUid uid, EntityUid commander, HTNComponent htn)
    {
        // [Changed by MisfitsCrew/Operator] Stores both brain and core ownership to survive Station AI relay identity changes.
        var commanded = EnsureComp<StationAiCommandedNpcComponent>(uid);
        commanded.Commander = commander;
        commanded.CommanderCore = TryGetCommandingCoreUid(commander, out var coreUid)
            ? coreUid
            : EntityUid.Invalid;

        if (string.IsNullOrEmpty(commanded.OriginalRootTask))
            commanded.OriginalRootTask = htn.RootTask.Task;

        return commanded;
    }

    private bool IsSameCommander(EntityUid commander, StationAiCommandedNpcComponent commanded)
    {
        if (commanded.Commander == commander)
            return true;

        return commanded.CommanderCore.IsValid() &&
            TryGetCommandingCoreUid(commander, out var coreUid) &&
            commanded.CommanderCore == coreUid;
    }

    private bool TryGetCommandingCoreUid(EntityUid commander, out EntityUid coreUid)
    {
        coreUid = EntityUid.Invalid;

        // [Changed by MisfitsCrew/Operator] Preserve command ownership by physical core across brain/body relay changes.
        if (TryComp(commander, out ZaxShuntedComponent? shunted) && Exists(shunted.Core))
        {
            coreUid = shunted.Core;
            return true;
        }

        if (!TryComp(commander, out StationAiHeldComponent? held) ||
            !TryGetCore((commander, held), out var core))
        {
            return false;
        }

        coreUid = core.Value.Owner;
        return true;
    }

    /// <summary>
    /// [Changed by MisfitsCrew/Operator] Removes a chassis from this core's selection and returns its HTN to normal
    /// before the core mind takes direct control of it.
    /// </summary>
    public void ReleaseNpcForShunt(EntityUid commander, EntityUid npc)
    {
        if (!TryComp(commander, out StationAiNpcCommanderComponent? commanderComp))
            return;

        // [Changed by MisfitsCrew/Operator] Clear same-core stale ownership left by interrupted targeting or teardown.
        RestoreNpc(npc, commander);
        if (commanderComp.SelectedNpcs.Remove(npc))
        {
            Dirty(commander, commanderComp);
        }
    }

    private void ClearForcedHostiles(EntityUid uid, bool all = false)
    {
        if (!TryComp(uid, out NpcFactionMemberComponent? factionException))
        {
            return;
        }

        if (all)
        {
            foreach (var currentHostile in new List<EntityUid>(factionException.ExceptionalHostiles))
                _npcFaction.DeAggroEntity((uid, factionException), currentHostile);

            if (TryComp(uid, out StationAiCommandedNpcComponent? allCommanded))
                allCommanded.ForcedHostile = null;

            return;
        }

        if (!TryComp(uid, out StationAiCommandedNpcComponent? commanded) ||
            commanded.ForcedHostile is not { } hostile)
        {
            return;
        }

        _npcFaction.DeAggroEntity((uid, factionException), hostile);
        commanded.ForcedHostile = null;
    }

    private bool IsZaxFriendlyFire(EntityUid uid, EntityUid attacker)
    {
        return HasComp<ZaxUnitComponent>(uid) && HasComp<ZaxUnitComponent>(attacker);
    }

    private bool CanZaxRetaliateAgainst(EntityUid uid, EntityUid attacker)
    {
        if (HasComp<ActorComponent>(attacker))
            return true;

        if (HasComp<MisfitsC27Component>(attacker) ||
            !HasComp<NpcFactionMemberComponent>(attacker))
        {
            return false;
        }

        return IsEntityHostile(uid, attacker);
    }

    // #Cythisiax Added - the fork's NpcFactionSystem.IsEntityHostile (hostile by faction or by explicit aggro exception),
    // same helper as FollowerSystem.IsEntityHostile
    private bool IsEntityHostile(Entity<NpcFactionMemberComponent?> ent, Entity<NpcFactionMemberComponent?> other)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !Resolve(other, ref other.Comp, false))
            return false;

        var otherFactions = other.Comp.Factions; // RA0002: read into a local, then call
        foreach (var faction in ent.Comp.HostileFactions)
        {
            if (otherFactions.Contains(faction))
                return true;
        }

        if (!TryComp<FactionExceptionComponent>(ent, out var exception))
            return false;

        var hostiles = exception.Hostiles; // RA0002: read into a local, then call
        return hostiles.Contains(other);
    }

    private void ClearMutualZaxAggro(EntityUid uid, EntityUid other)
    {
        ClearSpecificHostile(uid, other);
        ClearSpecificHostile(other, uid);
    }

    private void ClearSpecificHostile(EntityUid uid, EntityUid target)
    {
        if (!TryComp(uid, out NpcFactionMemberComponent? factionException))
            return;

        _npcFaction.DeAggroEntity((uid, factionException), target);

        if (TryComp(uid, out StationAiCommandedNpcComponent? commanded) && commanded.ForcedHostile == target)
            commanded.ForcedHostile = null;
    }

    private void ReleaseDeadOrDeletedNpc(EntityUid npc)
    {
        // [Changed by MisfitsCrew/Operator] Removes stale NPC references from every AI commander selection during death/deletion cleanup.
        var query = EntityQueryEnumerator<StationAiNpcCommanderComponent>();
        while (query.MoveNext(out var commanderUid, out var commander))
        {
            if (!commander.SelectedNpcs.Remove(npc))
                continue;

            Dirty(commanderUid, commander);
        }

        ClearForcedHostiles(npc, all: true);
    }

    private void Replan(EntityUid uid, HTNComponent htn)
    {
        _htn.Replan(htn);
        EnsureComp<InputMoverComponent>(uid);
        _npc.WakeNPC(uid, htn); // #Cythisiax Edited - Wizden WakeNPC replans too, the explicit Replan above is harmless
    }

    private readonly record struct TrackedMoveTarget(EntityUid Npc, NetCoordinates Target);
}
