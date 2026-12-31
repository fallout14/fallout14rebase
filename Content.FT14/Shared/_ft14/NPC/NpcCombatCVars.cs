// #Astra Added - switches for the NPC combat repairs (magazine reload, bullet path check, ally sidestep, failed shots)
using Robust.Shared.Configuration;

namespace Content.Shared._ft14.NPC;

[CVarDefs]
public sealed class NpcCombatCVars
{
    /// <summary>
    /// An NPC whose built-in self charging gun runs dry holds fire until the gun is full again.
    /// Off: the old behaviour, one shot each time a round charges.
    /// </summary>
    public static readonly CVarDef<bool> MagazineReload =
        CVarDef.Create("ft14.npc.magazine_reload", true, CVar.SERVERONLY);

    /// <summary>
    /// Longest time in seconds an NPC holds fire for a refilling built-in gun. After that it fires with what has
    /// charged so far. The recharge speed is not changed. 0 means no limit.
    /// </summary>
    public static readonly CVarDef<float> MagazineReloadMax =
        CVarDef.Create("ft14.npc.magazine_reload_max", 40f, CVar.SERVERONLY);

    /// <summary>
    /// NPCs check that nothing their bullet would hit is between them and the target before firing.
    /// Off: only the sight check decides.
    /// </summary>
    public static readonly CVarDef<bool> BulletPathCheck =
        CVarDef.Create("ft14.npc.bullet_path_check", true, CVar.SERVERONLY);

    /// <summary>
    /// Seconds an NPC keeps looking for a clear shot at a target whose bullet path stays blocked. After that it
    /// shoots at the obstacle for a few seconds, so cover that can't be walked around is no safe spot.
    /// 0 turns the time limit off, the NPC then only gives up once its move toward the target has ended.
    /// </summary>
    public static readonly CVarDef<float> BulletBlockGiveUp =
        CVarDef.Create("ft14.npc.bullet_block_give_up", 4f, CVar.SERVERONLY);

    /// <summary>
    /// A standing NPC with a friend in its line of fire steps to the side. Off: it only holds fire.
    /// </summary>
    public static readonly CVarDef<bool> AllySidestep =
        CVarDef.Create("ft14.npc.ally_sidestep", true, CVar.SERVERONLY);

    /// <summary>
    /// Seconds of shots that keep failing before an NPC gives up on its gun for a while. 0 turns it off.
    /// </summary>
    public static readonly CVarDef<float> ShotFailTime =
        CVarDef.Create("ft14.npc.shot_fail_time", 2f, CVar.SERVERONLY);

    /// <summary>
    /// Seconds an NPC leaves its gun alone after its shots kept failing.
    /// </summary>
    public static readonly CVarDef<float> ShotFailBackoff =
        CVarDef.Create("ft14.npc.shot_fail_backoff", 5f, CVar.SERVERONLY);
}
