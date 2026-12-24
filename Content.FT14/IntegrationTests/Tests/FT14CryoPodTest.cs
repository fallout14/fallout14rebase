// Regression coverage for the reagent cryo pod: occupancy works without Wizden CryoPod or atmos.
#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Atmos.Components;
using Content.Server.Power.Components;
using Content.Shared._ft14.Medical.Cryogenics;
using Content.Shared.Atmos.Components;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Medical.Cryogenics;
using Content.Shared.Power.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class FT14CryoPodTest : GameTest
{
    [SidedDependency(Side.Server)] private SharedFT14CryoPodSystem _pods = default!;
    [SidedDependency(Side.Server)] private SharedPowerReceiverSystem _power = default!;

    private EntityUid _pod;
    private EntityUid _patient;

    [Test]
    public async Task PodIsStandaloneAndCanInsertAndEject()
    {
        await Server.WaitAssertion(() =>
        {
            _pod = SSpawn("FT14CryoPod");
            _patient = SSpawn("MobHuman");

            Assert.That(SEntMan.HasComponent<FT14CryoPodComponent>(_pod), Is.True);
            Assert.That(SEntMan.HasComponent<CryoPodComponent>(_pod), Is.False);
            Assert.That(SEntMan.HasComponent<AtmosDeviceComponent>(_pod), Is.False);
            Assert.That(SEntMan.HasComponent<ContainerAirComponent>(_pod), Is.False);
            Assert.That(SEntMan.HasComponent<ItemToggleComponent>(_pod), Is.False);

            var podComp = SEntMan.GetComponent<FT14CryoPodComponent>(_pod);
            Assert.That(_pods.TryInsertBody((_pod, podComp), _patient), Is.True);
            Assert.That(podComp.BodyContainer.ContainedEntity, Is.EqualTo(_patient));
            Assert.That(SEntMan.HasComponent<FT14InsideCryoPodComponent>(_patient), Is.True);
            Assert.That(SEntMan.HasComponent<InsideCryoPodComponent>(_patient), Is.False);

            Assert.That(_pods.TryEjectBody((_pod, podComp)), Is.True);
            Assert.That(podComp.BodyContainer.ContainedEntity, Is.Null);
        });

        await RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<FT14InsideCryoPodComponent>(_patient), Is.False);
        });
    }

    [Test]
    public async Task PoweredPodSurvivesClientStateApply()
    {
        await CreateTestMap();

        await Server.WaitPost(() =>
        {
            _pod = SSpawnAtPosition("FT14CryoPod", TestMap!.GridCoords);
            _power.SetNeedsPower(_pod, false);
        });

        await RunTicksSync(5);
        await RunUntilSynced();

        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<ApcPowerReceiverComponent>(_pod).Powered, Is.True);
            Assert.That(SEntMan.HasComponent<FT14ActiveCryoPodComponent>(_pod), Is.True);
        });

        await Client.WaitAssertion(() =>
        {
            var cPod = ToClientUid(_pod);
            Assert.That(CEntMan.EntityExists(cPod), Is.True);
            Assert.That(CEntMan.HasComponent<FT14ActiveCryoPodComponent>(cPod), Is.True);

            var podComp = CComp<FT14CryoPodComponent>(cPod);
            Assert.That(podComp.BodyContainer, Is.Not.Null);
            Assert.That(podComp.BodyContainer.ContainedEntity, Is.Null);
        });
    }
}
