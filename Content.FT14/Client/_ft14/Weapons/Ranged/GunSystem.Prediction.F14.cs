// #Cythisiax Added - works out the same volley the server is about to fire and draws it right away
using System.Numerics;
using Content.Client._ft14.Weapons.Ranged.Prediction;
using Content.Shared._ft14.Weapons;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Hitscan.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] private PredictedBulletSystem _predictedBullets = default!;
    [Dependency] private HitscanBasicRaycastSystem _hitscanRaycast = default!;

    /// <summary>
    /// One trigger pull. Follows the same steps as Shoot in the server's GunSystem, keep the two the same.
    /// </summary>
    private struct BulletVolley
    {
        public bool Draw;
        public GameTick Tick;
        public EntityUid User;
        public MapCoordinates From;
        public Vector2 Direction;
        public Angle AimAngle;
        public Vector2 GunVelocity;
        public int Index;
    }

    private BulletVolley StartVolley(Entity<GunComponent> gun, EntityCoordinates fromCoordinates, EntityCoordinates toCoordinates, EntityUid? user)
    {
        var from = TransformSystem.ToMapCoordinates(fromCoordinates);
        var aim = TransformSystem.ToMapCoordinates(toCoordinates).Position - from.Position;
        var aimAngle = aim.ToAngle();

        // Runs on replayed ticks too, so the recoil adds up from what the server last sent.
        var angle = GetRecoilAngle(Timing.CurTime, gun, aimAngle);
        angle += GetMotorbikeSpread(user, gun);

        if (!Timing.IsFirstTimePredicted ||
            RequestedShotTick is not { } tick ||
            user == null ||
            user != _player.LocalEntity ||
            from.MapId == MapId.Nullspace ||
            aim == Vector2.Zero)
        {
            return default;
        }

        var ground = Maps.TryFindGridAt(from, out var gridUid, out _)
            ? TransformSystem.WithEntityId(fromCoordinates, gridUid)
            : new EntityCoordinates(Maps.GetMapOrInvalid(from.MapId), from.Position);

        return new BulletVolley
        {
            Draw = true,
            Tick = tick,
            User = user.Value,
            From = from,
            Direction = angle.ToVec(),
            AimAngle = aimAngle,
            GunVelocity = Physics.GetMapLinearVelocity(ground),
        };
    }

    private void DrawBeams(BulletVolley volley, Entity<GunComponent> gun, EntityUid? ammo, EntityCoordinates fromCoordinates)
    {
        if (!volley.Draw || ammo is not { } hitscan || !TryComp<HitscanBasicRaycastComponent>(hitscan, out var raycast))
            return;

        var trace = new HitscanTraceEvent
        {
            FromCoordinates = fromCoordinates,
            ShotDirection = volley.Direction,
            Gun = gun,
            Shooter = volley.User,
            Target = gun.Comp.Target,
        };

        if (!TryComp<HitscanSpreadComponent>(gun, out var spread) || spread.Count <= 1)
        {
            DrawBeam((hitscan, raycast), trace);
            return;
        }

        var shotAngle = volley.Direction.ToAngle();
        foreach (var angle in LinearSpread(shotAngle - spread.Spread / 2, shotAngle + spread.Spread / 2, spread.Count))
        {
            trace.ShotDirection = angle.ToVec();
            DrawBeam((hitscan, raycast), trace);
        }
    }

    private void DrawBeam(Entity<HitscanBasicRaycastComponent> hitscan, HitscanTraceEvent trace)
    {
        if (_hitscanRaycast.GetBeam(hitscan, trace) is { } beam)
            OnHitscan(beam);
    }

    private void DrawBullets(ref BulletVolley volley, Entity<GunComponent> gun, EntProtoId? bullet)
    {
        if (!volley.Draw)
            return;

        if (bullet == null || !_protoManager.TryIndex(bullet.Value, out var proto))
        {
            volley.Index++;
            return;
        }

        if (!proto.TryComp<ProjectileSpreadComponent>(out var spread, Factory) || spread.Count <= 1)
        {
            DrawBullet(ref volley, gun, proto, volley.Direction);
            return;
        }

        var spreadEvent = new GunGetAmmoSpreadEvent(spread.Spread);
        RaiseLocalEvent(gun, ref spreadEvent);

        var angles = LinearSpread(volley.AimAngle - spreadEvent.Spread / 2,
            volley.AimAngle + spreadEvent.Spread / 2,
            spread.Count);

        DrawBullet(ref volley, gun, proto, angles[0].ToVec());

        _protoManager.TryIndex(spread.Proto, out var pellet);
        for (var i = 1; i < spread.Count; i++)
        {
            if (pellet == null)
                volley.Index++;
            else
                DrawBullet(ref volley, gun, pellet, angles[i].ToVec());
        }
    }

    private void DrawBullet(ref BulletVolley volley, Entity<GunComponent> gun, EntityPrototype proto, Vector2 direction)
    {
        // Counts even if nothing gets drawn, so the ones after it still match the server's.
        var index = volley.Index++;

        if (_predictedBullets.TryAddBullet(proto,
                volley.Tick,
                index,
                volley.From,
                direction,
                volley.GunVelocity,
                gun.Comp.ProjectileSpeedModified,
                gun,
                volley.User) is not { } uid)
        {
            return;
        }

        // Aiming right at someone lying down is what lets a bullet hit them.
        if (gun.Comp.Target is { } target && !TerminatingOrDeleted(target))
            EnsureComp<TargetedProjectileComponent>(uid).Target = target;
    }
}
