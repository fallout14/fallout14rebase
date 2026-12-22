// #Cythisiax Added - checks the hits players report for their own bullets. Replaces the old fork's prediction, which
// guessed how far back to look from the player's ping. Here the shooter says which server tick they were looking at.
using System.Numerics;
using Content.Server.Movement.Components;
using Content.Server.Movement.Systems;
using Content.Shared._ft14.CCVar;
using Content.Shared._ft14.Projectiles;
using Content.Shared._ft14.Weapons.Ranged.Prediction;
using Content.Shared.Projectiles;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._ft14.Weapons.Ranged.Prediction;

/// <summary>
/// The server's bullet stays in charge. A reported hit only counts while that bullet is still flying, once it has
/// flown far enough to be there, and only if its path crosses where the target was when the shooter saw it.
/// An accepted hit moves the bullet onto the target and lets the normal hit code do the rest, so armour, reflecting,
/// explosives and everything else work the same as for any other bullet.
/// </summary>
public sealed partial class PredictedBulletSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ProjectileSweepSystem _sweep = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    // how long a report may wait for the server's bullet to catch up
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(0.35);

    // how far past the target the server's bullet may already be, in seconds of flight
    private const float MaxLateSeconds = 0.35f;

    // slack on top of the player's ping for how old their view may be
    private const float ViewSlackMs = 250f;

    private readonly Dictionary<(NetUserId User, GameTick Tick, int Index), EntityUid> _bullets = new();
    private readonly List<EntityUid> _claimed = new();

    private float _margin;
    private bool _logHits;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<PredictedBulletHitEvent>(OnHitReported);
        SubscribeLocalEvent<PredictedBulletComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PredictedBulletComponent, ProjectileHitEvent>(OnHit);

        Subs.CVar(_config, PerformanceCVars.GunPredictionAabbEnlargement, v => _margin = v, true);
        Subs.CVar(_config, PerformanceCVars.GunPredictionLogHits, v => _logHits = v, true);
    }

    /// <summary>
    /// Called by the gun code right after a player's bullet is given its speed.
    /// </summary>
    public void Register(EntityUid uid, EntityUid shooter, ICommonSession session, GameTick tick, int index, MapCoordinates origin)
    {
        var velocity = _physics.GetMapLinearVelocity(uid);
        var speed = velocity.Length();
        if (speed <= 0.1f)
            return;

        var bullet = EnsureComp<PredictedBulletComponent>(uid);
        bullet.Shooter = shooter;
        bullet.Tick = tick;
        bullet.Index = index;
        bullet.User = session.UserId;
        bullet.Origin = origin;
        bullet.Direction = velocity / speed;
        bullet.Speed = speed;
        bullet.Struck.Clear();
        bullet.Claim = null;
        Dirty(uid, bullet);

        _bullets[(session.UserId, tick, index)] = uid;
    }

    private void OnShutdown(Entity<PredictedBulletComponent> ent, ref ComponentShutdown args)
    {
        var key = (ent.Comp.User, ent.Comp.Tick, ent.Comp.Index);
        if (_bullets.TryGetValue(key, out var uid) && uid == ent.Owner)
            _bullets.Remove(key);
    }

    private void OnHit(Entity<PredictedBulletComponent> ent, ref ProjectileHitEvent args)
    {
        ent.Comp.Struck.Add(args.Target);
    }

    private void OnHitReported(PredictedBulletHitEvent ev, EntitySessionEventArgs args)
    {
        if (!_bullets.TryGetValue((args.SenderSession.UserId, ev.Tick, ev.Index), out var uid) ||
            !TryComp<PredictedBulletComponent>(uid, out var bullet) ||
            bullet.Claim != null ||
            !TryGetEntity(ev.Target, out var target))
        {
            return;
        }

        // Never look back further than this player's connection could explain, or than positions are kept for.
        var age = ev.SeenTick >= _timing.CurTick
            ? TimeSpan.Zero
            : _timing.TickPeriod * (_timing.CurTick.Value - ev.SeenTick.Value);
        var limit = TimeSpan.FromMilliseconds(Math.Max(0, (int) args.SenderSession.Ping) + ViewSlackMs);
        if (limit > LagCompensationSystem.BufferTime)
            limit = LagCompensationSystem.BufferTime;
        if (age > limit)
            age = limit;

        bullet.Claim = new PredictedBulletClaim(target.Value, _timing.CurTime - age, _timing.CurTime + MaxWait);
        _claimed.Add(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        for (var i = _claimed.Count - 1; i >= 0; i--)
        {
            if (CheckClaim(_claimed[i], frameTime))
                _claimed.RemoveAt(i);
        }
    }

    /// <summary>
    /// Checks one reported hit. Returns true once it's settled either way, false while the bullet isn't there yet.
    /// </summary>
    private bool CheckClaim(EntityUid uid, float frameTime)
    {
        if (TerminatingOrDeleted(uid) ||
            !TryComp<PredictedBulletComponent>(uid, out var bullet) ||
            bullet.Claim is not { } claim ||
            !TryComp<ProjectileComponent>(uid, out var projectile) ||
            !TryComp<PhysicsComponent>(uid, out var body) ||
            !TryComp<FixturesComponent>(uid, out var fixtures))
        {
            return true;
        }

        var xform = Transform(uid);

        // Spent, bounced off someone, or gone to another map.
        if (projectile.ProjectileSpent ||
            projectile.Shooter != bullet.Shooter ||
            xform.MapID != bullet.Origin.MapId ||
            bullet.Struck.Contains(claim.Target) ||
            !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var ourFixture))
        {
            return true;
        }

        if (!_sweep.CanSweepHit((uid, projectile, body, fixtures, xform), ourFixture, claim.Target, out var targetXform) ||
            targetXform.MapID != bullet.Origin.MapId)
        {
            return Settle(uid, claim, false, "the bullet can't hit that");
        }

        if (GetSeenBounds(claim, targetXform, ourFixture, bullet.Origin.MapId) is not { } bounds ||
            PredictedBulletMath.DistanceToBox(bullet.Origin.Position, bullet.Direction, bounds) is not { } distance)
        {
            return Settle(uid, claim, false, "the path misses where it was");
        }

        var travelled = Vector2.Dot(_transform.GetWorldPosition(xform) - bullet.Origin.Position, bullet.Direction);

        // Too early. Waiting for the bullet to fly there means it still stops at anything in its way first.
        if (distance > travelled + bullet.Speed * frameTime)
            return _timing.CurTime >= claim.Expires && Settle(uid, claim, false, "the bullet never got there");

        if (travelled - distance > bullet.Speed * MaxLateSeconds + 1f)
            return Settle(uid, claim, false, "the bullet was long past it");

        // Going back would send it through whatever it already went through a second time.
        if (bullet.Struck.Count > 0 && travelled > distance)
            return Settle(uid, claim, false, "the bullet already went through something");

        // The jump must not carry it past a wall, whether that's one it was about to hit or one the target got behind.
        var current = _transform.GetWorldPosition(xform);
        var targetPosition = _transform.GetWorldPosition(targetXform);
        var ent = new Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent>(
            uid, projectile, body, fixtures, xform);
        if (IsWallBetween(ent, ourFixture, claim.Target, current, bullet.Origin.Position + bullet.Direction * distance) ||
            IsWallBetween(ent, ourFixture, claim.Target, current, targetPosition))
        {
            return Settle(uid, claim, false, "there's a wall in the way");
        }

        _transform.SetWorldPosition(uid, targetPosition);
        _sweep.MarkSweepStart(uid); // the jump isn't flight, so the line check has to start over from here
        return Settle(uid, claim, true, "accepted");
    }

    /// <summary>
    /// Whether something that can't move, and that this bullet would hit, stands between two points.
    /// </summary>
    private bool IsWallBetween(
        Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent> ent,
        Fixture ourFixture,
        EntityUid target,
        Vector2 from,
        Vector2 to)
    {
        var delta = to - from;
        var length = delta.Length();
        if (length < 0.05f)
            return false;

        var ray = new CollisionRay(from, delta / length, ourFixture.CollisionMask);
        var results = _physics.IntersectRayWithPredicate(ent.Comp4.MapID,
            ray,
            target,
            static (other, ignored) => other == ignored,
            length,
            false);

        foreach (var result in results)
        {
            if (TryComp<PhysicsComponent>(result.HitEntity, out var body) &&
                body.BodyType == BodyType.Static &&
                _sweep.CanSweepHit(ent, ourFixture, result.HitEntity, out _))
            {
                return true;
            }
        }

        return false;
    }

    private bool Settle(EntityUid uid, PredictedBulletClaim claim, bool accepted, string reason)
    {
        if (_logHits)
            Log.Info($"Reported hit by {ToPrettyString(uid)} on {ToPrettyString(claim.Target)} {(accepted ? "counted" : "refused")}: {reason}");

        return true;
    }

    /// <summary>
    /// The box around the target where the shooter saw it, a little bigger to make up for rounding.
    /// </summary>
    private Box2? GetSeenBounds(PredictedBulletClaim claim, TransformComponent targetXform, Fixture ourFixture, MapId mapId)
    {
        if (!TryComp<FixturesComponent>(claim.Target, out var fixtures))
            return null;

        var position = _transform.GetWorldPosition(targetXform);
        if (TryComp<LagCompensationComponent>(claim.Target, out var lag) &&
            FindSeenPosition(lag, claim.SeenTime) is { } seen)
        {
            if (seen.MapId != mapId)
                return null;

            position = seen.Position;
        }

        var transform = new Robust.Shared.Physics.Transform(position, _transform.GetWorldRotation(targetXform));
        Box2? bounds = null;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard || (ourFixture.CollisionMask & fixture.CollisionLayer) == 0)
                continue;

            for (var i = 0; i < fixture.Shape.ChildCount; i++)
            {
                var box = fixture.Shape.ComputeAABB(transform, i);
                bounds = bounds?.Union(box) ?? box;
            }
        }

        return bounds?.Enlarged(_margin);
    }

    /// <summary>
    /// The last place it moved to by that time. Positions are only saved on moving, so nothing older means it had
    /// been standing still until the oldest one, which is one step away from where it stood.
    /// </summary>
    private MapCoordinates? FindSeenPosition(LagCompensationComponent lag, TimeSpan time)
    {
        EntityCoordinates? found = null;
        var cutoff = time + _timing.TickPeriod / 2;
        foreach (var (moved, coordinates, _) in lag.Positions)
        {
            if (found != null && moved > cutoff)
                break;

            found = coordinates;
            if (moved > cutoff)
                break;
        }

        if (found is not { } position || !position.IsValid(EntityManager))
            return null;

        return _transform.ToMapCoordinates(position);
    }
}
