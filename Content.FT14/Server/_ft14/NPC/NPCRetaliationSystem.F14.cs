// #Cythisiax Added - live fork aggro: packmates join in, hits with no origin get blamed, recent attackers are preferred
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;

namespace Content.Server.NPC.Components
{
    public sealed partial class NPCRetaliationComponent
    {
        /// <summary>
        /// Who last provoked us, so a death with no killer listed still has someone to blame.
        /// </summary>
        public EntityUid? LastAttacker;
    }
}

namespace Content.Server.NPC.Queries.Considerations
{
    /// <summary>
    /// Returns 1f if the target hit us recently, 0f otherwise.
    /// Use it with a curve that has a y offset so everyone else still scores, but the attacker scores higher.
    /// </summary>
    public sealed partial class RecentAttackerCon : UtilityConsideration
    {
    }
}

namespace Content.Server.NPC.Systems
{
    public sealed partial class NPCUtilitySystem
    {
        [Dependency] private NPCRetaliationSystem _retaliation = default!;
    }

    public sealed partial class NPCRetaliationSystem
    {
        [Dependency] private HTNSystem _htn = default!;
        [Dependency] private SharedTransformSystem _transform = default!;
        [Dependency] private PowerArmorTargetSystem _powerArmor = default!;

        private const float NoOriginBlameRange = 7f;
        private const float NoOriginMinDamage = 2f;
        private const float DefaultAssistRange = 14f;

        public bool IsRecentAttacker(EntityUid npc, EntityUid target)
        {
            if (!TryComp<NPCRetaliationComponent>(npc, out var retaliation))
                return false;

            return retaliation.AttackMemories.TryGetValue(_powerArmor.Occupant(target), out var expiry) && _timing.CurTime < expiry;
        }

        [SubscribeLocalEvent]
        private void OnMobStateChanged(Entity<NPCRetaliationComponent> ent, ref MobStateChangedEvent args)
        {
            if (args.NewMobState != MobState.Dead)
                return;

            var killer = args.Origin ?? ent.Comp.LastAttacker;

            if (killer is not { } attacker || TerminatingOrDeleted(attacker) || attacker == ent.Owner)
                return;

            ProvokeNearbyFriendlies(ent.Owner, attacker);
        }

        /// <summary>
        /// Closest living enemy within a short range, used when we got hurt and don't know by who.
        /// </summary>
        private EntityUid? FindNearestEnemy(EntityUid uid, float damage)
        {
            if (damage < NoOriginMinDamage || !TryComp<NpcFactionMemberComponent>(uid, out var faction))
                return null;

            var ourPos = _transform.GetWorldPosition(uid);
            EntityUid? best = null;
            var bestDistance = NoOriginBlameRange * NoOriginBlameRange;

            foreach (var hostile in _npcFaction.GetNearbyHostiles((uid, faction), NoOriginBlameRange))
            {
                if (!_powerArmor.TryGetTargetState(hostile, out var state) || state != MobState.Alive)
                    continue;

                var distance = (_transform.GetWorldPosition(hostile) - ourPos).LengthSquared();

                if (distance >= bestDistance)
                    continue;

                bestDistance = distance;
                best = hostile;
            }

            return best;
        }

        private void ProvokeNearbyFriendlies(EntityUid victim, EntityUid attacker)
        {
            if (!TryComp<NpcFactionMemberComponent>(victim, out var faction))
                return;

            var range = DefaultAssistRange;

            if (TryComp<HTNComponent>(victim, out var htn) &&
                htn.Blackboard.GetValueOrDefault<float>("AggroVisionRadius", EntityManager) is var aggro and > 0f)
            {
                range = aggro;
            }

            foreach (var friendly in _npcFaction.GetNearbyFriendlies((victim, faction), range))
            {
                if (TryComp<NPCRetaliationComponent>(friendly, out var retaliation))
                    TryRetaliate((friendly, retaliation), attacker);
            }
        }
    }
}
