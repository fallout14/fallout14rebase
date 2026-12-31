// // #Cythisiax Added - remembers which factions a player's job grants, see F14OwnFactionsComponent (issue 151)
// using Content.Server._ft14.LoadoutKit;
// using Content.Server._ft14.Loadouts;
// using Content.Server.Jobs;
// using Content.Shared._ft14.NPC.Components.Faction;
// using Content.Shared.GameTicking;
// using Content.Shared.NPC.Components;
// using Content.Shared.Roles;
//
// namespace Content.Server._ft14.NPC;
//
// public sealed partial class F14OwnFactionsSystem : EntitySystem
// {
//     public override void Initialize()
//     {
//         base.Initialize();
//
//         // before the loadout systems, which can take the ID off and put it back on
//         SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawn,
//             before: new[] { typeof(F14LoadoutGearSystem), typeof(LoadoutKitSystem) });
//     }
//
//     private void OnPlayerSpawn(PlayerSpawnCompleteEvent args)
//     {
//         if (args.JobId == null || !ProtoMan.Resolve<JobPrototype>(args.JobId, out var job))
//             return;
//
//         foreach (var special in job.Special)
//         {
//             if (special is not AddComponentSpecial add
//                 || !add.Components.TryGetComponent<NpcFactionMemberComponent>(Factory, out var member))
//                 continue;
//
//             var factions = member.Factions; // RA0002: read into a local, then call
//             EnsureComp<F14OwnFactionsComponent>(args.Mob).Factions.UnionWith(factions);
//         }
//     }
// }
