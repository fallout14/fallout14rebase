// #Cythisiax Added - tells a player's bullets apart so their game can match them to the ones it drew
using Content.Server._ft14.Weapons.Ranged.Prediction;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] private PredictedBulletSystem _predictedBullets = default!;

    // a shot that took longer than this to get here is fired like any other, without a match.
    // Kept short so a modified client has few ticks to pick a lucky spread from.
    private const uint MaxShotAgeTicks = 6;

    private readonly Dictionary<NetUserId, GameTick> _lastShotTicks = new();

    /// <summary>
    /// The tick decides the spread, so each one can only be used once and only going forward.
    /// </summary>
    protected override bool IsShotTickValid(ICommonSession session, GameTick tick)
    {
        if (tick > Timing.CurTick || Timing.CurTick.Value - tick.Value > MaxShotAgeTicks)
            return false;

        if (_lastShotTicks.TryGetValue(session.UserId, out var last) && tick <= last)
            return false;

        _lastShotTicks[session.UserId] = tick;
        return true;
    }

    private void TagPredictedBullets(List<EntityUid> bullets, MapCoordinates origin, EntityUid? user)
    {
        if (user == null || RequestedShotTick is not { } tick || RequestedShotSession is not { } session)
            return;

        for (var i = 0; i < bullets.Count; i++)
        {
            if (HasComp<ProjectileComponent>(bullets[i]))
                _predictedBullets.Register(bullets[i], user.Value, session, tick, i, origin);
        }
    }
}
