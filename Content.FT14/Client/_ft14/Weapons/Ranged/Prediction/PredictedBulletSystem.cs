// #Cythisiax Added - your own bullets show up the moment you fire instead of after a round trip to the server.
// Replaces the old fork's version, which ran fake bullets through physics. These follow a straight line that is worked
// out each tick, so replayed ticks can't move them twice and fast ones can't skip past anyone.
using System.Numerics;
using Content.Client.Weapons.Ranged.Systems;
using Content.Shared._ft14.Projectiles;
using Content.Shared._ft14.Weapons.Ranged.Prediction;
using Content.Shared.Friction;
using Content.Shared.Projectiles;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Client.Timing;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._ft14.Weapons.Ranged.Prediction;

public sealed partial class PredictedBulletSystem : EntitySystem
{
    [Dependency] private IClientGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private FixtureSystem _fixtures = default!;
    [Dependency] private ProjectileSweepSystem _sweep = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedProjectileSystem _projectile = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    // how long to remember a shot after firing it. Longer than any bullet lives.
    private static readonly TimeSpan TrackTime = TimeSpan.FromSeconds(15);

    // how far the server's bullet has to outfly ours before it's shown again
    private const float RevealDistance = 1.5f;

    /// <summary>
    /// Bullets that don't just fly straight, or that are real items, are left to the server.
    /// </summary>
    private static readonly string[] UnsupportedComponents =
    [
        "ChasingWalk",
        "EmbeddableProjectile",
        "FlameStreamParticle",
        "GrapplingProjectile",
        "Item",
        "LandAtCursor",
        "RepeatingTrigger",
        "TimerTrigger",
        "TriggerOnSpawn",
    ];

    private readonly List<Bullet> _bullets = new();
    private readonly Dictionary<(GameTick Tick, int Index), Bullet> _tracked = new();
    private readonly Queue<Bullet> _trackedOrder = new();
    private readonly Dictionary<EntityUid, (Bullet Bullet, bool Lit)> _hidden = new();
    private readonly List<EntityUid> _reveal = new();

    /// <summary>
    /// A bullet this client drew.
    /// </summary>
    private sealed class Bullet
    {
        public EntityUid Uid;
        public GameTick Tick;
        public int Index;
        public TimeSpan Fired;
        public MapCoordinates Origin;
        public Vector2 Direction;
        public float Speed;

        /// <summary>How far it has flown as of this tick.</summary>
        public float Travelled;

        /// <summary>How far along it's drawn, catching up to the above between ticks.</summary>
        public float Shown;

        /// <summary>How far it got, once it hit something or ran out of time.</summary>
        public float? End;
    }

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;
        UpdatesAfter.Add(typeof(GunSystem)); // so a point blank shot hits on the tick it's fired

        SubscribeLocalEvent<PredictedBulletComponent, AfterAutoHandleStateEvent>(OnServerBullet);
        SubscribeLocalEvent<PredictedBulletComponent, ComponentShutdown>(OnServerBulletShutdown);
    }

    /// <summary>
    /// Draws a bullet flying off. Returns nothing if this kind is better left to the server.
    /// </summary>
    public EntityUid? TryAddBullet(EntityPrototype proto,
        GameTick tick,
        int index,
        MapCoordinates origin,
        Vector2 direction,
        Vector2 gunVelocity,
        float speed,
        EntityUid gun,
        EntityUid shooter)
    {
        var velocity = gunVelocity + direction.Normalized() * speed;
        var totalSpeed = velocity.Length();
        if (totalSpeed <= 0.1f || !IsSupported(proto))
            return null;

        var uid = Spawn(proto.ID, origin);
        var projectile = EnsureComp<ProjectileComponent>(uid);
        projectile.Weapon = gun;
        _projectile.SetShooter(uid, projectile, shooter);
        _transform.SetWorldRotationNoLerp(uid, direction.ToWorldAngle() + projectile.Angle);
        _physics.SetCanCollide(uid, false); // it finds its own hits

        var shotEvent = new ProjectileShotEvent();
        RaiseLocalEvent(uid, ref shotEvent);

        var bullet = new Bullet
        {
            Uid = uid,
            Tick = tick,
            Index = index,
            Fired = _timing.RealTime,
            Origin = origin,
            Direction = velocity / totalSpeed,
            Speed = totalSpeed,
        };

        _bullets.Add(bullet);
        _tracked[(tick, index)] = bullet;
        _trackedOrder.Enqueue(bullet);
        return uid;
    }

    private bool IsSupported(EntityPrototype proto)
    {
        // Without this the air slows a bullet down, and a straight sum would run ahead of it.
        if (!proto.TryComp<TileFrictionModifierComponent>(out var friction, Factory) || friction.Modifier != 0f)
            return false;

        if (!proto.TryComp<ProjectileComponent>(out var projectile, Factory) || !projectile.DeleteOnCollide)
            return false;

        foreach (var name in UnsupportedComponents)
        {
            if (proto.Components.ContainsKey(name))
                return false;
        }

        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        foreach (var bullet in _bullets)
        {
            if (bullet.End == null)
                Step(bullet, frameTime);
        }

        while (_trackedOrder.TryPeek(out var oldest) && _timing.RealTime - oldest.Fired > TrackTime)
        {
            _trackedOrder.Dequeue();
            if (_tracked.TryGetValue((oldest.Tick, oldest.Index), out var tracked) && tracked == oldest)
                _tracked.Remove((oldest.Tick, oldest.Index));
        }
    }

    /// <summary>
    /// Flies one bullet a tick further and checks everything it crossed on the way.
    /// </summary>
    private void Step(Bullet bullet, float frameTime)
    {
        if (TerminatingOrDeleted(bullet.Uid) ||
            !TryComp<ProjectileComponent>(bullet.Uid, out var projectile) ||
            !TryComp<PhysicsComponent>(bullet.Uid, out var body) ||
            !TryComp<FixturesComponent>(bullet.Uid, out var fixtures) ||
            !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var fixture))
        {
            bullet.End = bullet.Travelled;
            return;
        }

        var ent = new Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent>(
            bullet.Uid, projectile, body, fixtures, Transform(bullet.Uid));
        var start = bullet.Origin.Position + bullet.Direction * bullet.Travelled;
        var length = bullet.Speed * frameTime;

        // A line doesn't notice what it starts inside of, and point blank the barrel can be inside someone.
        if (bullet.Travelled == 0f && FindOverlap(ent, fixture, bullet.Origin) is { } inside)
        {
            Hit(bullet, inside, 0f);
            return;
        }

        var ray = new CollisionRay(start, bullet.Direction, fixture.CollisionMask);
        var results = _physics.IntersectRayWithPredicate(bullet.Origin.MapId,
            ray,
            bullet.Uid,
            static (other, self) => other == self,
            length,
            false);

        foreach (var result in results)
        {
            if (!_sweep.CanSweepHit(ent, fixture, result.HitEntity, out _))
                continue;

            Hit(bullet, result.HitEntity, bullet.Travelled + result.Distance);
            return;
        }

        bullet.Travelled += length;
    }

    private EntityUid? FindOverlap(
        Entity<ProjectileComponent, PhysicsComponent, FixturesComponent, TransformComponent> ent,
        Robust.Shared.Physics.Dynamics.Fixture fixture,
        MapCoordinates point)
    {
        foreach (var other in _lookup.GetEntitiesIntersecting(point))
        {
            if (!_sweep.CanSweepHit(ent, fixture, other, out var otherXform) ||
                !TryComp<FixturesComponent>(other, out var otherFixtures))
            {
                continue;
            }

            var transform = _physics.GetPhysicsTransform(other, otherXform);
            foreach (var otherFixture in otherFixtures.Fixtures.Values)
            {
                if (otherFixture.Hard &&
                    (fixture.CollisionMask & otherFixture.CollisionLayer) != 0 &&
                    _fixtures.TestPoint(otherFixture.Shape, transform, point.Position))
                {
                    return other;
                }
            }
        }

        return null;
    }

    private void Hit(Bullet bullet, EntityUid target, float distance)
    {
        bullet.Travelled = distance;
        bullet.End = distance;

        // Walls and such are in the same place for everyone, so only things that move are worth reporting.
        if (IsClientSide(target) ||
            !TryComp<PhysicsComponent>(target, out var body) ||
            (body.BodyType & (BodyType.Dynamic | BodyType.KinematicController)) == 0)
        {
            return;
        }

        // Sent the same way as the shot itself. A plain network event from the same tick would be handled before the
        // shot, and a point blank hit would be thrown away because the server's bullet didn't exist yet.
        RaisePredictiveEvent(new PredictedBulletHitEvent
        {
            Tick = bullet.Tick,
            Index = bullet.Index,
            Target = GetNetEntity(target),
            SeenTick = _timing.LastRealTick,
        });
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        for (var i = _bullets.Count - 1; i >= 0; i--)
        {
            var bullet = _bullets[i];
            if (TerminatingOrDeleted(bullet.Uid))
            {
                bullet.End ??= bullet.Travelled;
                _bullets.RemoveAt(i);
                continue;
            }

            bullet.Shown = MathF.Min(bullet.Shown + bullet.Speed * frameTime, bullet.Travelled);

            if (bullet.End is { } end && bullet.Shown >= end)
            {
                QueueDel(bullet.Uid);
                _bullets.RemoveAt(i);
                continue;
            }

            var xform = Transform(bullet.Uid);
            if (!xform.ParentUid.IsValid())
                continue;

            var world = bullet.Origin.Position + bullet.Direction * bullet.Shown;
            _transform.SetLocalPositionNoLerp(bullet.Uid,
                Vector2.Transform(world, _transform.GetInvWorldMatrix(xform.ParentUid)),
                xform);
        }

        RevealBullets();
    }

    /// <summary>
    /// Hides the server's copy of a bullet we already drew.
    /// </summary>
    private void OnServerBullet(Entity<PredictedBulletComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (_hidden.ContainsKey(ent) ||
            ent.Comp.Shooter == null ||
            ent.Comp.Shooter != _player.LocalEntity ||
            !_tracked.TryGetValue((ent.Comp.Tick, ent.Comp.Index), out var bullet) ||
            ShouldReveal(ent, bullet) ||
            !TryComp<SpriteComponent>(ent, out var sprite) ||
            !sprite.Visible)
        {
            return;
        }

        _sprite.SetVisible((ent.Owner, sprite), false);

        var lit = _lights.TryGetLight(ent, out var light) && light.Enabled;
        if (lit)
            _lights.SetEnabled(ent, false, light);

        _hidden[ent] = (bullet, lit);
    }

    private void OnServerBulletShutdown(Entity<PredictedBulletComponent> ent, ref ComponentShutdown args)
    {
        _hidden.Remove(ent);
    }

    /// <summary>
    /// Shows the server's bullets again where they went somewhere ours didn't.
    /// </summary>
    private void RevealBullets()
    {
        _reveal.Clear();
        foreach (var (uid, (bullet, _)) in _hidden)
        {
            if (TerminatingOrDeleted(uid) || ShouldReveal(uid, bullet))
                _reveal.Add(uid);
        }

        foreach (var uid in _reveal)
        {
            if (!_hidden.Remove(uid, out var hidden) || TerminatingOrDeleted(uid))
                continue;

            if (TryComp<SpriteComponent>(uid, out var sprite))
                _sprite.SetVisible((uid, sprite), true);

            if (hidden.Lit)
                _lights.SetEnabled(uid, true);
        }
    }

    /// <summary>
    /// True if someone reflected it, or it flew on past where ours stopped because it missed or went through.
    /// </summary>
    private bool ShouldReveal(EntityUid uid, Bullet bullet)
    {
        if (TryComp<ProjectileComponent>(uid, out var projectile) && projectile.Shooter != _player.LocalEntity)
            return true;

        if (bullet.End is not { } end)
            return false;

        var position = _transform.GetWorldPosition(uid);
        return Vector2.Dot(position - bullet.Origin.Position, bullet.Direction) > end + RevealDistance;
    }
}
