// #Cythisiax Edited - keeps a map of where players are, split into 32 tile squares
// NPCs check that map for nearby players instead of each doing their own physics search
// ghosts and admin ghosts count as players like before
// also uses SleepRange now so mobs on the edge stop flipping between awake and asleep

using System.Numerics;
// using Content.Server._ft14.NPC.Routes; // #Cythisiax Commented - NPC routes are not ported yet (F14Pending)
using Content.Server.NPC.Components;
using Content.Server._ft14.NPC.Followers;
using Content.Server._ft14.NPC.Routes;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.CCVar;
using Content.Shared._ft14.NPC;
using Content.Shared._ft14.Mountable.Components;
using Content.Shared.NPC; // #Cythisiax Added - ActiveNPCComponent lives here on Wizden
using Content.Shared.Mind.Components; // #Astra Added
using Content.Shared.Movement.Components;
/// Misfit Change: sound handling moved to NPCSystem wake and sleep methods
// using Content.Shared.Audio;
// using Content.Shared.Sound;
// using Content.Shared.Sound.Components;
// using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Map;
using Robust.Shared.Timing;
using Content.Shared.Mobs; // Misfits Add: To check MobState so crit NPCs dont move
using Content.Shared.Mobs.Components; // Misfits Add: To check MobState so crit NPCs dont move

namespace Content.Server._ft14.NPC;

/// <summary>
/// Keeps NPCs with <see cref="ProximityNPCComponent"/> asleep until a player enters
/// their wake radius, then re-sleeps them when all players leave.
///
/// Why: Wendover is ~8000×4190 tiles. Running HTN planning on every creature at all
/// times saturates server CPU long before the player pop limit matters. By sleeping
/// distant NPCs we get near-zero per-tick cost for the majority of the map's fauna.
///
/// How it differs from RMC-14: RMC wakes xenonids when the dropship lands on-planet.
/// We instead perform a periodic spatial query against connected player positions,
/// which works for an always-on-grid (no vessel/space) game mode.
///
/// Performance: Uses a work-queue pattern — every <c>_checkInterval</c> seconds it
/// snapshots all proximity NPCs, then processes a small batch each tick until done.
/// This spreads the spatial query cost evenly across ticks and prevents a single
/// burst from blowing the tick budget and causing movement rubberbanding.
///
/// InputMover optimisation: sleeping NPCs are skipped by the movement loop, see
/// MoverController.SleepingNpcs.cs. They keep their <see cref="InputMoverComponent"/>.
/// </summary>
public sealed partial class ProximityNPCSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!; // #Cythisiax Edited - replaces EntityLookupSystem
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private NPCRouteSystem _routes = default!;
    /// Misfit Change: sound handling moved to <see cref="NPCSystem.SleepNPC"/> <see cref="NPCSystem.WakeNPC"/>
    // [Dependency] private SharedAmbientSoundSystem _ambient = default!;
    // [Dependency] private SharedEmitSoundSystem _emitSound = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private AwarenessNPCSystem _awareness = default!; // #Astra Added - post, attack memory, wake on damage

    private float _accumulator;
    private float _checkInterval;
    private float _wakeRangeScale = 1f; // #Cythisiax Added - set by the load governor

    // Work-queue: snapshot of NPCs to check, processed across multiple ticks.
    private readonly List<EntityUid> _pending = new();
    private int _pendingIndex;
    private int _budgetPerTick;

    // #Cythisiax Added - the player map, rebuilt once per tick
    private const int ChunkSize = 32;
    private readonly Dictionary<MapId, Dictionary<Vector2i, List<Vector2>>> _maps = new();
    private readonly Stack<List<Vector2>> _listPool = new();
    private GameTick _builtTick;

    private EntityQuery<TransformComponent> _xformQuery;
    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_config, PerformanceCVars.ProximityNPCCheckInterval, v => _checkInterval = v, true);
        // #Cythisiax Added - lets the load governor shrink wake distance on busy rounds
        // #Cythisiax Edited - the load governor is ported now (Content.Server._ft14.Physics), so the hook is live again
        Subs.CVar(_config, Content.Server._ft14.Physics.LoadGovernorCVars.NpcWakeRangeScale,
            v => _wakeRangeScale = Math.Clamp(v, 0.25f, 2f), true);

        // Subscribe AFTER HTNSystem so our sleep call overrides HTN's default WakeNPC on map init.
        SubscribeLocalEvent<ProximityNPCComponent, MapInitEvent>(OnMapInit,
            after: [typeof(HTNSystem)]);

        // Safety: if an admin ghost-possesses a sleeping NPC, ensure it can accept input.
        SubscribeLocalEvent<ProximityNPCComponent, PlayerAttachedEvent>(OnPlayerAttached);
        _xformQuery = GetEntityQuery<TransformComponent>();
    }

    private void OnMapInit(Entity<ProximityNPCComponent> ent, ref MapInitEvent args)
    {
        // #Astra Added - AI mobs remember this spot as their post, see AwarenessNPCSystem
        _awareness.SetUp(ent.Owner);

        // #Astra Edited - a mob spawned with a player already in wake range starts awake, it used to stand asleep until the next sweep
        if (ent.Comp.StartAsleep && !PlayerInWakeRange(ent))
            _npc.SleepNPC(ent);
        /// Misfit Change: moved redundancy to <see cref="NPCSystem.SleepNPC"/>
    }

    /// <summary>
    /// If a player possesses an NPC that had its InputMoverComponent stripped while
    /// sleeping, re-add it so the player can actually move.
    /// </summary>
    private void OnPlayerAttached(Entity<ProximityNPCComponent> ent, ref PlayerAttachedEvent args)
    {
        EnsureComp<InputMoverComponent>(ent);
    }

    // #Astra Added - true when a player is close enough to wake this mob right now
    private bool PlayerInWakeRange(Entity<ProximityNPCComponent> ent)
    {
        if (!_xformQuery.TryGetComponent(ent.Owner, out var xform) || xform.MapID == MapId.Nullspace)
            return false;

        return AnyPlayerWithin(_transform.GetMapCoordinates(ent.Owner, xform), ent.Comp.WakeRange * _wakeRangeScale);
    }

    // #Astra Added - wakes a sleeping mob that was just attacked. The same mobs the sweep leaves alone are left alone here.
    public void WakeForThreat(EntityUid uid)
    {
        if (HasComp<ActiveNPCComponent>(uid) || HasComp<ActorComponent>(uid))
            return;

        if (!TryComp(uid, out MobStateComponent? state) || state.CurrentState != MobState.Alive)
            return;

        if (TryComp<MountableComponent>(uid, out var mountable) && mountable.Rider != null && mountable.RiderControlsMovement)
            return;

        // A mob a player has left for a moment keeps waiting for them
        if (TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind)
            return;

        _npc.WakeNPC(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // #Astra Edited - the timer keeps running during a sweep. It used to stop, so each mob was looked at
        // every two intervals (about 4 seconds) and not every interval.
        _accumulator += frameTime;

        // If pending work remains from a previous snapshot, keep processing.
        if (_pendingIndex < _pending.Count)
        {
            ProcessBatch();
            return;
        }

        // No pending work — wait for the next check interval.
        if (_accumulator < _checkInterval)
            return;
        // #Astra Edited - never carry more than one interval over, a slow sweep must not start a run of back to back sweeps
        _accumulator = MathF.Min(_accumulator - _checkInterval, _checkInterval);

        // Take a new snapshot of all proximity NPCs to spread across coming ticks.
        _pending.Clear();
        var query = EntityQueryEnumerator<ProximityNPCComponent>();
        while (query.MoveNext(out var uid, out _))
            _pending.Add(uid);

        if (_pending.Count == 0)
            return;

        _pendingIndex = 0;

        // Budget: spread evenly so all NPCs are checked within one interval.
        // e.g. 500 NPCs / (5s × 30 tick/s) = ~3.3 → 4 per tick.
        var ticksAvailable = _checkInterval * _timing.TickRate;
        _budgetPerTick = Math.Max(1, (int) Math.Ceiling(_pending.Count / ticksAvailable));

        ProcessBatch();
    }
    // TODO: I need to Rework this (maybe whole system) so it
    //       has other systems do these checks
    //       and is less likely to cause issues and unintended stuff
    //       for maintainability sake - John Keiser
    /// <summary>
    /// Processes up to <see cref="_budgetPerTick"/> NPCs from the pending queue.
    /// Each NPC gets a single spatial query to determine if any player is nearby.
    /// </summary>
    private void ProcessBatch()
    {
        var end = Math.Min(_pendingIndex + _budgetPerTick, _pending.Count);

        for (var i = _pendingIndex; i < end; i++)
        {
            var uid = _pending[i];
            // Misfit Change: TryComp(uid, out TransformComponent xform) -> XformQuery.TryGetComponent(uid, out var xform)
            // Changed due to code warning using generic trycomp to get transformComp
            if (!TryComp(uid, out ProximityNPCComponent? prox) ||
                !_xformQuery.TryGetComponent(uid, out var xform))
                continue;
            if (xform.MapID == MapId.Nullspace)
                continue;
            if (!TryComp(uid, out MobStateComponent? state)) continue;
            // #Misfits Fix — skip player-possessed mobs entirely. HTNSystem already
            // sleeps the AI on PlayerAttachedEvent; re-waking it here would re-enable
            // hostile NPC behaviour while a player/admin is in control.
            if (HasComp<ActorComponent>(uid))
                continue;

            // Misifts skip mounts while a rider is on them
            if (TryComp<MountableComponent>(uid, out var mountable) && mountable.Rider != null && mountable.RiderControlsMovement)
                continue;


            // Misfit Change: Refactor for readability and added conditionals
            //                to prevent AI moving while crit
            //                players and player pets unaffected

            var mapPos = _transform.GetMapCoordinates(uid, xform);
            // #Cythisiax Edited - awake mobs use SleepRange, sleeping mobs use WakeRange, and the load governor can still shrink it when the server is busy
            bool awake = HasComp<ActiveNPCComponent>(uid); // #Cythisiax Edited - Wizden IsAwake needs the HTN component; same check
            var range = (awake ? MathF.Max(prox.SleepRange, prox.WakeRange) : prox.WakeRange) * _wakeRangeScale;
            bool inRange = AnyPlayerWithin(mapPos, range);

            // #Astra Added - a mob that was attacked a moment ago stays awake, and one its commander let go keeps its new post
            var recruited = HasComp<RecruitedFollowerComponent>(uid);
            var attacked = _awareness.SweepCheck(uid, recruited);

            // Recruited followers and mobs marching a route stay awake with no players around.
            if (awake && !inRange && !recruited && !attacked && !_routes.WantsAwake(uid)) // #Astra Edited
            {
                _npc.SleepNPC(uid);
            }
            /// NPCs unable to move while crit even if <see cref="MobStateComponent"/> says otherwise
            else if (state.CurrentState == MobState.Alive && !awake && inRange)
            {
                _npc.WakeNPC(uid);
            }
        }

        _pendingIndex = end;
    }

    private bool AnyPlayerWithin(MapCoordinates pos, float range)
    {
        EnsureBuilt();

        if (!_maps.TryGetValue(pos.MapId, out var chunks) || chunks.Count == 0)
            return false;

        var rangeSq = range * range;
        var min = ToChunk(pos.Position - new Vector2(range, range));
        var max = ToChunk(pos.Position + new Vector2(range, range));
        var probes = (max.X - min.X + 1) * (max.Y - min.Y + 1);

        // not many squares have players so just loop over them
        if (chunks.Count <= probes)
        {
            foreach (var (chunk, players) in chunks)
            {
                if (chunk.X < min.X || chunk.X > max.X || chunk.Y < min.Y || chunk.Y > max.Y)
                    continue;

                if (AnyWithin(players, pos.Position, rangeSq))
                    return true;
            }

            return false;
        }

        for (var x = min.X; x <= max.X; x++)
        {
            for (var y = min.Y; y <= max.Y; y++)
            {
                if (chunks.TryGetValue(new Vector2i(x, y), out var players) &&
                    AnyWithin(players, pos.Position, rangeSq))
                    return true;
            }
        }

        return false;
    }

    private static bool AnyWithin(List<Vector2> players, Vector2 pos, float rangeSq)
    {
        foreach (var player in players)
        {
            if (Vector2.DistanceSquared(player, pos) <= rangeSq)
                return true;
        }

        return false;
    }

    private static Vector2i ToChunk(Vector2 pos)
    {
        return new Vector2i((int) MathF.Floor(pos.X / ChunkSize), (int) MathF.Floor(pos.Y / ChunkSize));
    }

    private void EnsureBuilt()
    {
        if (_builtTick == _timing.CurTick)
            return;

        _builtTick = _timing.CurTick;

        foreach (var chunks in _maps.Values)
        {
            foreach (var list in chunks.Values)
            {
                list.Clear();
                _listPool.Push(list);
            }

            chunks.Clear();
        }

        foreach (var session in _player.Sessions)
        {
            if (session.AttachedEntity is not { } uid ||
                !_xformQuery.TryGetComponent(uid, out var xform) ||
                xform.MapID == MapId.Nullspace)
                continue;

            var pos = _transform.GetWorldPosition(xform);

            if (!_maps.TryGetValue(xform.MapID, out var chunks))
            {
                chunks = new Dictionary<Vector2i, List<Vector2>>();
                _maps[xform.MapID] = chunks;
            }

            var chunk = ToChunk(pos);

            if (!chunks.TryGetValue(chunk, out var players))
            {
                players = _listPool.Count > 0 ? _listPool.Pop() : new List<Vector2>();
                chunks[chunk] = players;
            }

            players.Add(pos);
        }
    }
}
