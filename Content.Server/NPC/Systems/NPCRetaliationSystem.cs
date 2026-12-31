using Content.Server.NPC.Components;
using Content.Server.NPC.HTN; // #Cythisiax Added - replan on aggro
using Content.Shared.CombatMode;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Robust.Shared.Collections;
using Robust.Shared.Timing;

namespace Content.Server.NPC.Systems;

/// <summary>
///     Handles NPC which become aggressive after being attacked.
/// </summary>
public sealed partial class NPCRetaliationSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private NPCSystem _npc = default!;

    [SubscribeLocalEvent]
    private void OnDamageDealt(Entity<NPCRetaliationComponent> ent, ref DamageDealtEvent args)
    {
        if (!args.AnyPositive)
            return;

        // #Cythisiax Changed - blame the closest enemy if the hit has no origin, and packmates join in (live fork)
        if ((args.Origin ?? FindNearestEnemy(ent.Owner, args.Total.Float())) is not { } origin)
            return;

        if (TryRetaliate(ent, origin))
            ProvokeNearbyFriendlies(ent.Owner, origin);
    }

    [SubscribeLocalEvent]
    private void OnDisarmed(Entity<NPCRetaliationComponent> ent, ref DisarmedEvent args)
    {
        if (TryRetaliate(ent, args.Source))
            ProvokeNearbyFriendlies(ent.Owner, args.Source); // #Cythisiax Added
    }

    public bool TryRetaliate(Entity<NPCRetaliationComponent> ent, EntityUid target)
    {
        target = _powerArmor.Occupant(target); // #Cythisiax Fixed - a punch from power armour is its pilot's doing

        // don't retaliate against inanimate objects.
        if (!HasComp<MobStateComponent>(target))
            return false;

        // don't retaliate against the same faction
        if (_npcFaction.IsEntityFriendly(ent.Owner, target))
            return false;

        _npcFaction.AggroEntity(ent.Owner, target);
        if (ent.Comp.AttackMemoryLength is {} memoryLength)
            ent.Comp.AttackMemories[target] = _timing.CurTime + memoryLength;

        ent.Comp.LastAttacker = target; // #Cythisiax Added

        // F14: the NPC needs to be awake, else calling replan doesn't do anything.
        if (TryComp<HTNComponent>(ent.Owner, out var htn) && _npc.IsAwake(ent.Owner, htn))
            _htn.Replan(htn); // #Cythisiax Added - react now instead of at the next plan window

        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<NPCRetaliationComponent>();
        while (query.MoveNext(out var uid, out var retaliationComponent))
        {
            // TODO: can probably reuse this allocation and clear it
            foreach (var entity in new ValueList<EntityUid>(retaliationComponent.AttackMemories.Keys))
            {
                if (!TerminatingOrDeleted(entity) && _timing.CurTime < retaliationComponent.AttackMemories[entity])
                    continue;

                _npcFaction.DeAggroEntity(uid, entity);
                // TODO: should probably remove the AttackMemory, thats the whole point of the ValueList right??
            }
        }
    }
}
