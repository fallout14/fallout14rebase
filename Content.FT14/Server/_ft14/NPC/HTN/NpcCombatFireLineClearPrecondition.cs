// #Astra Added - C2 (COUPLING-01): closes "stand and shoot" for a moment after the shooter found its bullet path blocked
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.Systems;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// False for about a second after this mob found something its bullet would hit between it and its target
/// (a crate, a machine). Sight alone says the spot is fine, so without this the mob would stand there.
/// With the branch closed the plan falls through to moving toward the target.
/// Looking at this is also what turns the bullet check on for the mob: a plan without it has no branch to move to,
/// so its mobs are not checked and shoot as they always did.
/// </summary>
public sealed partial class NpcCombatFireLineClearPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    /// <summary>
    /// True turns it around: met only while the bullet path is blocked.
    /// </summary>
    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var combat = _entManager.System<NPCCombatSystem>();
        combat.OptInBulletPathCheck(owner);
        return combat.FireLineBlocked(owner) == Invert;
    }
}
