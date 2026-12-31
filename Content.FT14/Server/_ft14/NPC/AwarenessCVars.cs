// #Astra Added - settings for the NPC awareness repair (pack assist, remembering an attacker it can't see)
using Robust.Shared.Configuration;

namespace Content.Server._ft14.NPC;

[CVarDefs]
public sealed class AwarenessCVars
{
    /// <summary>
    /// How far, in tiles, a hurt mob's packmates hear it and join in. 0 turns pack assist off.
    /// 12 after playtest, at 14 packs came in from well off screen.
    /// </summary>
    public static readonly CVarDef<float> AssistRange =
        CVarDef.Create("npc.assist_range", 12f, CVar.SERVERONLY);

    /// <summary>
    /// The most packmates that answer one call for help, nearest first. 0 turns pack assist off.
    /// </summary>
    public static readonly CVarDef<int> AssistMaxResponders =
        CVarDef.Create("npc.assist_max_responders", 4, CVar.SERVERONLY);

    /// <summary>
    /// Seconds a mob remembers where it was last hit from. It walks there when it can't see anyone to fight,
    /// and it is not put back to sleep for this long. 0 means it never goes looking.
    /// </summary>
    public static readonly CVarDef<float> AttackerMemory =
        CVarDef.Create("npc.attacker_memory", 15f, CVar.SERVERONLY);
}
