using Content.Shared._ft14.Clothing; // #Misfits Add: needed to detect lock-based restraints
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Content.Shared.Roles.Components; // #Cythisiax Edited - Wizden API: JobRoleComponent
using Content.Shared.Mind.Components;
using Content.Shared.Interaction.Components;
using Content.Shared.Inventory.Events;

namespace Content.Server._ft14.ClothingRoleAdd;

public sealed partial class ClothingRoleAddSystem : EntitySystem
{
    [Dependency] private SharedJobSystem _job = default!;
    [Dependency] private SharedRoleSystem _roles = default!;

    private Dictionary<EntityUid, string> _removedJobs = new();
    // #Cythisiax Added - people this clothing actually changed the job of, so taking it off only undoes what it did
    private HashSet<EntityUid> _givenJobs = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ClothingRoleAddComponent, GotEquippedEvent>(OnClothingEquipped);
        SubscribeLocalEvent<ClothingRoleAddComponent, GotUnequippedEvent>(OnClothingUnequipped);
    }

    private void OnClothingEquipped(EntityUid uid, ClothingRoleAddComponent component, GotEquippedEvent args)
    {
        var user = args.EquipTarget; // #Cythisiax Edited - Wizden API (was Equipee)
        if (!TryComp(user, out MindContainerComponent? mind) || mind.Mind is not { } mindId) // #Cythisiax Edited - Wizden HasMind doesn't prove Mind is set
            return;
        // #Cythisiax Fixed - putting on a second piece of the same faction gear (or wearing it with that job already)
        // tried to hand out the job again and crashed. Now it only swaps the job if you don't have it yet,
        // remembers your old one the first time, and always clears the current job before giving the new one.
        if (!_job.MindHasJobWithId(mindId, component.JobId))
        {
            if (_job.MindTryGetJob(mindId, out JobPrototype? prototype) && !_removedJobs.ContainsKey(user))
                _removedJobs[user] = prototype.ID;

            _roles.MindRemoveRole<JobRoleComponent>(mindId); // #Cythisiax Edited - Wizden API: job roles are mind role entities
            _roles.MindAddJobRole(mindId, jobPrototype: component.JobId); // #Cythisiax Edited - Wizden API
            _givenJobs.Add(user);
        }


        // #Misfits Fix: Items that use Lock-based removal (slave collar, NCR bracelet) must NOT be
        // made truly unremoveable — their LockSystem + AccessReader handle removal restrictions instead.
        if (!HasComp<LegionSlaveCollarComponent>(uid) && !HasComp<NCRPrisonerBraceletComponent>(uid))
            AddComp<UnremoveableComponent>(uid);
        component.IsActive = true;
    }

    private void OnClothingUnequipped(EntityUid uid, ClothingRoleAddComponent component, GotUnequippedEvent args)
    {
        if (!component.IsActive)
            return;

        var user = args.EquipTarget; // #Cythisiax Edited - Wizden API (was Equipee)

        if (!TryComp(user, out MindContainerComponent? mind) || mind.Mind is not { } mindId) // #Cythisiax Edited - Wizden HasMind doesn't prove Mind is set
            return;
        // #Cythisiax Fixed - only take the job away if this gear gave it, people who already had the job keep it
        if (_givenJobs.Remove(user) && _roles.MindRemoveRole<JobRoleComponent>(mindId)) // #Cythisiax Edited - Wizden API
        {
            if (_removedJobs.TryGetValue(user, out var job))
            {
                _roles.MindAddJobRole(mindId, jobPrototype: job); // #Cythisiax Edited - Wizden API
                _removedJobs.Remove(user);
            }
        }

        component.IsActive = false;
    }
}
