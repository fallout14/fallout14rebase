// #Cythisiax Added - fork NPC AI (keep distance, flee, reload, heal): HTN classes in _ft14; Wizden's HTN finds them by reflection
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems; // #Astra Added
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Interaction.Events;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Timing;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// #Cythisiax Added - the mob stops and reloads its empty gun. Takes ReloadTime seconds from the blackboard.
/// Works for guns that hold their own rounds and for guns with a magazine in them.
/// It fails right away for energy guns and anything else it doesn't know how to reload,
/// so the plan falls through to the next branch (melee or running away).
/// #Astra Changed - a mob's built-in self charging gun is waited on until it is full (see NPCCombatSystem.MagazineReloading).
/// Set ReloadTime to 0 on a mob to stop it from ever reloading.
/// </summary>
public sealed partial class ReloadGunOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const string ReloadEndKey = "ReloadEndTime";
    private const string MagazineSlotId = "gun_magazine";

    [DataField]
    public string TimeKey = "ReloadTime";

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (blackboard.GetValueOrDefault<float>(TimeKey, _entManager) <= 0f)
            return (false, null);

        // #Astra Added - C1: Update gives up when any enemy is close, so don't plan a reload that would fail at once.
        // The branch's own check only looks at the one target.
        if (HostileTooClose(blackboard, owner))
            return (false, null);

        // #Astra Added - C1 (FLOW-05): a built-in self charging gun that ran dry. Nothing to load, we wait for it to fill
        if (_entManager.System<NPCCombatSystem>().MagazineReloading(owner))
            return (true, null);

        if (!_entManager.System<GunSystem>().TryGetGun(owner, out var gun))
            return (false, null);
        var gunUid = gun.Owner;

        return (CanReload(gunUid), null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var time = blackboard.GetValueOrDefault<float>(TimeKey, _entManager);
        blackboard.SetValue(ReloadEndKey, _timing.CurTime + TimeSpan.FromSeconds(time));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        base.Update(blackboard, frameTime);

        if (!blackboard.TryGetValue<TimeSpan>(ReloadEndKey, out var end, _entManager))
            return HTNOperatorStatus.Failed;

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var gunSystem = _entManager.System<GunSystem>();

        if (!gunSystem.TryGetGun(owner, out var gun))
            return HTNOperatorStatus.Failed;
        var gunUid = gun.Owner;

        // Someone got close so stop reloading and let the plan fall through to melee
        if (HostileTooClose(blackboard, owner)) // #Astra Changed - shared with Plan
            return HTNOperatorStatus.Failed;

        // #Astra Added - C1: a self charging gun is done when it is full, however long that takes
        if (_entManager.HasComponent<RechargeBasicEntityAmmoComponent>(gunUid))
        {
            return _entManager.System<NPCCombatSystem>().MagazineReloading(owner)
                ? HTNOperatorStatus.Continuing
                : HTNOperatorStatus.Finished;
        }

        if (_timing.CurTime < end)
            return HTNOperatorStatus.Continuing;

        return Refill(owner, gunUid, gunSystem) ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        blackboard.Remove<TimeSpan>(ReloadEndKey);
    }

    // #Astra Added - the check Update had, moved here so Plan asks the same question
    private bool HostileTooClose(NPCBlackboard blackboard, EntityUid owner)
    {
        var safeRange = blackboard.GetValueOrDefault<float>("HealSafeRange", _entManager);
        return safeRange > 0f && NpcHelpers.AnyLivingHostile(_entManager, owner, safeRange);
    }

    private bool CanReload(EntityUid gunUid)
    {
        // Self charging guns sort themselves out, nothing for us to do.
        if (_entManager.HasComponent<RechargeBasicEntityAmmoComponent>(gunUid) ||
            _entManager.HasComponent<RechargeCycleAmmoComponent>(gunUid) ||
            _entManager.HasComponent<BatteryAmmoProviderComponent>(gunUid))
            return false;

        if (_entManager.HasComponent<BallisticAmmoProviderComponent>(gunUid))
            return true;

        return GetMagazine(gunUid) != null;
    }

    private EntityUid? GetMagazine(EntityUid gunUid)
    {
        if (!_entManager.HasComponent<MagazineAmmoProviderComponent>(gunUid) &&
            !_entManager.HasComponent<ChamberMagazineAmmoProviderComponent>(gunUid))
            return null;

        if (!_entManager.System<SharedContainerSystem>().TryGetContainer(gunUid, MagazineSlotId, out var container) ||
            container is not ContainerSlot slot ||
            slot.ContainedEntity is not { } magazine ||
            !_entManager.HasComponent<BallisticAmmoProviderComponent>(magazine))
            return null;

        return magazine;
    }

    private bool Refill(EntityUid owner, EntityUid gunUid, GunSystem gunSystem)
    {
        var filled = false;

        if (_entManager.TryGetComponent<BallisticAmmoProviderComponent>(gunUid, out var direct))
        {
            FillBallistic(gunUid, direct, gunSystem);
            filled = true;
        }
        else if (GetMagazine(gunUid) is { } magazine &&
                 _entManager.TryGetComponent<BallisticAmmoProviderComponent>(magazine, out var magAmmo))
        {
            FillBallistic(magazine, magAmmo, gunSystem);
            filled = true;
        }

        if (!filled)
            return false;

        // A gun with a chamber needs a round racked in or it still won't fire.
        if (_entManager.HasComponent<ChamberMagazineAmmoProviderComponent>(gunUid) &&
            gunSystem.GetChamberEntity(gunUid) == null)
        {
            var rack = new UseInHandEvent(owner);
            _entManager.EventBus.RaiseLocalEvent(gunUid, rack);
        }

        return true;
    }

    private void FillBallistic(EntityUid uid, BallisticAmmoProviderComponent comp, GunSystem gunSystem)
    {
        // #Cythisiax Edited - Wizden: rounds already spawned sit in the container; fill the rest through the gun system
        var spawned = comp.Container.ContainedEntities.Count;
        gunSystem.SetBallisticUnspawned((uid, comp), System.Math.Max(0, comp.Capacity - spawned));
        gunSystem.UpdateBallisticAppearance((uid, comp));
    }
}
