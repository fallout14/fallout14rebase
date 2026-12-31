using Robust.Shared;
using Robust.Shared.Configuration;

namespace Content.Shared._ft14.CCVar;

/// <summary>
/// CVars for Misfits performance systems: lag compensation, NPC proximity wake, etc.
/// </summary>
[CVarDefs]
public sealed class PerformanceCVars : CVars
{
    /// <summary>
    /// Maximum lag compensation window in milliseconds.
    /// Also controls how much historical movement data the authoritative rewind buffer retains.
    /// Actions and shots from clients this many ms behind the server are still accepted,
    /// with <see cref="LagCompensationMarginTiles"/> added to their range checks.
    /// </summary>
    public static readonly CVarDef<int> LagCompensationMs =
        CVarDef.Create("misfits.lag_compensation_ms", 750, CVar.REPLICATED | CVar.SERVER);

    /// <summary>
    /// Extra range margin (tiles) applied during lag-compensated range checks when a
    /// client's last confirmed tick is behind the current server tick.
    /// </summary>
    public static readonly CVarDef<float> LagCompensationMarginTiles =
        CVarDef.Create("misfits.lag_compensation_margin_tiles", 0.35f, CVar.REPLICATED | CVar.SERVER);

    /// <summary>
    /// Shooters draw their own bullets right away and report what they hit, and the server checks it.
    /// </summary>
    public static readonly CVarDef<bool> GunPrediction =
        CVarDef.Create("ft14.gun_prediction", true, CVar.REPLICATED | CVar.SERVER);

    /// <summary>
    /// Logs whether each reported hit counted, and why not.
    /// </summary>
    public static readonly CVarDef<bool> GunPredictionLogHits =
        CVarDef.Create("ft14.gun_prediction_log_hits", false, CVar.SERVERONLY);

    /// <summary>
    /// How many tiles bigger to make a target on each side when checking a reported hit.
    /// </summary>
    public static readonly CVarDef<float> GunPredictionAabbEnlargement =
        CVarDef.Create("ft14.gun_prediction_aabb_enlargement", 0.3f, CVar.REPLICATED | CVar.SERVER);

    /// <summary>
    /// How often (seconds) the proximity NPC system scans for nearby players.
    /// Higher values are cheaper but increase the delay before an NPC wakes.
    /// </summary>
    public static readonly CVarDef<float> ProximityNPCCheckInterval =
        CVarDef.Create("misfits.proximity_npc_check_interval", 2f, CVar.SERVER | CVar.SERVERONLY); // #Cythisiax Changed - was 5, mobs took ages to notice you walking up

    /// <summary>
    /// Whether the atmos tile simulation runs on grids. When false, the 9-phase
    /// processing loop (tile equalization, active tiles, hotspots, pipe nets,
    /// atmos devices) is skipped entirely. Breathing, temperature, and smoke
    /// continue working via the static <c>MapAtmosphereComponent</c> mixture.
    /// Reclaims ~2-3ms of tick budget on maps with no functional HVAC.
    /// </summary>
    public static readonly CVarDef<bool> AtmosSimulated =
        CVarDef.Create("misfits.atmos_simulated", false, CVar.SERVERONLY);

    /// <summary>
    /// Whether barotrauma (pressure damage) is applied to entities.
    /// When false, <c>BarotraumaSystem</c> skips all processing — no low or high
    /// pressure HP damage is ever dealt. Safe to disable on maps that use a static
    /// <c>MapAtmosphereComponent</c> rather than live atmos simulation, where tile
    /// pressure data may be stale or absent.
    /// </summary>
    public static readonly CVarDef<bool> PressureDamage =
        CVarDef.Create("misfits.pressure_damage", false, CVar.SERVERONLY);

    /// <summary>
    /// Whether respiratory suffocation (gasping, asphyxiation damage) is active.
    /// When false, <c>RespiratorSystem.Update()</c> returns early — no oxygen
    /// saturation drain, no gasp popups, and no suffocation damage are ever applied.
    /// Safe to disable alongside <c>AtmosSimulated</c> and <c>PressureDamage</c> on
    /// maps that don't need breathing mechanics.
    /// </summary>
    // #Misfits Add - CVar to disable all respiratory suffocation
    public static readonly CVarDef<bool> Suffocation =
        CVarDef.Create("misfits.suffocation", false, CVar.SERVERONLY);

    /// <summary>
    /// Whether the Misfits disease system processes ticks. When false,
    /// <c>DiseaseSystem.Update()</c> returns immediately — no per-carrier iteration,
    /// no stage progression, no airborne spread. Defaults to false because no
    /// in-game assets currently produce diseases; re-enable if disease content is added.
    /// </summary>
    // #Misfits Add - CVar to disable the disease tick system entirely
    public static readonly CVarDef<bool> DiseaseEnabled =
        CVarDef.Create("misfits.disease.enabled", false, CVar.SERVERONLY);

    /// <summary>
    /// How many times per second the HTN planner evaluates NPC plans.
    /// Upstream default is 5 Hz; higher values reduce combat response delay at
    /// the cost of CPU. At 150+ pop on constrained VPS hardware, 5 Hz is the
    /// safer baseline — raise only if NPC reaction time becomes a complaint.
    /// </summary>
    // #Misfits Add - CVar gate for HTN replan rate (was const 7f, reverted to 5f default)
    public static readonly CVarDef<float> HTNReplanRate =
        CVarDef.Create("misfits.htn_replan_rate", 5f, CVar.SERVERONLY);

    // #Astra Removed - HTNStagger, HTNIdleReplanMin and HTNIdleReplanMax (misfits.htn_stagger,
    // misfits.htn_idle_replan_min/max). Nothing read them and the behaviour they described does not exist here.

    // #Cythisiax Added - a path search gives up after checking this many tiles, 0 means no limit
    // #Astra Edited - now read by the customizable A* (PathfindingSystem.AStarCustom.cs) as a total across all
    // of a request's time slices; it used to be read nowhere. Default was 8192, now 2048: four times Wizden's
    // 512, enough for a detour of about 50 tiles to a target 18 tiles away, and a search that hits it at the
    // animals' 225 tiles per tick gives up in about 9 ticks instead of flooding the whole grid.
    public static readonly CVarDef<int> NPCPathMaxExpansions =
        CVarDef.Create("misfits.npc_path_max_expansions", 2048, CVar.SERVERONLY);

    // #Astra Added - in the customizable A*, breaking through something costs at least this many tiles of
    // walking, so mobs only smash tables, fences and doors when the way around is longer than that.
    // 10 is the flat cost Wizden's pathfinder adds for smashing. 0 gives the old behaviour.
    public static readonly CVarDef<float> NPCPathSmashCostFloor =
        CVarDef.Create("misfits.npc_path_smash_cost_floor", 10f, CVar.SERVERONLY);

    // #Cythisiax Added - bullets draw a line from where they were to where they are each tick and hit the first
    // thing on it, so fast bullets can't skip past people between physics steps. Turn off if it misbehaves.
    public static readonly CVarDef<bool> ProjectileSweep =
        CVarDef.Create("misfits.projectile_sweep", true, CVar.REPLICATED | CVar.SERVER);
}
