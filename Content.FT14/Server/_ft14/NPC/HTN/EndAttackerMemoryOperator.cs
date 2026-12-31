// #Astra Added - ends the attacker memory when the walk to where the hit came from is over, see NPCGoToAttackerCompound
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;

namespace Content.Server._ft14.NPC.HTN;

/// <summary>
/// #Astra Added - put this after the MoveToOperator that walks to AttackerCoordinates.
/// It does nothing while it runs. When the plan it is part of ends, however that happens (arrived, no path,
/// a better plan, the mob was put to sleep or went down), the mob stops remembering the attacker, so the walk
/// happens once per memory. The coordinates stay on the blackboard, see <see cref="AwarenessNPCSystem.EndAttackerMemory"/>.
/// </summary>
public sealed partial class EndAttackerMemoryOperator : HTNOperator
{
    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);

        AwarenessNPCSystem.EndAttackerMemory(blackboard);
    }
}
