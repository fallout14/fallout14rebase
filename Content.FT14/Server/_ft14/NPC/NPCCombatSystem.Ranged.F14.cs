// #Cythisiax Added - live fork ranged behaviour: aim lead and spread, giving up on unseen targets, no friendly fire
using System.Numerics;
using Content.Server._ft14.NPC; // #Astra Added - this and the other new usings are for the block at the bottom
using Content.Server._ft14.NPC.HTN;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared._ft14.NPC;
using Content.Shared.ActionBlocker;
using Content.Shared.Damage.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    /// <summary>
    /// How wide a mob counts when checking if a friend is in the way of a shot.
    /// </summary>
    private const float FriendlyFireRadius = 0.45f;

    private void TickOutOfSight(EntityUid uid, NPCRangedCombatComponent comp, float frameTime)
    {
        comp.OutOfSightTime += frameTime;

        if (comp.OutOfSightTime < comp.LoseTargetDelay)
            return;

        comp.OutOfSightTime = 0f;
        comp.Status = CombatStatus.TargetUnreachable;

        if (TryComp<HTNComponent>(uid, out var htn))
            htn.Blackboard.SetValue(NPCBlackboard.LostTarget, comp.Target);
    }

    private Vector2 LeadTarget(Entity<GunComponent> gun, Vector2 targetPos, Vector2 targetVelocity, float distance)
    {
        // Beams land instantly so there is nothing to lead
        if (TryComp<BatteryAmmoProviderComponent>(gun, out var battery) &&
            _prototypes.TryIndex(battery.Prototype, out var ammo) &&
            ammo.Components.ContainsKey("HitscanAmmo"))
        {
            return targetPos;
        }

        var bulletSpeed = gun.Comp.ProjectileSpeedModified > 0f ? gun.Comp.ProjectileSpeedModified : gun.Comp.ProjectileSpeed;

        if (bulletSpeed <= 0f)
            bulletSpeed = ShootSpeed;

        return targetPos + targetVelocity * distance / bulletSpeed;
    }

    /// <summary>
    /// Spreads the shot a little more the farther away the target is.
    /// </summary>
    private Vector2 SpreadAim(NPCRangedCombatComponent comp, Vector2 from, Vector2 to, float distance)
    {
        if (comp.AimSpreadPerTile <= 0f)
            return to;

        var spread = Angle.FromDegrees(comp.AimSpreadPerTile * distance);
        var jitter = new Angle(_random.NextFloat(-1f, 1f) * spread.Theta);
        return from + jitter.RotateVec(to - from);
    }

    /// <summary>
    /// Is a living friendly mob close to the line from us to where we are shooting.
    /// </summary>
    // #Astra Changed - C3 (FLOW-06): the checked strip widens with distance by spreadTan, and the friend's position is handed back
    private bool FriendlyInTheWay(EntityUid shooter, EntityUid target, TransformComponent shooterXform, Vector2 from, Vector2 to, float spreadTan, out Vector2 friendPos)
    {
        friendPos = default;
        var line = to - from;
        var lineLength = line.Length();

        if (lineLength < 0.01f)
            return false;

        var direction = line / lineLength;
        var mapCoords = new MapCoordinates(from, shooterXform.MapID);

        foreach (var friend in _lookup.GetEntitiesInRange<NpcFactionMemberComponent>(mapCoords, lineLength + FriendlyFireMaxRadius, LookupFlags.Dynamic))
        {
            var friendUid = friend.Owner;

            if (friendUid == shooter || friendUid == target)
                continue;

            if (!_npcFaction.IsEntityFriendly(shooter, friendUid) || _mobState.IsDead(friendUid))
                continue;

            var offset = _transform.GetWorldPosition(friendUid) - from;
            var along = Vector2.Dot(offset, direction);

            // Behind us or past the target doesn't matter
            if (along < 0f || along > lineLength)
                continue;

            // #Astra Changed - C3: was a flat FriendlyFireRadius
            var width = MathF.Min(FriendlyFireRadius + along * spreadTan, FriendlyFireMaxRadius);

            if ((offset - direction * along).Length() <= width)
            {
                friendPos = from + offset;
                return true;
            }
        }

        return false;
    }

    // #Astra Added - everything below: C1 magazine reload, C2 bullet path, C3 sidestep, E3 failed shots

    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;

    [Dependency] private EntityQuery<NpcCombatGunStateComponent> _gunStateQuery = default!;
    [Dependency] private EntityQuery<HTNComponent> _htnQuery = default!;
    [Dependency] private EntityQuery<MobStateComponent> _mobStateQuery = default!;
    [Dependency] private EntityQuery<RequireProjectileTargetComponent> _needsAimQuery = default!;
    [Dependency] private EntityQuery<InputMoverComponent> _moverQuery = default!;

    /// <summary>
    /// The friend check never gets wider than this, however far the target is, so a group can still fire.
    /// </summary>
    private const float FriendlyFireMaxRadius = 1f;

    /// <summary>
    /// The most gun spread (half angle) the friend check widens for.
    /// </summary>
    private static readonly Angle FriendlyFireMaxSpread = Angle.FromDegrees(6);

    /// <summary>
    /// How long a "friend in the way" answer is reused before looking again.
    /// </summary>
    private static readonly TimeSpan AllyRecheck = TimeSpan.FromSeconds(0.2);

    /// <summary>
    /// How long "the bullet would hit something" keeps the stand-and-shoot branch closed, so the mob moves.
    /// </summary>
    private static readonly TimeSpan FireLineBlockedTime = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a "still blocked" answer is reused while the shooter is walking, so it is not one ray per tick.
    /// </summary>
    private static readonly TimeSpan BulletRecheck = TimeSpan.FromSeconds(0.2);

    /// <summary>
    /// Blocked answers further apart than this are separate problems, the give up timer starts again.
    /// </summary>
    private static readonly TimeSpan BulletBlockGap = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the bullet check stays off after the shooter gave up on finding a clear shot and fires at the obstacle.
    /// </summary>
    private static readonly TimeSpan FireAnywayTime = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long one look at NpcCombatFireLineClearPrecondition keeps the bullet check on for a mob. Much longer than
    /// the time between two plans, so a mob whose plan has the escape branch never drops out while it fights.
    /// </summary>
    private static readonly TimeSpan BulletCheckOptInTime = TimeSpan.FromSeconds(5);

    private const float SidestepDistance = 1.5f;

    /// <summary>
    /// How close to the sidestep spot counts as there. Set on the steering, which may still hold a plan's much larger range.
    /// </summary>
    private const float SidestepArriveRange = 0.2f;
    private static readonly TimeSpan SidestepTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SidestepCooldown = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// Failed shots further apart than this are separate problems. A slow gun gets longer, see <see cref="AfterShotAttempt"/>.
    /// </summary>
    private const float ShotFailGap = 1.5f;

    /// <summary>
    /// The blackboard key ReloadGunOperator reads by default. Zero or less means the mob never reloads.
    /// </summary>
    private const string ReloadTimeKey = "ReloadTime";

    /// <summary>
    /// How deep compounds inside compounds are followed when looking for a reload task.
    /// </summary>
    private const int MaxCompoundDepth = 32;

    private bool _magazineReload;
    private float _magazineReloadMax;
    private bool _bulletPathCheck;
    private float _bulletBlockGiveUp;
    private bool _allySidestep;
    private float _shotFailTime;
    private float _shotFailBackoff;

    /// <summary>
    /// Root compound id to "has a ReloadGunOperator somewhere in it". Filled on demand, emptied when prototypes reload.
    /// </summary>
    private readonly Dictionary<string, bool> _reloadRoots = new();

    private void InitializeRangedF14()
    {
        Subs.CVar(_cfg, NpcCombatCVars.MagazineReload, v => _magazineReload = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.MagazineReloadMax, v => _magazineReloadMax = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.BulletPathCheck, v => _bulletPathCheck = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.BulletBlockGiveUp, v => _bulletBlockGiveUp = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.AllySidestep, v => _allySidestep = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.ShotFailTime, v => _shotFailTime = v, true);
        Subs.CVar(_cfg, NpcCombatCVars.ShotFailBackoff, v => _shotFailBackoff = v, true);

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloadedF14);
    }

    private void OnPrototypesReloadedF14(PrototypesReloadedEventArgs args)
    {
        _reloadRoots.Clear();
    }

    /// <summary>
    /// C1 (FLOW-05). True while this NPC's built-in self charging gun is refilling after running dry.
    /// It starts at zero rounds and ends when the gun is full, or after ft14.npc.magazine_reload_max seconds.
    /// Guns held in a hand are left alone, and so is every mob <see cref="CanMagazineReload"/> turns down.
    /// </summary>
    public bool MagazineReloading(EntityUid owner, EntityUid gun, int count, int capacity)
    {
        _gunStateQuery.TryGetComponent(owner, out var state);

        if (state is { Reloading: true })
        {
            if (count < capacity && CanMagazineReload(owner, gun, capacity) && !ReloadTimedOut(state))
                return true;

            state.Reloading = false;
            return false;
        }

        if (count > 0 || !CanMagazineReload(owner, gun, capacity))
            return false;

        state ??= EnsureComp<NpcCombatGunStateComponent>(owner);
        state.Reloading = true;
        state.ReloadStarted = _timing.CurTime;
        return true;
    }

    /// <summary>
    /// C1. Only a mob that has something to do while its gun fills gets the magazine reload: a built-in self charging
    /// gun with more than one round, and a plan that can reach a ReloadGunOperator. Everything else (one-shot spitters,
    /// turrets, followers, roots without a reload branch) waits for the next round in its ranged plan, as before.
    /// </summary>
    private bool CanMagazineReload(EntityUid owner, EntityUid gun, int capacity)
    {
        return _magazineReload &&
               capacity > 1 &&
               gun == owner &&
               _rechargeQuery.HasComponent(gun) &&
               _htnQuery.TryGetComponent(owner, out var htn) &&
               htn.RootTask != null &&
               RootCanReload(htn.RootTask.Task.Id) &&
               htn.Blackboard.GetValueOrDefault<float>(ReloadTimeKey, EntityManager) > 0f &&
               // An ordered attack has no reload branch, the mob would spend the whole refill in melee
               !htn.Blackboard.ContainsKey(Content.Server._ft14.NPC.Routes.NPCRouteSystem.AttackKey);
    }

    private bool ReloadTimedOut(NpcCombatGunStateComponent state)
    {
        return _magazineReloadMax > 0f && (_timing.CurTime - state.ReloadStarted).TotalSeconds >= _magazineReloadMax;
    }

    /// <summary>
    /// Does this root compound have a ReloadGunOperator anywhere under it. Looked up by the mob's current root, so a
    /// follower moved to another root is judged by that one.
    /// </summary>
    private bool RootCanReload(string rootId)
    {
        if (_reloadRoots.TryGetValue(rootId, out var known))
            return known;

        var found = CompoundHasReload(rootId, new HashSet<string>(), 0);
        _reloadRoots[rootId] = found;
        return found;
    }

    private bool CompoundHasReload(string id, HashSet<string> seen, int depth)
    {
        if (depth > MaxCompoundDepth ||
            !seen.Add(id) ||
            !_prototypes.TryIndex<HTNCompoundPrototype>(id, out var compound))
        {
            return false;
        }

        foreach (var branch in compound.Branches)
        {
            foreach (var task in branch.Tasks)
            {
                switch (task)
                {
                    case HTNPrimitiveTask { Operator: ReloadGunOperator }:
                        return true;
                    case HTNCompoundTask sub when CompoundHasReload(sub.Task.Id, seen, depth + 1):
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="MagazineReloading(EntityUid, EntityUid, int, int)"/> for callers that have not counted the ammo yet.
    /// </summary>
    public bool MagazineReloading(EntityUid owner)
    {
        if (!_gun.TryGetGun(owner, out var gun))
            return false;

        var ammoEv = new GetAmmoCountEvent();
        RaiseLocalEvent(gun, ref ammoEv);
        return MagazineReloading(owner, gun, ammoEv.Count, ammoEv.Capacity);
    }

    /// <summary>
    /// Hook for GunAmmoPrecondition. A refilling gun counts as empty. A gun whose shots keep failing (E3) fails
    /// any check that asks for ammo, which is what a false return means.
    /// </summary>
    public bool AdjustAmmoPercent(EntityUid owner, EntityUid gun, int count, int capacity, float minPercent, ref float percent)
    {
        if (MagazineReloading(owner, gun, count, capacity))
        {
            percent = 0f;
            return true;
        }

        return minPercent <= 0f || !GunJammed(owner);
    }

    /// <summary>
    /// E3. True while the NPC is leaving its gun alone because its shots kept failing.
    /// </summary>
    public bool GunJammed(EntityUid owner)
    {
        return _gunStateQuery.TryGetComponent(owner, out var state) && _timing.CurTime < state.JammedUntil;
    }

    /// <summary>
    /// C2. True for a moment after the NPC found something its bullet would hit between it and its target.
    /// </summary>
    public bool FireLineBlocked(EntityUid owner)
    {
        return _gunStateQuery.TryGetComponent(owner, out var state) && _timing.CurTime < state.FireLineBlockedUntil;
    }

    /// <summary>
    /// C2. Called by NpcCombatFireLineClearPrecondition each time it is looked at for this mob. Only plans with that
    /// check have a branch to move to when the bullet path is blocked, so only those mobs get the bullet check.
    /// </summary>
    public void OptInBulletPathCheck(EntityUid owner)
    {
        // A plan worked out a moment ago can still be looked at after its mob is gone
        if (!_bulletPathCheck || TerminatingOrDeleted(owner))
            return;

        EnsureComp<NpcCombatGunStateComponent>(owner).BulletCheckOptIn = _timing.CurTime + BulletCheckOptInTime;
    }

    /// <summary>
    /// Can this shooter walk somewhere else. Turrets and anything bolted down can't.
    /// </summary>
    private bool CanReposition(EntityUid uid, TransformComponent xform)
    {
        return !xform.Anchored && _moverQuery.HasComponent(uid);
    }

    /// <summary>
    /// Runs every tick for a shooter with a target and a gun. True means hold fire this tick.
    /// </summary>
    private bool HoldFire(EntityUid uid, NPCRangedCombatComponent comp, EntityUid gun, int count, int capacity)
    {
        if (_gunStateQuery.TryGetComponent(uid, out var state) &&
            state.SidestepCoordinates != null &&
            _timing.CurTime >= state.SidestepEnd)
        {
            EndSidestep(uid, state);
        }

        if (!MagazineReloading(uid, gun, count, capacity))
            return false;

        // Fails the gun operator so the plan moves on to the reload branch
        comp.Status = CombatStatus.Unspecified;
        comp.ShootAccumulator = 0f;
        return true;
    }

    /// <summary>
    /// The last look before the trigger is pulled. False means no shot: a friend is in the way (C3), or something
    /// the bullet would hit is (C2).
    /// </summary>
    private bool FireLineClear(
        EntityUid uid,
        NPCRangedCombatComponent comp,
        Entity<GunComponent> gun,
        TransformComponent xform,
        Vector2 worldPos,
        Vector2 targetPos,
        Vector2 targetSpot)
    {
        var now = _timing.CurTime;
        _gunStateQuery.TryGetComponent(uid, out var state);

        // Looked a moment ago and a friend was there
        if (state != null && now < state.AllyBlockedUntil)
            return false;

        var spread = Math.Min(gun.Comp.MinAngleModified.Theta * 0.5, FriendlyFireMaxSpread.Theta);
        // The wider strip is for shooters that can step aside. A turret can't, it would only hold fire more often,
        // so it keeps the flat strip it always had.
        var spreadTan = CanReposition(uid, xform) ? MathF.Tan((float) Math.Max(spread, 0.0)) : 0f;

        if (FriendlyInTheWay(uid, comp.Target, xform, worldPos, targetSpot, spreadTan, out var friendPos))
        {
            state ??= EnsureComp<NpcCombatGunStateComponent>(uid);
            state.AllyBlockedUntil = now + AllyRecheck;
            TrySidestep(uid, state, xform, worldPos, targetSpot, friendPos);
            return false;
        }

        if (state != null)
            EndSidestep(uid, state);

        // Only for mobs whose plan asked (see OptInBulletPathCheck) and that can walk. Everybody else shoots as before,
        // at the obstacle if there is one. Also off for a while after giving up on a clear shot.
        if (!_bulletPathCheck ||
            state == null ||
            now >= state.BulletCheckOptIn ||
            now < state.FireAnywayUntil ||
            !CanReposition(uid, xform))
        {
            return true;
        }

        // Looked a moment ago while walking and it was blocked
        if (now < state.BulletRecheck)
            return false;

        if (!BulletPathBlocked(uid, comp.Target, xform.MapID, worldPos, targetPos))
        {
            state.BulletBlockedSince = null;
            state.RepositionTried = false;
            return true;
        }

        if (state.BulletBlockedSince == null || now - state.LastBulletBlocked > BulletBlockGap)
        {
            state.BulletBlockedSince = now;
            state.RepositionTried = false;
        }

        state.LastBulletBlocked = now;

        var moving = _steeringQuery.TryGetComponent(uid, out var steering) && steering.Status == SteeringStatus.Moving;

        // No cover exploit: blocked for too long, or we already went for a better spot, that move is over and it is
        // still blocked. Shoot the obstacle like before for a few seconds, then try for a better spot again.
        if ((_bulletBlockGiveUp > 0f && (now - state.BulletBlockedSince.Value).TotalSeconds >= _bulletBlockGiveUp) ||
            (state.RepositionTried && !moving))
        {
            state.BulletBlockedSince = null;
            state.RepositionTried = false;
            state.FireAnywayUntil = now + FireAnywayTime;
            state.FireLineBlockedUntil = TimeSpan.Zero;
            return true;
        }

        // Keeps the stand-and-shoot branch closed, see NpcCombatFireLineClearPrecondition
        state.FireLineBlockedUntil = now + FireLineBlockedTime;

        // Already walking: hold fire and keep going. Failing the operator here would end the plan and stop the walk.
        if (moving)
        {
            state.BulletRecheck = now + BulletRecheck;
            return false;
        }

        // Standing. Fails the gun operator. Sight is fine, so the stand-and-shoot branch would be picked again; the
        // precondition reading FireLineBlockedUntil closes it and the mob moves in instead.
        // Unspecified because it sticks until the operator has seen it, the other statuses are overwritten next tick.
        state.RepositionTried = true;
        comp.Status = CombatStatus.Unspecified;
        comp.ShootAccumulator = 0f;
        return false;
    }

    /// <summary>
    /// C2 (COUPLING-01). One ray with the bullet mask from us to the target. Mobs are skipped: friends are
    /// handled by the friend check and anybody else in the way gets shot, as before.
    /// </summary>
    private bool BulletPathBlocked(EntityUid shooter, EntityUid target, MapId mapId, Vector2 from, Vector2 to)
    {
        var line = to - from;
        var length = line.Length();

        if (length < 0.01f)
            return false;

        var ray = new CollisionRay(from, line / length, (int) CollisionGroup.BulletImpassable);
        var state = (shooter, target, _mobStateQuery, _needsAimQuery);

        foreach (var _ in _physics.IntersectRayWithPredicate(mapId, ray, state, IgnoredByBulletRay, length))
        {
            return true;
        }

        return false;
    }

    private static bool IgnoredByBulletRay(
        EntityUid uid,
        (EntityUid Shooter, EntityUid Target, EntityQuery<MobStateComponent> Mobs, EntityQuery<RequireProjectileTargetComponent> NeedsAim) state)
    {
        if (uid == state.Shooter || uid == state.Target || state.Mobs.HasComponent(uid))
            return true;

        // Bullets fly over these unless they are aimed at them
        return state.NeedsAim.TryGetComponent(uid, out var needsAim) && needsAim.Active;
    }

    /// <summary>
    /// C3 (FLOW-06). A standing shooter walks a short way sideways, away from the friend in its line of fire.
    /// A shooter that is already on the move is left to it.
    /// </summary>
    private void TrySidestep(EntityUid uid, NpcCombatGunStateComponent state, TransformComponent xform, Vector2 from, Vector2 to, Vector2 friendPos)
    {
        var now = _timing.CurTime;

        if (!_allySidestep || state.SidestepCoordinates != null || now < state.NextSidestep || !CanReposition(uid, xform))
            return;

        // A finished move leaves its steering behind until the plan ends, that one is free to take over
        if (_steeringQuery.TryGetComponent(uid, out var steering) && steering.Status != SteeringStatus.InRange)
            return;

        state.NextSidestep = now + SidestepCooldown;

        var line = to - from;
        var length = line.Length();

        if (length < 0.01f)
            return;

        var side = new Vector2(-line.Y, line.X) / length * SidestepDistance;

        // Away from the friend first
        if (Vector2.Dot(friendPos - from, side) > 0f)
            side = -side;

        EntityCoordinates? goal = null;

        for (var i = 0; i < 2; i++)
        {
            var coords = _transform.ToCoordinates(new MapCoordinates(from + side, xform.MapID));

            if (_interaction.InRangeUnobstructed(uid, coords, SidestepDistance + 0.5f))
            {
                goal = coords;
                break;
            }

            side = -side;
        }

        if (goal == null)
            return;

        // A reused steering keeps the range and line-of-sight arrival of the plan's move, which would count a spot
        // this close as reached at once
        steering = _steering.Register(uid, goal.Value, steering);
        steering.Range = SidestepArriveRange;
        steering.ArriveOnLineOfSight = false;
        steering.Status = SteeringStatus.Moving;
        state.SidestepCoordinates = goal;
        state.SidestepEnd = now + SidestepTime;
    }

    /// <summary>
    /// Stops a sidestep. The steering is only removed if it is still ours, a move the plan started since is kept.
    /// </summary>
    private void EndSidestep(EntityUid uid, NpcCombatGunStateComponent state)
    {
        if (state.SidestepCoordinates is not { } coords)
            return;

        state.SidestepCoordinates = null;

        if (_steeringQuery.TryGetComponent(uid, out var steering) && steering.Coordinates.Equals(coords))
            _steering.Unregister(uid, steering);
    }

    private void EndSidestep(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid) || !_gunStateQuery.TryGetComponent(uid, out var state))
            return;

        EndSidestep(uid, state);
    }

    /// <summary>
    /// E3 (FLOW-09). Called with the result of every shot that was actually tried, so never for the fire rate wait.
    /// When shots keep failing the gun operator is failed and the gun is left alone for a while.
    /// </summary>
    private void AfterShotAttempt(EntityUid uid, NPCRangedCombatComponent comp, Entity<GunComponent> gun, bool fired)
    {
        _gunStateQuery.TryGetComponent(uid, out var state);

        if (fired)
        {
            if (state != null)
                state.FailingSince = null;

            return;
        }

        // Stunned, cuffed and the like is not the gun's fault and passes by itself
        if (_shotFailTime <= 0f || !_actionBlocker.CanAttack(uid))
            return;

        var now = _timing.CurTime;
        state ??= EnsureComp<NpcCombatGunStateComponent>(uid);

        // A failed shot still costs the gun its wait, so a slow gun tries again later than the flat gap
        var rate = gun.Comp.FireRateModified;
        var gap = rate > 0f ? MathF.Max(ShotFailGap, 1f / rate + 0.5f) : ShotFailGap;

        if (state.FailingSince == null || (now - state.LastFailedShot).TotalSeconds > gap)
            state.FailingSince = now;

        state.LastFailedShot = now;

        if ((now - state.FailingSince.Value).TotalSeconds < _shotFailTime)
            return;

        state.FailingSince = null;
        state.JammedUntil = now + TimeSpan.FromSeconds(_shotFailBackoff);
        comp.Status = CombatStatus.Unspecified;
        comp.ShootAccumulator = 0f;
    }
}
