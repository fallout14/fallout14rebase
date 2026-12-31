// #Astra Added - downed-target grace: a mob leaves someone it put in crit alone for a while after they get back up
using System.Linq;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server._ft14.NPC.Followers;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Mobs;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._ft14.NPC;

/// <summary>
/// Stops "crit camping": a raider downs a player, stands over them, and downs them again the moment they recover.
///
/// When anyone goes into crit, the mobs with <see cref="NPCDownedTargetGraceComponent"/> that were fighting them,
/// and those mobs' packmates in range, are told to ignore them through the faction system's per-entity ignore list.
/// The ignore is lifted a while after the target is back on its feet, at once if the target hurts or shoves a mob
/// of the pack's faction, and when the target is deleted. Dying does not end it: the clock stops, so someone who
/// is revived still gets the grace. A body that stays dead is let go after <see cref="DeadTimeout"/>.
///
/// Mobs of the pack's factions that turn up later (called in by the pack, spawned, walked over from further away)
/// are picked up by a look around the target about once a second, and at once when it gets back up.
///
/// Nothing here runs per mob per tick. The work happens when a mob state changes, and the update only walks
/// the entities that are in a grace right now.
/// </summary>
public sealed partial class DownedGraceSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private AwarenessNPCSystem _awareness = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private PowerArmorTargetSystem _powerArmor = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>
    /// How far from the downed target we look for mobs that were fighting it. Past any mob's vision and gun range.
    /// </summary>
    private const float DownerRange = 20f;

    /// <summary>
    /// How often each downed target is looked around for mobs of the pack that came later.
    /// </summary>
    private static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A target that has been dead this long is dropped, so a body nobody revives is not tracked for the whole round.
    /// </summary>
    private static readonly TimeSpan DeadTimeout = TimeSpan.FromMinutes(10);

    private const string TargetKey = "Target";

    private readonly HashSet<Entity<NPCDownedTargetGraceComponent>> _nearby = new();
    private readonly List<Entity<NPCDownedTargetGraceComponent>> _downers = new();
    private readonly List<EntityUid> _expired = new();
    private readonly List<EntityUid> _rescan = new();

    // Mobs that must drop the downed target from their plan. Done in Update, never from inside the damage that
    // downed it: that can be raised while the mob's own plan is running.
    private readonly List<(EntityUid Mob, EntityUid Target)> _dropTarget = new();

    public override void Initialize()
    {
        base.Initialize();

        // Broadcast, the directed one on the mob is taken many times over
        SubscribeLocalEvent<MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<NPCDownedGraceTargetComponent, ComponentShutdown>(OnTargetShutdown);
        SubscribeLocalEvent<NPCDownedTargetGraceComponent, DamageDealtEvent>(OnGraceMobDamaged);
        SubscribeLocalEvent<NPCDownedTargetGraceComponent, DisarmedEvent>(OnGraceMobDisarmed);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        _dropTarget.Clear();
    }

    private void OnMobStateChanged(MobStateChangedEvent args)
    {
        switch (args.NewMobState)
        {
            case MobState.Critical:
                // Also the way back from dead when revived: the grace it had is still there, with the clock stopped
                if (TryComp<NPCDownedGraceTargetComponent>(args.Target, out var down))
                    down.DeadSince = null;

                StartGrace(args.Target, args.Origin);
                break;
            case MobState.Alive:
                if (TryComp<NPCDownedGraceTargetComponent>(args.Target, out var up))
                {
                    up.DeadSince = null;
                    up.EndTime = _timing.CurTime + TimeSpan.FromSeconds(up.Grace);
                    // Whoever of the pack walked up while it was down must not jump it the moment it stands
                    Rescan(args.Target, up);
                }

                break;
            case MobState.Dead:
                // Kept with the clock stopped. A revive would otherwise find nothing to bring back: the mobs
                // dropped their grudges when the grace began, so nobody counts as fighting it any more.
                if (TryComp<NPCDownedGraceTargetComponent>(args.Target, out var dead))
                {
                    dead.EndTime = null;
                    dead.DeadSince = _timing.CurTime;
                }

                break;
        }
    }

    private void StartGrace(EntityUid target, EntityUid? origin)
    {
        // Down again while a grace is running (bleeding out, a stray hit): the clock stops until it is back up.
        // Done before the search below, by now the mobs hold no grudge and nobody counts as fighting it.
        if (TryComp<NPCDownedGraceTargetComponent>(target, out var running))
            running.EndTime = null;

        var xform = Transform(target);

        if (xform.MapID == MapId.Nullspace)
            return;

        _nearby.Clear();
        _lookup.GetEntitiesInRange(_transform.GetMapCoordinates(target, xform), DownerRange, _nearby);

        _downers.Clear();

        foreach (var mob in _nearby)
        {
            if (mob.Owner != target && IsFighting(mob.Owner, target, origin))
                _downers.Add(mob);
        }

        if (_downers.Count == 0)
            return;

        var tracker = EnsureComp<NPCDownedGraceTargetComponent>(target);
        tracker.EndTime = null; // the clock starts when it gets back up

        foreach (var mob in _nearby)
        {
            if (mob.Owner == target)
                continue;

            foreach (var downer in _downers)
            {
                if (!InPack(mob.Owner, downer))
                    continue;

                Apply(mob, target, tracker);
                break;
            }
        }

        // Nobody was told anything. A grace that was already running has mobs in it and stays.
        if (tracker.Mobs.Count == 0)
            RemComp<NPCDownedGraceTargetComponent>(target);
    }

    /// <summary>
    /// Was this mob after the target: it dealt the downing hit, holds a grudge against it, or has it as its current target.
    /// </summary>
    private bool IsFighting(EntityUid mob, EntityUid target, EntityUid? origin)
    {
        if (origin == mob || _faction.GetHostiles(mob).Contains(target))
            return true;

        return TryComp<HTNComponent>(mob, out var htn) &&
               htn.Blackboard.TryGetValue<EntityUid>(TargetKey, out var current, EntityManager) &&
               _powerArmor.Occupant(current) == target;
    }

    /// <summary>
    /// The downer itself, or a mob of one of its factions within its assist range.
    /// </summary>
    private bool InPack(EntityUid mob, Entity<NPCDownedTargetGraceComponent> downer)
    {
        if (mob == downer.Owner)
            return true;

        if (!TryComp<NpcFactionMemberComponent>(mob, out var mobMember) ||
            !TryComp<NpcFactionMemberComponent>(downer.Owner, out var downerMember))
        {
            return false;
        }

        var mobFactions = mobMember.Factions; // RA0002: read into a local, then call
        var downerFactions = downerMember.Factions;

        if (!mobFactions.Overlaps(downerFactions))
            return false;

        var range = downer.Comp.Range;
        return (_transform.GetWorldPosition(mob) - _transform.GetWorldPosition(downer.Owner)).LengthSquared() <= range * range;
    }

    private void Apply(Entity<NPCDownedTargetGraceComponent> mob, EntityUid target, NPCDownedGraceTargetComponent tracker)
    {
        tracker.Grace = MathF.Max(tracker.Grace, mob.Comp.Grace);

        if (TryComp<NpcFactionMemberComponent>(mob.Owner, out var member))
        {
            var factions = member.Factions; // RA0002: read into a local, then call
            tracker.Factions.UnionWith(factions);
        }

        Ignore(mob.Owner, target, tracker);
    }

    private void Ignore(EntityUid mob, EntityUid target, NPCDownedGraceTargetComponent tracker)
    {
        // Ignored for some other reason (a follower's commander, a pet's friend): not ours to lift later.
        // Also true for a mob we already told, when the target goes down a second time.
        if (_faction.IsIgnored(mob, target))
            return;

        // The grudge goes first: dropping it also drops the link the ignore needs to be cleaned up when the target is deleted.
        _faction.DeAggroEntity(mob, target);
        _faction.IgnoreEntity(mob, target);
        tracker.Mobs.Add(mob);

        // Don't go and stand where the shots came from, that is right next to the body
        _awareness.ForgetAttacker(mob, target);
        _dropTarget.Add((mob, target));
    }

    /// <summary>
    /// Tells the mobs of the pack's factions that are near the target now and were not there, or not in range,
    /// when it went down. The grace itself (its length, the factions it is with) is not changed by who turns up.
    /// </summary>
    private void Rescan(EntityUid target, NPCDownedGraceTargetComponent tracker)
    {
        tracker.NextScan = _timing.CurTime + RescanInterval;

        if (tracker.Factions.Count == 0)
            return;

        var xform = Transform(target);

        if (xform.MapID == MapId.Nullspace)
            return;

        _nearby.Clear();
        _lookup.GetEntitiesInRange(_transform.GetMapCoordinates(target, xform), DownerRange, _nearby);

        foreach (var mob in _nearby)
        {
            if (mob.Owner == target || tracker.Mobs.Contains(mob.Owner))
                continue;

            if (!TryComp<NpcFactionMemberComponent>(mob.Owner, out var member))
                continue;

            var factions = member.Factions; // RA0002: read into a local, then call

            if (factions.Overlaps(tracker.Factions))
                Ignore(mob.Owner, target, tracker);
        }
    }

    /// <summary>
    /// Lifts the ignore on every mob and removes the marker from the target.
    /// </summary>
    public void EndGrace(EntityUid target, NPCDownedGraceTargetComponent tracker)
    {
        Lift(target, tracker);
        RemComp<NPCDownedGraceTargetComponent>(target);
    }

    private void Lift(EntityUid target, NPCDownedGraceTargetComponent tracker)
    {
        foreach (var mob in tracker.Mobs)
        {
            if (!Exists(mob))
                continue;

            // Recruited by the target while the grace ran. The ignore is the follower system's now, and it lifts
            // it on dismissal; lifting it here would turn the follower on its own commander.
            if (TryComp<RecruitedFollowerComponent>(mob, out var recruited) && recruited.Commander == target)
                continue;

            _faction.UnignoreEntity(mob, target);
        }

        tracker.Mobs.Clear();
        tracker.Factions.Clear();
    }

    private void OnTargetShutdown(Entity<NPCDownedGraceTargetComponent> ent, ref ComponentShutdown args)
    {
        Lift(ent.Owner, ent.Comp);
    }

    private void OnGraceMobDamaged(Entity<NPCDownedTargetGraceComponent> ent, ref DamageDealtEvent args)
    {
        if (!args.AnyPositive || args.Origin is not { } origin || TerminatingOrDeleted(origin))
            return;

        OnDamagedBy(ent.Owner, _powerArmor.Occupant(origin));
    }

    private void OnGraceMobDisarmed(Entity<NPCDownedTargetGraceComponent> ent, ref DisarmedEvent args)
    {
        if (TerminatingOrDeleted(args.Source))
            return;

        // A shove is fighting back too, or the grace would be thirty free seconds of disarming the pack
        OnDamagedBy(ent.Owner, _powerArmor.Occupant(args.Source));
    }

    /// <summary>
    /// A mob was hurt or shoved by this attacker. If the attacker is in a grace from that mob or its faction, the grace is over.
    /// </summary>
    public void OnDamagedBy(EntityUid mob, EntityUid attacker)
    {
        if (!TryComp<NPCDownedGraceTargetComponent>(attacker, out var tracker))
            return;

        // Still down (the clock only runs once it is back up): this is a shot it fired before it fell, not fighting back.
        if (tracker.EndTime == null)
            return;

        if (!tracker.Mobs.Contains(mob))
        {
            if (!TryComp<NpcFactionMemberComponent>(mob, out var member))
                return;

            var factions = member.Factions; // RA0002: read into a local, then call

            if (!factions.Overlaps(tracker.Factions))
                return;
        }

        EndGrace(attacker, tracker);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_dropTarget.Count > 0)
        {
            foreach (var (mob, target) in _dropTarget)
            {
                DropTarget(mob, target);
            }

            _dropTarget.Clear();
        }

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<NPCDownedGraceTargetComponent>();

        while (query.MoveNext(out var uid, out var tracker))
        {
            if (tracker.EndTime is { } end && now >= end)
            {
                _expired.Add(uid);
                continue;
            }

            if (tracker.DeadSince is { } died)
            {
                // Nobody attacks a body, so there is nobody to tell while it is dead
                if (now - died >= DeadTimeout)
                    _expired.Add(uid);

                continue;
            }

            if (now >= tracker.NextScan)
                _rescan.Add(uid);
        }

        foreach (var uid in _expired)
        {
            if (TryComp<NPCDownedGraceTargetComponent>(uid, out var tracker))
                EndGrace(uid, tracker);
        }

        _expired.Clear();

        // After the walk: telling a mob adds components to it
        foreach (var uid in _rescan)
        {
            if (TryComp<NPCDownedGraceTargetComponent>(uid, out var tracker))
                Rescan(uid, tracker);
        }

        _rescan.Clear();
    }

    /// <summary>
    /// If the mob still has the downed target as its current target, stop what it is doing and make it think again.
    /// </summary>
    private void DropTarget(EntityUid mob, EntityUid target)
    {
        if (!TryComp<HTNComponent>(mob, out var htn) ||
            !htn.Blackboard.TryGetValue<EntityUid>(TargetKey, out var current, EntityManager) ||
            _powerArmor.Occupant(current) != target)
        {
            return;
        }

        // Drops the plan and any plan still being worked out from the old blackboard, which would bring the target back
        _htn.ForceReplan(mob, htn);
        htn.Blackboard.Remove<EntityUid>(TargetKey);
    }
}
