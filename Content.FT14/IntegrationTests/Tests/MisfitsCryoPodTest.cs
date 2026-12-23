// Regression coverage for the reagent cryo pod: occupancy works without Wizden CryoPod or atmos.
#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Atmos.Components;
using Content.Shared._ft14.Medical.Cryogenics;
using Content.Shared.Atmos.Components;
using Content.Shared.Medical.Cryogenics;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class MisfitsCryoPodTest : GameTest
{
    [SidedDependency(Side.Server)] private SharedMisfitsCryoPodSystem _pods = default!;

    private EntityUid _pod;
    private EntityUid _patient;

    [Test]
    public async Task PodIsStandaloneAndCanInsertAndEject()
    {
        await Server.WaitAssertion(() =>
        {
            _pod = SSpawn("MisfitsCryoPod");
            _patient = SSpawn("MobHuman");

            Assert.That(SEntMan.HasComponent<MisfitsCryoPodComponent>(_pod), Is.True);
            Assert.That(SEntMan.HasComponent<CryoPodComponent>(_pod), Is.False);
            Assert.That(SEntMan.HasComponent<AtmosDeviceComponent>(_pod), Is.False);
            Assert.That(SEntMan.HasComponent<ContainerAirComponent>(_pod), Is.False);

            var podComp = SEntMan.GetComponent<MisfitsCryoPodComponent>(_pod);
            Assert.That(_pods.TryInsertBody((_pod, podComp), _patient), Is.True);
            Assert.That(podComp.BodyContainer.ContainedEntity, Is.EqualTo(_patient));
            Assert.That(SEntMan.HasComponent<MisfitsInsideCryoPodComponent>(_patient), Is.True);
            Assert.That(SEntMan.HasComponent<InsideCryoPodComponent>(_patient), Is.False);

            Assert.That(_pods.TryEjectBody((_pod, podComp)), Is.True);
            Assert.That(podComp.BodyContainer.ContainedEntity, Is.Null);
        });

        await RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MisfitsInsideCryoPodComponent>(_patient), Is.False);
        });
    }
}
