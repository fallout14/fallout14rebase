// #Cythisiax Added - telegraphed boss attacks with a windup step and a fire step
using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server.NPC.HTN;
using Content.Shared._ft14.Expeditions;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems; // #Cythisiax Added - DamageableSystem and DamageModifyEvent moved here on Wizden
using Content.Shared.FixedPoint;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.Popups;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._ft14.Expeditions;

public sealed partial class ExpeditionBossSystem
{
    private static ExpeditionBossAttackEntry? FindAttack(ExpeditionBossPrototype proto, string id)
    {
        foreach (var attack in proto.Attacks)
        {
            if (attack.Id == id)
                return attack;
        }

        return null;
    }

    // picks the ready attack of the current phase that has been ready the longest
    private ExpeditionBossAttackEntry? PickAttack(ExpeditionBossComponent boss, ExpeditionBossPrototype proto, TimeSpan now)
    {
        ExpeditionBossAttackEntry? best = null;
        var bestReady = TimeSpan.MaxValue;
        var phase = GetPhase(proto, boss);

        // a profile with no phases just uses every attack it lists
        var count = phase?.Attacks.Count ?? proto.Attacks.Count;
        for (var i = 0; i < count; i++)
        {
            var attack = phase != null ? FindAttack(proto, phase.Attacks[i]) : proto.Attacks[i];
            if (attack == null)
                continue;

            boss.NextReady.TryGetValue(attack.Id, out var ready);
            if (ready > now)
                continue;

            // a summon that cannot add anything and heals nothing would only waste the turn
            if (attack.Kind == ExpeditionBossAttackKind.Summon && attack.Heal <= 0f && AllowedAdds(boss) <= 0)
                continue;

            if (ready < bestReady)
            {
                best = attack;
                bestReady = ready;
            }
        }

        return best;
    }

    private int AllowedAdds(ExpeditionBossComponent boss)
    {
        boss.Adds.RemoveAll(IsAddGone);
        return Math.Max(0, MaxLiveAdds - boss.Adds.Count);
    }

    private bool IsAddGone(EntityUid add)
    {
        return Deleted(add) || _mobState.IsDead(add);
    }

    private void StartAttack(EntityUid uid, ExpeditionBossComponent boss, ExpeditionBossAttackEntry attack, TimeSpan now)
    {
        boss.PendingAttackId = attack.Id;
        boss.PendingFireAt = now + TimeSpan.FromSeconds(Math.Max(0f, attack.Windup));
        boss.PendingSpots.Clear();
        boss.PendingWarned = false;

        switch (attack.Kind)
        {
            case ExpeditionBossAttackKind.RadBurst:
                boss.Flaring = true;
                RefreshLight(uid, boss);
                break;

            case ExpeditionBossAttackKind.Summon:
                var allowed = Math.Min(Math.Max(0, attack.Count), AllowedAdds(boss));
                for (var i = 0; i < allowed; i++)
                {
                    boss.PendingSpots.Add(boss.AddSpawnPoints.Count > 0
                        ? boss.AddSpawnPoints[(boss.SummonCursor + i) % boss.AddSpawnPoints.Count]
                        : Transform(uid).Coordinates);
                }

                boss.SummonCursor += allowed;

                // warning puffs show one second before the adds appear
                var warnAt = boss.PendingFireAt - TimeSpan.FromSeconds(1);
                boss.PendingWarnAt = warnAt > now ? warnAt : now;
                if (boss.PendingWarnAt <= now)
                    SpawnWarnings(boss);
                break;

            case ExpeditionBossAttackKind.GroundHazard:
                if (_inside.Count > 0)
                {
                    var spots = Math.Min(Math.Max(0, attack.Count), _inside.Count);
                    var start = _random.Next(_inside.Count);
                    for (var i = 0; i < spots; i++)
                        boss.PendingSpots.Add(_inside[(start + i) % _inside.Count].Coords);
                }

                foreach (var spot in boss.PendingSpots)
                    SpawnSafe(MarkerPrototype, spot);
                break;
        }

        if (!string.IsNullOrEmpty(attack.Popup))
            PopupArena(Loc.GetString(attack.Popup, ("name", boss.DisplayName)), PopupType.MediumCaution);
    }

    private void SpawnWarnings(ExpeditionBossComponent boss)
    {
        boss.PendingWarned = true;

        foreach (var spot in boss.PendingSpots)
            SpawnSafe(WarningPrototype, spot);
    }

    private void ProcessPendingAttack(EntityUid uid, ExpeditionBossComponent boss, ExpeditionBossPrototype proto, TimeSpan now)
    {
        var attack = boss.PendingAttackId == null ? null : FindAttack(proto, boss.PendingAttackId);
        if (attack == null)
        {
            boss.PendingAttackId = null;
            boss.Flaring = false;
            RefreshLight(uid, boss);
            return;
        }

        if (attack.Kind == ExpeditionBossAttackKind.Summon && !boss.PendingWarned && now >= boss.PendingWarnAt)
            SpawnWarnings(boss);

        if (now >= boss.PendingFireAt)
            FireAttack(uid, boss, proto, attack, now);
    }

    private void FireAttack(EntityUid uid, ExpeditionBossComponent boss, ExpeditionBossPrototype proto, ExpeditionBossAttackEntry attack, TimeSpan now)
    {
        // clear the pending state first so a failure part way can never fire it twice
        boss.PendingAttackId = null;
        boss.Flaring = false;

        switch (attack.Kind)
        {
            case ExpeditionBossAttackKind.RadBurst:
                if (attack.Spawn is { } burst)
                    TrackSpawn(boss.Hazards, SpawnSafe(burst, Transform(uid).Coordinates));
                break;

            case ExpeditionBossAttackKind.Summon:
                var allowed = AllowedAdds(boss);
                for (var i = 0; i < boss.PendingSpots.Count && i < allowed; i++)
                {
                    if (attack.Spawn is not { } addProto)
                        break;

                    var add = SpawnSafe(addProto, boss.PendingSpots[i]);
                    if (add == null)
                        continue;

                    boss.Adds.Add(add.Value);
                    if (TryComp<HTNComponent>(add.Value, out var htn))
                        _npc.WakeNPC(add.Value, htn);
                }

                HealAllies(uid, attack);
                break;

            case ExpeditionBossAttackKind.GroundHazard:
                if (attack.Spawn is { } hazard)
                {
                    foreach (var spot in boss.PendingSpots)
                        TrackSpawn(boss.Hazards, SpawnSafe(hazard, spot));
                }
                break;
        }

        boss.PendingSpots.Clear();
        boss.PendingWarned = false;

        if (attack.VulnerableSeconds > 0f)
        {
            boss.VulnerableOpen = true;
            boss.VulnerableUntil = now + TimeSpan.FromSeconds(attack.VulnerableSeconds);
            PopupArena(Loc.GetString("expedition-boss-vulnerable", ("name", boss.DisplayName)), PopupType.Medium);
        }

        var cooldown = Math.Max(0f, attack.Cooldown) * (GetPhase(proto, boss)?.CooldownScale ?? 1f);
        if (boss.Enraged)
            cooldown *= proto.EnrageCooldownScale;

        boss.NextReady[attack.Id] = now + TimeSpan.FromSeconds(cooldown);
        boss.NextAttackAfter = now + TimeSpan.FromSeconds(AttackGapSeconds);

        RefreshLight(uid, boss);
    }

    private void TrackSpawn(List<EntityUid> list, EntityUid? spawned)
    {
        if (spawned == null)
            return;

        // drop old entries so the list cannot grow forever in a long fight
        list.RemoveAll(entity => Deleted(entity));
        list.Add(spawned.Value);
    }

    // heals the boss and every living mob that shares one of its factions within range
    private void HealAllies(EntityUid boss, ExpeditionBossAttackEntry attack)
    {
        if (attack.Heal <= 0f)
            return;

        HealMob(boss, attack.Heal);

        if (attack.HealRadius <= 0f || !TryComp<NpcFactionMemberComponent>(boss, out var bossFaction))
            return;

        foreach (var mob in _npcFactions.GetNearbyFriendlies(boss, attack.HealRadius))
            HealMob(mob, attack.Heal);
    }

    // #Cythisiax Changed - Wizden heals through HealEvenly, which spreads the amount over what is actually hurt
    // and no longer lets other systems read the damage values
    private void HealMob(EntityUid mob, float amount)
    {
        if (amount <= 0f)
            return;

        _damageable.HealEvenly(mob, FixedPoint2.New(-amount));
    }
}
