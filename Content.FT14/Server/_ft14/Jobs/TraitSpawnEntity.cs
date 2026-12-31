// #Cythisiax Added - JobSpecial for EE TraitSpawnEntity (pet companion traits). Spawns each prototype at the player's
// position when the trait is applied.
// #Cythisiax Edited - 16a: the EE charisma roll is back. A player with charisma >= CharismaNeutralFollowerMinimum gets the
// companion mob straight away, auto-recruited as a follower with the default collar; otherwise the ghost-role spawner stays
// in place, tagged with its owner, so a ghost can take the role and the pet turns up next to the owner.
using Content.Server._ft14.NPC.Followers;
using Content.Server._ft14.Pets;
using Content.Shared._ft14.Special;
using Content.Shared.Ghost.Roles.Components;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using JetBrains.Annotations;

namespace Content.Server.Jobs;

[UsedImplicitly]
public sealed partial class TraitSpawnEntity : JobSpecial
{
    /// <summary>
    /// Prototype IDs to spawn at the player's coordinates.
    /// </summary>
    [DataField(required: true)]
    public List<EntProtoId> Prototypes { get; private set; } = new();

    public override void AfterEquip(EntityUid mob)
    {
        var entMan = IoCManager.Resolve<IEntityManager>();
        var coords = entMan.GetComponent<Robust.Shared.GameObjects.TransformComponent>(mob).Coordinates;

        var special = entMan.System<SharedSpecialSystem>();
        var charisma = special.GetEffective(mob, SpecialStat.Charisma);
        var canAutoSpawn = charisma >= special.GetTuning().CharismaNeutralFollowerMinimum;

        foreach (var proto in Prototypes)
        {
            var spawner = entMan.SpawnEntity(proto, coords);

            if (!entMan.TryGetComponent<GhostRoleMobSpawnerComponent>(spawner, out var mobSpawner)
                || mobSpawner.Prototype is not { } mobProto)
            {
                // Plain entity, or a spawner with no mob: only tag a spawner with its owner.
                if (entMan.HasComponent<GhostRoleMobSpawnerComponent>(spawner))
                    entMan.EnsureComponent<MisfitsPetSpawnerOwnerComponent>(spawner).PetOwner = mob;
                continue;
            }

            if (canAutoSpawn)
            {
                var pet = entMan.SpawnEntity(mobProto, coords);
                entMan.DeleteEntity(spawner);
                entMan.AddComponent(pet, new FollowerAutoRecruitComponent { Commander = mob });
                // entMan.System<PetCollarSystem>().EquipDefaultCollar(pet);
            }
            else
            {
                entMan.EnsureComponent<MisfitsPetSpawnerOwnerComponent>(spawner).PetOwner = mob;
            }
        }
    }
}
