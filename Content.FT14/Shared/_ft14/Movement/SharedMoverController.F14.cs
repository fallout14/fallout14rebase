// #OperatorExi Added - footstep rules the fork had before the rebase: armor in the outer-clothing slot
// sets the footstep sound, and some species make no footstep sound without shoes.
using Content.Shared._ft14.Traits;
using Content.Shared.Movement.Components;
using Robust.Shared.Audio;

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedMoverController
{
    /// <summary>
    /// Fork footstep rules, checked after the mob's own <see cref="FootstepModifierComponent"/> and before its shoes.
    /// </summary>
    /// <returns>
    /// True if a fork rule decided the footstep. <paramref name="sound"/> is then the sound to play, or null for a
    /// silent step. False to carry on with the normal lookup.
    /// </returns>
    public bool TryGetF14FootstepSound(EntityUid uid, out SoundSpecifier? sound)
    {
        sound = null;

        if (_inventory.TryGetSlotEntity(uid, "outerClothing", out var outerClothing)
            && FootstepModifierQuery.TryComp(outerClothing, out var outerModifier))
        {
            sound = outerModifier.FootstepSoundCollection;
            return true;
        }

        return HasComp<NoShoesSilentFootstepsComponent>(uid)
               && !_inventory.TryGetSlotEntity(uid, "shoes", out _);
    }
}
