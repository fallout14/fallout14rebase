// #Cythisiax Added - lets the shooter's game work out the very same shot the server will fire
using Content.Shared._ft14.CCVar;
using Content.Shared._ft14.Special;
using Content.Shared._ft14.Vehicles;
using Content.Shared._ft14.Weapons.Ranged.Prediction;
using Content.Shared.Buckle.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Configuration;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    [Dependency] private IConfigurationManager _predictionConfig = default!;
    [Dependency] private SharedSpecialSystem _special = default!;

    // different rolls made for the same shot
    private const int RecoilSalt = 1;
    private const int RidingSalt = 2;

    /// <summary>
    /// Speed below which riding doesn't hurt aim.
    /// </summary>
    private const float SteadyRidingSpeed = 1f;

    /// <summary>
    /// Radians of extra spread for every tile per second above that.
    /// </summary>
    private const float RidingSpreadPerSpeed = 0.04f;

    /// <summary>
    /// Whether players draw their own bullets right away. Follows ft14.gun_prediction.
    /// </summary>
    protected bool BulletPrediction { get; private set; }

    /// <summary>
    /// The tick of the trigger pull being handled right now. Null for every other kind of shot, like turrets and NPCs.
    /// </summary>
    protected GameTick? RequestedShotTick { get; private set; }

    /// <summary>
    /// Who pulled that trigger.
    /// </summary>
    protected ICommonSession? RequestedShotSession { get; private set; }

    private void InitializeBulletPrediction()
    {
        Subs.CVar(_predictionConfig, PerformanceCVars.GunPrediction, v => BulletPrediction = v, true);
    }

    /// <summary>
    /// Whether to believe the tick a shooter says they fired on. Only the server has reason to doubt it.
    /// </summary>
    protected virtual bool IsShotTickValid(ICommonSession session, GameTick tick)
    {
        return true;
    }

    /// <summary>
    /// Fires a shot a player asked for, remembering which one it is while it's handled.
    /// </summary>
    private void AttemptRequestedShot(EntityUid user, Entity<GunComponent> gun, GameTick tick, ICommonSession session)
    {
        if (BulletPrediction && IsShotTickValid(session, tick))
        {
            RequestedShotTick = tick;
            RequestedShotSession = session;
        }

        try
        {
            AttemptShoot(user, gun);
        }
        finally
        {
            RequestedShotTick = null;
            RequestedShotSession = null;
        }
    }

    /// <summary>
    /// A roll from 0 to 1 that matches on both sides for a player's shot, and is plain random for anything else.
    /// </summary>
    private float ShotRoll(EntityUid gun, int salt)
    {
        return RequestedShotTick is { } tick
            ? PredictedBulletMath.Roll(tick.Value, GetNetEntity(gun).Id, salt)
            : Random.NextFloat();
    }

    // Moved here from Wizden's server GunSystem. The recoil is sent to the client now, so both sides add to the same number.
    protected Angle GetRecoilAngle(TimeSpan curTime, Entity<GunComponent> gun, Angle direction)
    {
        var component = gun.Comp;
        var timeSinceLastFire = (curTime - component.LastFire).TotalSeconds;
        var newTheta = MathHelper.Clamp(component.CurrentAngle.Theta + component.AngleIncreaseModified.Theta - component.AngleDecayModified.Theta * timeSinceLastFire, component.MinAngleModified.Theta, component.MaxAngleModified.Theta);
        component.CurrentAngle = new Angle(newTheta);
        component.LastFire = component.NextFire;
        DirtyField(gun.AsNullable(), nameof(GunComponent.CurrentAngle));
        DirtyField(gun.AsNullable(), nameof(GunComponent.LastFire));

        // Convert it so angle can go either side.
        var spread = component.CurrentAngle.Theta * (ShotRoll(gun, RecoilSalt) - 0.5f);
        DebugTools.Assert(spread <= component.MaxAngleModified.Theta);
        return new Angle(direction.Theta + spread);
    }

    // Moved here from Wizden's server GunSystem unchanged.
    /// <summary>
    /// Gets a linear spread of angles between start and end.
    /// </summary>
    /// <param name="start">Start angle in degrees</param>
    /// <param name="end">End angle in degrees</param>
    /// <param name="intervals">How many shots there are</param>
    protected static Angle[] LinearSpread(Angle start, Angle end, int intervals)
    {
        var angles = new Angle[intervals];
        DebugTools.Assert(intervals > 1);

        for (var i = 0; i <= intervals - 1; i++)
        {
            angles[i] = new Angle(start + (end - start) * i / (intervals - 1));
        }

        return angles;
    }

    /// <summary>
    /// Extra shot angle for firing off a moving motorbike. Perception makes it smaller.
    /// </summary>
    protected Angle GetMotorbikeSpread(EntityUid? user, EntityUid gun)
    {
        if (!TryComp<BuckleComponent>(user, out var buckle) ||
            !HasComp<MotorbikeComponent>(buckle.BuckledTo) ||
            !TryComp<PhysicsComponent>(buckle.BuckledTo, out var physics))
            return Angle.Zero;

        var speed = physics.LinearVelocity.Length() - SteadyRidingSpeed;
        if (speed <= 0f)
            return Angle.Zero;

        var tuning = _special.GetTuning();
        var perception = _special.GetEffective(user.Value, SpecialStat.Perception);
        var fraction = (perception - SpecialProfile.Minimum) / (float) (SpecialProfile.Maximum - SpecialProfile.Minimum);
        var multiplier = MathHelper.Lerp(tuning.PerceptionVehicleSpreadMultiplierLow,
            tuning.PerceptionVehicleSpreadMultiplierHigh,
            fraction);

        return new Angle((ShotRoll(gun, RidingSalt) * 2f - 1f) * speed * RidingSpreadPerSpeed * multiplier);
    }
}
