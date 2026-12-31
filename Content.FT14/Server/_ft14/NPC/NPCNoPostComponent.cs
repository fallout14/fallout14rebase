// #Astra Added - opt-out of the post an AI mob walks back to, see AwarenessNPCSystem
namespace Content.Server._ft14.NPC;

/// <summary>
/// For prototypes: this mob has no post. It gets no HomeCoordinates, so with nothing to do it stands where it is
/// and never walks back to where it was spawned. For pets and companions, which are led around by players, and
/// wave attackers, which are spawned away from what they attack. Everything else in
/// <see cref="AwarenessNPCSystem"/> still works for it.
/// </summary>
[RegisterComponent]
public sealed partial class NPCNoPostComponent : Component;
