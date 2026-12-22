// #Cythisiax Added - the bullet line check. Physics only notices a hit if a bullet happens to overlap something at
// the end of a physics step. A fast bullet can jump right past a person between two steps. This draws a line from
// where the bullet was last tick to where it is now. If that line crosses something the bullet could hit, the
// bullet gets moved onto that thing, and the normal hit code takes it from there on the next physics step.
// Ported from the fork's SharedProjectileSystem.Sweep.cs as its own system so no Wizden file needs a partial.
using System.Numerics;
using Content.Shared._ft14.CCVar;
using Content.Shared.Projectiles;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Shared._ft14.Projectiles;

public sealed partial class ProjectileSweepSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>
    /// Whether the line check is switched on. Follows misfits.projectile_sweep.
    /// </summary>
    public bool SweepEnabled { get; private set; }

    // lines shorter than this aren't worth checking
    private const float SweepMinLength = 0.05f;

    // if a bullet moved more than this many ticks' worth in one go it was moved some other way, so start over
    private const float SweepTeleportTicks = 3f;

    // a remembered spot older than this many ticks is stale, like an arrow picked up and thrown again
    private const int SweepStaleTicks = 2;

    // bullets collected before checking, since a hit can delete one mid loop
    private readonly List<Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent>> _sweepBuffer = new();

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_config, PerformanceCVars.ProjectileSweep, v => SweepEnabled = v, true);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Only the server checks. The client never sweeps.
        if (!SweepEnabled || !_net.IsServer)
            return;

        _sweepBuffer.Clear();
        var query = EntityQueryEnumerator<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var projectile, out var body, out var fixtures, out var xform))
        {
            // Stopped bullets, spent ones and arrows stuck in things have nothing to check.
            if (projectile.ProjectileSpent || body.LinearVelocity == Vector2.Zero)
                continue;

            _sweepBuffer.Add((uid, projectile, body, fixtures, xform));
        }

        foreach (var ent in _sweepBuffer)
        {
            if (TerminatingOrDeleted(ent) || ent.Comp1.ProjectileSpent)
                continue;

            // A crossed target means the bullet got moved onto it. The normal hit code deals the damage next physics step.
            TrySweepProjectile(ent);
        }

        _sweepBuffer.Clear();
    }

    /// <summary>
    /// Called by the gun code right after a bullet is placed at the muzzle and given its speed,
    /// so the very first line starts where the bullet really left the gun.
    /// </summary>
    public void MarkSweepStart(EntityUid uid)
    {
        if (!SweepEnabled || !_net.IsServer || !TryComp(uid, out TransformComponent? xform))
            return;

        var sweep = EnsureComp<ProjectileSweepComponent>(uid);
        Remember(sweep, _transform.GetWorldPosition(xform), xform.MapID);
    }

    /// <summary>
    /// Runs the line check for one bullet. Returns true if the line from last tick to now crossed something the
    /// bullet could hit, in which case the bullet has been moved onto it. Never deals damage itself.
    /// </summary>
    public bool TrySweepProjectile(Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent> ent)
    {
        var (uid, projectile, body, fixtures, xform) = ent;
        var mapId = xform.MapID;
        var current = _transform.GetWorldPosition(xform);

        // Same rules the normal hit code uses. A spent or stopped bullet forgets where it was.
        if (projectile.ProjectileSpent
            || projectile is { Weapon: null, OnlyCollideWhenShot: true }
            || !body.CanCollide
            || mapId == MapId.Nullspace
            || !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var ourFixture))
        {
            if (TryComp<ProjectileSweepComponent>(uid, out var spent))
                spent.LastPosition = null;
            return false;
        }

        var sweep = EnsureComp<ProjectileSweepComponent>(uid);

        // Nothing remembered, a different map, or an old spot means there's no fair line to draw this time.
        if (sweep.LastPosition is not { } start
            || sweep.LastMap != mapId
            || _timing.CurTick < sweep.LastTick
            || _timing.CurTick.Value - sweep.LastTick.Value > SweepStaleTicks)
        {
            Remember(sweep, current, mapId);
            return false;
        }

        var delta = current - start;
        var length = delta.Length();
        if (length < SweepMinLength)
        {
            Remember(sweep, current, mapId);
            return false;
        }

        // Moved way too far for its speed, so it was teleported or moved by something else. Don't draw a line across.
        var maxStep = body.LinearVelocity.Length() * (float) _timing.TickPeriod.TotalSeconds * SweepTeleportTicks + 1f;
        if (length > maxStep)
        {
            Remember(sweep, current, mapId);
            return false;
        }

        var direction = delta / length;
        var ray = new CollisionRay(start, direction, ourFixture.CollisionMask);
        var results = _physics.IntersectRayWithPredicate(mapId,
            ray,
            uid,
            static (other, self) => other == self,
            length,
            false);

        // Results come back nearest first. Take the first thing the bullet is allowed to hit.
        var lastNudged = sweep.LastNudged;
        sweep.LastNudged = null;
        EntityUid? target = null;
        var targetDistance = 0f;
        TransformComponent? targetXform = null;
        var nextDistance = length;
        foreach (var result in results)
        {
            // Already moved onto this one and physics called it a miss, so let the bullet carry on past it.
            if (result.HitEntity == lastNudged)
                continue;

            if (!CanSweepHit(ent, ourFixture, result.HitEntity, out var otherXform))
                continue;

            if (target == null)
            {
                target = result.HitEntity;
                targetDistance = result.Distance;
                targetXform = otherXform;
                continue;
            }

            // The next thing along the path, like a wall right behind the target. The bullet must stop short of it.
            nextDistance = result.Distance;
            break;
        }

        if (target == null || targetXform == null)
        {
            Remember(sweep, current, mapId);
            return false;
        }

        // Put the bullet at the spot on its path closest to the middle of what it crossed. That's the deepest
        // it would have gone in, so if the real shapes touch at all, physics will see the hit. It never goes as far
        // as the next thing on the path, so a target standing just behind a thin wall can't be hit through it.
        var targetCentre = _transform.GetWorldPosition(targetXform);
        var limit = MathF.Max(targetDistance, MathF.Min(length, nextDistance - SweepMinLength));
        var along = Math.Clamp(Vector2.Dot(targetCentre - start, direction), targetDistance, limit);
        sweep.LastNudged = target;

        // Already as deep as it can get, so there's nothing to move. Physics sees it where it is.
        if (along >= length)
        {
            Remember(sweep, current, mapId);
            return true;
        }

        var nudge = start + direction * along;
        _transform.SetWorldPosition(uid, nudge);
        Remember(sweep, nudge, mapId);
        return true;
    }

    private void Remember(ProjectileSweepComponent sweep, Vector2 position, MapId mapId)
    {
        sweep.LastPosition = position;
        sweep.LastMap = mapId;
        sweep.LastTick = _timing.CurTick;
    }

    /// <summary>
    /// Checks so the bullet only gets moved onto things it could really hit. Physics checks again once it's there.
    /// </summary>
    public bool CanSweepHit(
        Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent> ent,
        Fixture ourFixture,
        EntityUid other,
        out TransformComponent otherXform)
    {
        var (uid, _, body, _, xform) = ent;
        otherXform = default!;

        if (other == uid
            || TerminatingOrDeleted(other)
            || !TryComp(other, out TransformComponent? foundXform)
            || !TryComp<PhysicsComponent>(other, out var otherBody)
            || !otherBody.CanCollide
            || !TryComp<FixturesComponent>(other, out var otherFixtures))
        {
            return false;
        }

        otherXform = foundXform;

        // Same as the engine, two things that can't move never collide, and a bullet never hits what it sits on.
        if ((body.BodyType & (BodyType.Kinematic | BodyType.Static)) != 0
            && (otherBody.BodyType & (BodyType.Kinematic | BodyType.Static)) != 0)
        {
            return false;
        }

        if (other == xform.ParentUid || uid == otherXform.ParentUid)
            return false;

        // The normal hit code only counts hard fixtures that the bullet's fixture can touch.
        Fixture? otherFixture = null;
        foreach (var fixture in otherFixtures.Fixtures.Values)
        {
            if (!fixture.Hard || (ourFixture.CollisionMask & fixture.CollisionLayer) == 0)
                continue;

            otherFixture = fixture;
            break;
        }

        if (otherFixture == null)
            return false;

        // Let every system that can block a collision have its say, both ways round, like the engine does. That
        // covers the shooter rules (Wizden's projectile PreventCollide handles the shooter grace window), vertibirds,
        // the lag check on predicted shots, people lying down and riders.
        var prevent = new PreventCollideEvent(uid, other, body, otherBody, ourFixture, otherFixture);
        RaiseLocalEvent(uid, ref prevent);
        if (prevent.Cancelled)
            return false;

        prevent = new PreventCollideEvent(other, uid, otherBody, body, otherFixture, ourFixture);
        RaiseLocalEvent(other, ref prevent);
        return !prevent.Cancelled;
    }
}
