// #Cythisiax Added - the sums the bullet prediction relies on
#nullable enable
using System.Numerics;
using Content.Shared._ft14.Weapons.Ranged.Prediction;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._ft14;

[TestFixture]
public sealed class F14PredictedBulletMathTest
{
    [Test]
    public void DistanceToBoxTest()
    {
        var box = new Box2(4f, -1f, 6f, 1f);

        Assert.Multiple(() =>
        {
            // straight at it, stopping at the near side
            Assert.That(PredictedBulletMath.DistanceToBox(Vector2.Zero, Vector2.UnitX, box), Is.EqualTo(4f).Within(0.001f));
            // starting inside it
            Assert.That(PredictedBulletMath.DistanceToBox(new Vector2(5f, 0f), Vector2.UnitX, box), Is.EqualTo(0f));
            // flying the other way
            Assert.That(PredictedBulletMath.DistanceToBox(Vector2.Zero, -Vector2.UnitX, box), Is.Null);
            // passing beside it
            Assert.That(PredictedBulletMath.DistanceToBox(new Vector2(0f, 2f), Vector2.UnitX, box), Is.Null);
        });
    }

    [Test]
    public void RollTest()
    {
        var total = 0f;
        for (uint tick = 1; tick <= 2000; tick++)
        {
            var roll = PredictedBulletMath.Roll(tick, 1234, 1);
            Assert.That(roll, Is.InRange(0f, 0.9999999f));
            Assert.That(PredictedBulletMath.Roll(tick, 1234, 1), Is.EqualTo(roll));
            total += roll;
        }

        // no lean to one side
        Assert.That(total / 2000f, Is.EqualTo(0.5f).Within(0.05f));
    }
}
