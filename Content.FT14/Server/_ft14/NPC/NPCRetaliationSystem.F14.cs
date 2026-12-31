// #Cythisiax Added - live fork aggro: packmates join in, hits with no origin get blamed, recent attackers are preferred
using System.Linq; // #Astra Added
using Content.Server._ft14.NPC; // #Astra Added - pack assist settings and the attacker memory
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;
using Robust.Shared.Configuration; // #Astra Added
using Robust.Shared.Player; // #Astra Added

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
        // #Astra Added - pack assist looks up the mob's own faction itself
        [Dependency] private IConfigurationManager _config = default!;
        [Dependency] private AwarenessNPCSystem _awareness = default!;
        [Dependency] private EntityLookupSystem _lookup = default!;
        [Dependency] private MobStateSystem _mobState = default!;

        private const float NoOriginBlameRange = 7f;
        private const float NoOriginMinDamage = 2f;
        // #Astra Removed - DefaultAssistRange, the range is the npc.assist_range setting now (AwarenessCVars)

        // #Astra Added - reused by ProvokeNearbyFriendlies
        private readonly HashSet<Entity<NpcFactionMemberComponent>> _assistNearby = new();
        private readonly List<(EntityUid Uid, float Distance)> _assistResponders = new();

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

            foreach (var hostile in _npcFaction.GetNearbyHostiles((uid, faction, null), NoOriginBlameRange))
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

        // #Astra Edited - packmates really join in now. This used GetNearbyFriendlies, which only finds mobs of
        // factions listed as friendly, and no faction lists itself, so a raider never called another raider.
        // Now it is the nearest few living AI mobs of the victim's own or friendly factions. Each is woken, told
        // where the attacker is, and made hostile to it if it can retaliate.
        // The range was the victim's AggroVisionRadius, it is one setting for every mob now.
        private void ProvokeNearbyFriendlies(EntityUid victim, EntityUid attacker)
        {
            if (!TryComp<NpcFactionMemberComponent>(victim, out var faction))
                return;

            var range = _config.GetCVar(AwarenessCVars.AssistRange);
            var max = _config.GetCVar(AwarenessCVars.AssistMaxResponders);

            if (range <= 0f || max <= 0)
                return;

            var xform = Transform(victim);

            if (xform.MapID == Robust.Shared.Map.MapId.Nullspace)
                return;

            attacker = _powerArmor.Occupant(attacker);

            var center = _transform.GetMapCoordinates(victim, xform);
            _assistNearby.Clear();
            _lookup.GetEntitiesInRange(center, range, _assistNearby);
            _assistResponders.Clear();

            foreach (var other in _assistNearby)
            {
                if (other.Owner == victim || other.Owner == attacker)
                    continue;

                if (!HasComp<HTNComponent>(other.Owner) || HasComp<ActorComponent>(other.Owner))
                    continue;

                if (!_npcFaction.IsEntityFriendly((victim, faction), (other.Owner, other.Comp)) || !_mobState.IsAlive(other.Owner))
                    continue;

                // #Astra Added - only mobs that can do something about it take up a place among the responders
                if (!_awareness.IsAware(other.Owner) && !HasComp<NPCRetaliationComponent>(other.Owner))
                    continue;

                var distance = (_transform.GetWorldPosition(other.Owner) - center.Position).LengthSquared();
                _assistResponders.Add((other.Owner, distance));
            }

            _assistResponders.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

            for (var i = 0; i < _assistResponders.Count && i < max; i++)
            {
                var friendly = _assistResponders[i].Uid;

                _awareness.NoteAttacker(friendly, attacker);

                if (!TryComp<NPCRetaliationComponent>(friendly, out var retaliation))
                    continue;

                // #Astra Added - already after this attacker: keep the grudge fresh and leave its plan alone.
                // TryRetaliate asks for a new plan every time, and this runs for every hit on every packmate.
                if (_npcFaction.GetHostiles(friendly).Contains(attacker))
                {
                    if (retaliation.AttackMemoryLength is { } memoryLength)
                        retaliation.AttackMemories[attacker] = _timing.CurTime + memoryLength;

                    retaliation.LastAttacker = attacker;
                    continue;
                }

                TryRetaliate((friendly, retaliation), attacker);
            }
        }
    }
}
