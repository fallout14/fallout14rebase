// #OperatorExi Added - regression coverage: the surrender stun of a faction war is a new-style status effect, and
// taking a player off the surrendered list has to lift it.
#nullable enable
using System.Collections.Generic;
using System.Reflection;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._ft14.FactionWar;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class SurrenderReleaseTest : GameTest
{
    [SidedDependency(Side.Server)] private FactionWarSystem _war = default!;
    [SidedDependency(Side.Server)] private SharedStunSystem _stun = default!;

    [Test]
    public async Task ReleaseSurrenderLiftsTheStun()
    {
        await CreateTestMap();

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var listField = typeof(FactionWarSystem).GetField("_surrenderedParticipants", flags);
        var release = typeof(FactionWarSystem).GetMethod("ReleaseSurrender", flags);
        Assert.That(listField, Is.Not.Null, "FactionWarSystem._surrenderedParticipants was renamed; update this test.");
        Assert.That(release, Is.Not.Null, "FactionWarSystem.ReleaseSurrender was renamed; update this test.");

        var human = EntityUid.Invalid;
        var netHuman = NetEntity.Invalid;

        await Server.WaitAssertion(() =>
        {
            human = SSpawnAtPosition("MobHuman", TestMap!.GridCoords);
            netHuman = SEntMan.GetNetEntity(human);

            // The same call OnSurrenderRequest makes.
            Assert.That(_stun.TryAddStunDuration(human, TimeSpan.FromMinutes(15), true), Is.True);
            ((HashSet<NetEntity>) listField!.GetValue(_war)!).Add(netHuman);
        });

        await RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<StunnedComponent>(human), Is.True, "The surrender stun was not applied.");
            release!.Invoke(_war, new object[] { netHuman });
            Assert.That(((HashSet<NetEntity>) listField!.GetValue(_war)!).Contains(netHuman), Is.False);
        });

        await RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<StunnedComponent>(human), Is.False,
                "A player taken off the surrendered list is still stunned.");
        });
    }
}
