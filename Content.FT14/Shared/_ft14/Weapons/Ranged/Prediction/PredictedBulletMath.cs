// #Cythisiax Added - sums shared by both sides of the bullet prediction
using System.Numerics;

namespace Content.Shared._ft14.Weapons.Ranged.Prediction;

public static class PredictedBulletMath
{
    /// <summary>
    /// A number from 0 up to but not including 1 that comes out the same on the server and the client for the same
    /// shot. The salt tells apart several rolls made for one shot.
    /// </summary>
    public static float Roll(uint tick, int gun, int salt)
    {
        unchecked
        {
            var hash = tick * 0x9E3779B1u ^ (uint) gun * 0x85EBCA77u ^ (uint) salt * 0xC2B2AE3Du;
            hash ^= hash >> 16;
            hash *= 0x85EBCA6Bu;
            hash ^= hash >> 13;
            hash *= 0xC2B2AE35u;
            hash ^= hash >> 16;
            return (hash >> 8) / 16777216f;
        }
    }

    /// <summary>
    /// How far along a line from the start it first touches the box, or null if it never does.
    /// The direction has to have a length of one. Starting inside the box counts as zero.
    /// </summary>
    public static float? DistanceToBox(Vector2 start, Vector2 direction, Box2 box)
    {
        var enter = 0f;
        var exit = float.PositiveInfinity;

        if (!Clip(start.X, direction.X, box.Left, box.Right, ref enter, ref exit) ||
            !Clip(start.Y, direction.Y, box.Bottom, box.Top, ref enter, ref exit))
        {
            return null;
        }

        return enter;
    }

    private static bool Clip(float start, float step, float min, float max, ref float enter, ref float exit)
    {
        if (MathF.Abs(step) < 1e-6f)
            return start >= min && start <= max;

        var near = (min - start) / step;
        var far = (max - start) / step;
        if (near > far)
            (near, far) = (far, near);

        enter = MathF.Max(enter, near);
        exit = MathF.Min(exit, far);
        return enter <= exit;
    }
}
