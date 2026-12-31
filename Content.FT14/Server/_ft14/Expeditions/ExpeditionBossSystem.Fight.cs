// #Cythisiax Added - scripted boss fight loop with setup, engage, phases, reset and death
using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.Expeditions;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems; // #Cythisiax Added - DamageableSystem and DamageModifyEvent moved here on Wizden
using Content.Shared.EntityTable;
using Content.Shared.FixedPoint;
using Content.Shared.Ghost;
using Content.Shared.Ghost.Components; // #Cythisiax Fixed - Wizden moved GhostComponent here
using Content.Shared.Storage.Components; // #Cythisiax Added - EntityStorageComponent
using Content.Shared.Lock;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._ft14.Expeditions;

public sealed partial class ExpeditionBossSystem
{
    // #Cythisiax Added - helpers the fight code leans on
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private LockSystem _lock = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private MovementSpeedModifierSystem _speed = default!;
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private Content.Server.Storage.EntitySystems.EntityStorageSystem _entityStorage = default!;

    private const float FightTickInterval = 0.25f;
    private const float EngageGraceSeconds = 4f;
    private const float ResetAfterSeconds = 20f;
    private const float EnrageAtSeconds = 300f;
    private const float ReleaseAtSeconds = 60f;
    private const float AttackGapSeconds = 1.5f;
    private const float ResetNoticeExtraRange = 15f;
    private const int MaxLiveAdds = 6;
    private static readonly EntProtoId BarrierPrototype = "M14ExpeditionArenaBarrier";
    private static readonly EntProtoId MarkerPrototype = "M14BossTelegraphMarker";
    private static readonly EntProtoId WarningPrototype = "M14ExpeditionAmbushWarning";
    private static readonly EntProtoId ExitPrototype = "N14ExpeditionExitPoint";

    private float _fightAccumulator;

    // reused every tick so the fight loop does not allocate
    private readonly List<FightPlayer> _players = new();
    private readonly List<FightPlayer> _inside = new();
    private readonly List<EntityUid> _bossBuffer = new();

    private readonly record struct FightPlayer(EntityUid Uid, MapId Map, Vector2 Pos, EntityCoordinates Coords);

    // #Cythisiax Added - the generator calls this right after ConfigureFinalGuardian on the same entity
    public void SetupFight(
        EntityUid boss,
        string profileId,
        EntityCoordinates arenaCenter,
        float arenaHalfWidth,
        float arenaHalfHeight,
        List<EntityCoordinates> entranceTiles,
        List<EntityCoordinates> addSpawnPoints,
        EntityUid? strongbox,
        EntityCoordinates? exitSpot)
    {
        if (!_prototypes.TryIndex<ExpeditionBossPrototype>(profileId, out var proto))
        {
            Log.Warning($"[N14 ProcGen] Boss fight profile '{profileId}' does not exist, boss keeps the old behaviour.");
            return;
        }

        if (!TryComp<ExpeditionBossComponent>(boss, out var comp))
        {
            Log.Warning($"[N14 ProcGen] SetupFight called for {ToPrettyString(boss)} before it was configured as a guardian.");
            return;
        }

        var world = _transform.ToMapCoordinates(arenaCenter);

        comp.ProfileId = profileId;
        comp.ArenaCenter = arenaCenter;
        comp.ArenaMap = world.MapId;
        comp.ArenaCenterWorld = world.Position;
        comp.ArenaHalfWidth = arenaHalfWidth;
        comp.ArenaHalfHeight = arenaHalfHeight;
        comp.EntranceTiles = new List<EntityCoordinates>(entranceTiles);
        comp.AddSpawnPoints = new List<EntityCoordinates>(addSpawnPoints);
        comp.Strongbox = strongbox;
        comp.ExitSpot = exitSpot;
        comp.VulnerableMultiplier = proto.VulnerableMultiplier;

        // the corpse no longer drops the old reward, the strongbox and trophy replace it
        comp.RewardTable = string.Empty;

        // remember how the boss looked and moved so flares and phase speed can be put back
        var light = _pointLight.EnsureLight(boss);
        comp.BaseLightColor = light.Color;
        comp.BaseLightRadius = light.Radius;
        comp.BaseLightEnergy = light.Energy;
        comp.HasBaseLight = true;

        if (TryComp<MovementSpeedModifierComponent>(boss, out var move))
        {
            comp.BaseWalkSpeed = move.BaseWalkSpeed;
            comp.BaseSprintSpeed = move.BaseSprintSpeed;
            comp.BaseAcceleration = move.Acceleration;
            comp.HasBaseSpeed = true;
        }

        Log.Info($"[N14 ProcGen] boss-fight='{profileId}' set up on '{comp.DisplayName}', entrances={comp.EntranceTiles.Count}, addPoints={comp.AddSpawnPoints.Count}");
    }

    private void UpdateFights()
    {
        _bossBuffer.Clear();
        var query = EntityQueryEnumerator<ExpeditionBossComponent>();
        while (query.MoveNext(out var found, out var foundBoss))
        {
            if (!string.IsNullOrEmpty(foundBoss.ProfileId) && !foundBoss.RewardClaimed)
                _bossBuffer.Add(found);
        }

        if (_bossBuffer.Count == 0)
            return;

        var now = _timing.CurTime;
        CollectPlayers();

        foreach (var uid in _bossBuffer)
        {
            try
            {
                if (Deleted(uid) || !TryComp<ExpeditionBossComponent>(uid, out var boss) || _mobState.IsDead(uid))
                    continue;

                TickFight(uid, boss, now);
            }
            catch (Exception e)
            {
                Log.Error($"[N14 ProcGen] Boss fight tick failed for {uid}: {e}");
            }
        }
    }

    private void CollectPlayers()
    {
        _players.Clear();

        foreach (var session in _playerManager.Sessions)
        {
            if (session.AttachedEntity is not { } player)
                continue;

            if (Deleted(player) || HasComp<GhostComponent>(player))
                continue;

            if (!_mobState.IsAlive(player))
                continue;

            var coords = _transform.GetMapCoordinates(player);
            _players.Add(new FightPlayer(player, coords.MapId, coords.Position, Transform(player).Coordinates));
        }
    }

    private void GatherInside(ExpeditionBossComponent boss)
    {
        _inside.Clear();

        foreach (var player in _players)
        {
            if (player.Map != boss.ArenaMap)
                continue;

            if (MathF.Abs(player.Pos.X - boss.ArenaCenterWorld.X) > boss.ArenaHalfWidth ||
                MathF.Abs(player.Pos.Y - boss.ArenaCenterWorld.Y) > boss.ArenaHalfHeight)
                continue;

            _inside.Add(player);
        }
    }

    private void TickFight(EntityUid uid, ExpeditionBossComponent boss, TimeSpan now)
    {
        if (!_prototypes.TryIndex<ExpeditionBossPrototype>(boss.ProfileId, out var proto))
            return;

        GatherInside(boss);

        // dormant until a living player steps into the arena
        if (!boss.Engaged)
        {
            if (_inside.Count > 0)
                Engage(uid, boss, proto, now);
            return;
        }

        if (_inside.Count > 0)
            boss.LastPlayerInside = now;
        else if ((now - boss.LastPlayerInside).TotalSeconds >= ResetAfterSeconds)
        {
            ResetFight(uid, boss);
            return;
        }

        // the run clock decides when the boss gets angry and when the doors must open
        var secondsLeft = GetSecondsLeft(uid, now);
        if (secondsLeft is { } left)
        {
            if (!boss.Enraged && left <= EnrageAtSeconds)
            {
                boss.Enraged = true;
                PopupArena(Loc.GetString("expedition-boss-enrage", ("name", boss.DisplayName)), PopupType.LargeCaution);
                RefreshLight(uid, boss);
            }

            if (!boss.Released && left <= ReleaseAtSeconds)
            {
                boss.Released = true;
                OpenBarriers(boss);
                PopupArena(Loc.GetString("expedition-boss-released"), PopupType.MediumCaution);
            }
        }

        if (!boss.Sealed && !boss.Released && now >= boss.SealAt)
            SealArena(boss);

        UpdatePhase(uid, boss, proto);

        if (boss.VulnerableOpen && now >= boss.VulnerableUntil)
        {
            boss.VulnerableOpen = false;
            PopupArena(Loc.GetString("expedition-boss-vulnerable-end", ("name", boss.DisplayName)), PopupType.Medium);
            RefreshLight(uid, boss);
        }

        if (boss.PendingAttackId != null)
        {
            ProcessPendingAttack(uid, boss, proto, now);
            return;
        }

        if (now < boss.NextAttackAfter || _inside.Count == 0)
            return;

        var attack = PickAttack(boss, proto, now);
        if (attack != null)
            StartAttack(uid, boss, attack, now);
    }

    private void Engage(EntityUid uid, ExpeditionBossComponent boss, ExpeditionBossPrototype proto, TimeSpan now)
    {
        boss.Engaged = true;
        boss.Sealed = false;
        boss.PhaseIndex = 0;
        boss.SealAt = now + TimeSpan.FromSeconds(EngageGraceSeconds);
        boss.NextAttackAfter = now + TimeSpan.FromSeconds(EngageGraceSeconds);
        boss.LastPlayerInside = now;
        boss.PendingAttackId = null;
        boss.NextReady.Clear();

        ApplySpeed(uid, boss, GetPhase(proto, boss)?.SpeedScale ?? 1f);

        PopupArena(Loc.GetString("expedition-boss-engage", ("name", boss.DisplayName)), PopupType.LargeCaution);
        if (!boss.Released)
            PopupArena(Loc.GetString("expedition-boss-sealing"), PopupType.MediumCaution);

        if (TryComp<HTNComponent>(uid, out var htn))
            _npc.WakeNPC(uid, htn);
    }

    private void SealArena(ExpeditionBossComponent boss)
    {
        boss.Sealed = true;

        foreach (var tile in boss.EntranceTiles)
        {
            var barrier = SpawnSafe(BarrierPrototype, tile);
            if (barrier != null)
                boss.Barriers.Add(barrier.Value);
        }

        if (boss.Barriers.Count > 0)
            PopupArena(Loc.GetString("expedition-boss-sealed"), PopupType.MediumCaution);
    }

    private void OpenBarriers(ExpeditionBossComponent boss)
    {
        DeleteAll(boss.Barriers);
        boss.Sealed = false;
    }

    private void DeleteAll(List<EntityUid> list)
    {
        foreach (var entity in list)
        {
            if (!Deleted(entity))
                QueueDel(entity);
        }

        list.Clear();
    }

    private void ResetFight(EntityUid uid, ExpeditionBossComponent boss)
    {
        OpenBarriers(boss);
        DeleteAll(boss.Adds);
        DeleteAll(boss.Hazards);

        boss.Engaged = false;
        boss.PhaseIndex = 0;
        boss.PendingAttackId = null;
        boss.PendingSpots.Clear();
        boss.PendingWarned = false;
        boss.Flaring = false;
        boss.VulnerableOpen = false;
        boss.NextReady.Clear();

        // #Cythisiax Changed - TotalDamage is not readable outside DamageableSystem on Wizden, clearing is harmless when already clean
        _damageable.ClearAllDamage(uid);

        if (boss.ArenaCenter.IsValid(EntityManager))
            _transform.SetCoordinates(uid, boss.ArenaCenter);

        ApplySpeed(uid, boss, 1f);
        RefreshLight(uid, boss);

        // nobody is inside by now so the notice goes to players close to the arena instead
        var message = Loc.GetString("expedition-boss-reset");
        var reach = MathF.Max(boss.ArenaHalfWidth, boss.ArenaHalfHeight) + ResetNoticeExtraRange;
        foreach (var player in _players)
        {
            if (player.Map != boss.ArenaMap)
                continue;

            if (Vector2.DistanceSquared(player.Pos, boss.ArenaCenterWorld) > reach * reach)
                continue;

            _popup.PopupEntity(message, player.Uid, player.Uid, PopupType.Medium);
        }
    }

    private void UpdatePhase(EntityUid uid, ExpeditionBossComponent boss, ExpeditionBossPrototype proto)
    {
        if (proto.Phases.Count == 0 || boss.PhaseIndex + 1 >= proto.Phases.Count)
            return;

        if (!TryGetHealthFraction(uid, out var fraction))
            return;

        // #Cythisiax Fixed - a phase lasts while health is above its own healthAbove value, so the last phase is reachable
        var changed = false;
        while (boss.PhaseIndex + 1 < proto.Phases.Count && fraction <= proto.Phases[boss.PhaseIndex].HealthAbove)
        {
            boss.PhaseIndex++;
            changed = true;
        }

        if (!changed)
            return;

        var phase = proto.Phases[boss.PhaseIndex];
        if (!string.IsNullOrEmpty(phase.Popup))
            PopupArena(Loc.GetString(phase.Popup, ("name", boss.DisplayName)), PopupType.LargeCaution);

        ApplySpeed(uid, boss, phase.SpeedScale);
    }

    private bool TryGetHealthFraction(EntityUid uid, out float fraction)
    {
        fraction = 1f;

        if (!TryComp<DamageableComponent>(uid, out var damageable) ||
            !_mobThresholds.TryGetDeadThreshold(uid, out var dead) ||
            dead is not { } deadValue ||
            deadValue <= FixedPoint2.Zero)
            return false;

        fraction = Math.Clamp(1f - _damageable.GetPositiveDamage((uid, damageable)).GetTotal().Float() / deadValue.Float(), 0f, 1f); // #Cythisiax Changed - TotalDamage is not readable here on Wizden
        return true;
    }

    private static ExpeditionBossPhaseEntry? GetPhase(ExpeditionBossPrototype proto, ExpeditionBossComponent boss)
    {
        if (proto.Phases.Count == 0)
            return null;

        return proto.Phases[Math.Clamp(boss.PhaseIndex, 0, proto.Phases.Count - 1)];
    }

    private void ApplySpeed(EntityUid uid, ExpeditionBossComponent boss, float scale)
    {
        if (!boss.HasBaseSpeed)
            return;

        if (scale <= 0f)
            scale = 1f;

        _speed.ChangeBaseSpeed(uid, boss.BaseWalkSpeed * scale, boss.BaseSprintSpeed * scale, boss.BaseAcceleration);
    }

    // earliest end time among the sessions that are still running on the boss map
    private float? GetSecondsLeft(EntityUid uid, TimeSpan now)
    {
        if (Transform(uid).MapUid is not { } mapUid || !TryComp<N14ExpeditionComponent>(mapUid, out var expedition))
            return null;

        TimeSpan? earliest = null;
        foreach (var session in expedition.Sessions)
        {
            if (session.Finished)
                continue;

            if (earliest == null || session.EndTime < earliest.Value)
                earliest = session.EndTime;
        }

        if (earliest == null)
            return null;

        return (float) (earliest.Value - now).TotalSeconds;
    }

    private void RefreshLight(EntityUid uid, ExpeditionBossComponent boss)
    {
        if (!boss.HasBaseLight || Deleted(uid))
            return;

        var color = boss.BaseLightColor;
        var radius = boss.BaseLightRadius;
        var energy = boss.BaseLightEnergy;

        if (boss.Enraged)
        {
            color = Color.FromHex("#ff4a3a");
            radius *= 1.25f;
            energy *= 1.5f;
        }

        if (boss.VulnerableOpen)
        {
            color = Color.FromHex("#fff4b0");
            energy *= 1.3f;
        }

        if (boss.Flaring)
        {
            radius *= 1.8f;
            energy *= 2.2f;
        }

        var light = _pointLight.EnsureLight(uid);
        _pointLight.SetColor(uid, color, light);
        _pointLight.SetRadius(uid, radius, light);
        _pointLight.SetEnergy(uid, energy, light);
    }

    private void PopupArena(string message, PopupType type)
    {
        foreach (var player in _inside)
        {
            if (!Deleted(player.Uid))
                _popup.PopupEntity(message, player.Uid, player.Uid, type);
        }
    }

    private EntityUid? SpawnSafe(EntProtoId prototype, EntityCoordinates coordinates) // #Cythisiax Changed - typed id, no string literals (RA0033)
    {
        if (!_prototypes.HasIndex(prototype))
        {
            Log.Warning($"[N14 ProcGen] Boss fight skipped unknown entity prototype '{prototype}'.");
            return null;
        }

        if (!coordinates.IsValid(EntityManager))
            return null;

        return Spawn(prototype, coordinates);
    }

    private void OnBossDamageModify(EntityUid uid, ExpeditionBossComponent boss, DamageModifyEvent args)
    {
        if (!boss.VulnerableOpen || boss.VulnerableMultiplier <= 0f || _timing.CurTime >= boss.VulnerableUntil)
            return;

        args.Damage = args.Damage * boss.VulnerableMultiplier;
    }

    // runs from the existing death handler for bosses that have a fight profile
    private void OnFightBossDeath(EntityUid uid, ExpeditionBossComponent boss)
    {
        DeleteAll(boss.Barriers);
        DeleteAll(boss.Adds);
        DeleteAll(boss.Hazards);

        boss.Engaged = false;
        boss.Sealed = false;
        boss.PendingAttackId = null;
        boss.Flaring = false;
        boss.VulnerableOpen = false;

        _prototypes.TryIndex<ExpeditionBossPrototype>(boss.ProfileId, out var proto);

        var unlocked = false;
        if (boss.Strongbox is { } strongbox && !Deleted(strongbox))
        {
            if (TryComp<LockComponent>(strongbox, out var lockComp) && _lock.IsLocked((strongbox, lockComp)))
            {
                _lock.Unlock(strongbox, null, lockComp);
                unlocked = true;
            }

            if (proto?.StrongboxTable is { } tableId &&
                _prototypes.TryIndex<EntityTablePrototype>(tableId.Id, out var table))
            {
                var strongboxCoords = Transform(strongbox).Coordinates;
                var rewardRandom = new RobustRandom();
                rewardRandom.SetSeed(boss.RewardSeed);
                var rewards = _entityTables.GetSpawns(table.Table, rewardRandom);
                TryComp<EntityStorageComponent>(strongbox, out var storage); // #Cythisiax Changed - shared component on Wizden

                foreach (var reward in rewards)
                {
                    var item = SpawnSafe(reward, strongboxCoords);
                    // when the strongbox cannot take it the item simply stays on the tile
                    if (item != null && storage != null)
                        _entityStorage.Insert(item.Value, strongbox, storage);
                }
            }
        }

        if (proto?.Trophy is { } trophy)
            SpawnSafe(trophy, Transform(uid).Coordinates);

        var exitSpawned = false;
        if (boss.ExitSpot is { } exitSpot && Transform(uid).MapUid is { } mapUid)
        {
            var exit = SpawnSafe(ExitPrototype, exitSpot);
            if (exit != null)
            {
                var exitComp = EnsureComp<N14ExpeditionExitComponent>(exit.Value);
                exitComp.ExpeditionMap = mapUid;
                exitSpawned = true;
            }
        }

        CollectPlayers();
        GatherInside(boss);
        PopupArena(Loc.GetString("expedition-boss-death", ("name", boss.DisplayName)), PopupType.LargeCaution);
        if (unlocked)
            PopupArena(Loc.GetString("expedition-boss-strongbox-unlocked"), PopupType.Medium);
        if (exitSpawned)
            PopupArena(Loc.GetString("expedition-boss-way-out"), PopupType.Medium);
    }
}
