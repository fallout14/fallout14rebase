// #OperatorExi Added - regression coverage: a gibbed robot must not drop organic organs.
#nullable enable
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Gibbing;
using Content.Shared.Nutrition.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._ft14;

public sealed class RobotGibTest : GameTest
{
    [SidedDependency(Side.Server)] private GibbingSystem _gibbing = default!;
    [SidedDependency(Side.Server)] private IPrototypeManager _proto = default!;

    private static readonly string[] RobotMobs =
    {
        "N14MobC27", "N14MobC27NCR", "N14MobC27BoS", "N14MobC27Integrator", "N14MobC27Assault", "N14MobC27Recon",
    };

    [Test]
    [TestCaseSource(nameof(RobotMobs))]
    public async Task GibbedC27DropsPositronicBrain(string mob)
    {
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var robot = SSpawnAtPosition(mob, TestMap!.GridCoords);
            var giblets = _gibbing.Gib(robot);

            var brains = giblets.Where(g => SEntMan.HasComponent<BrainComponent>(g)).ToList();
            Assert.That(brains, Has.Count.EqualTo(1), "A gibbed C-27 must drop exactly one brain.");

            var brain = brains[0];
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(brain).EntityPrototype?.ID, Is.EqualTo("F14OrganPositronicBrain"));
            Assert.That(SEntMan.HasComponent<EdibleComponent>(brain), Is.False, "The robot brain must not be food.");

            foreach (var giblet in giblets)
            {
                var id = SEntMan.GetComponent<MetaDataComponent>(giblet).EntityPrototype?.ID;
                Assert.That(id, Is.Not.EqualTo("OrganHumanBrain").And.Not.EqualTo("OrganHumanEyes"),
                    "A gibbed C-27 dropped a human organ.");
            }
        });
    }

    /// <summary>
    /// The IPC body has no gib threshold of its own, so this checks its brain at the prototype level.
    /// </summary>
    [Test]
    public async Task IpcBrainIsNotOrganic()
    {
        await Server.WaitAssertion(() =>
        {
            var appearance = _proto.Index<EntityPrototype>("F14AppearanceIPC");
            Assert.That(appearance.TryGetComponent<InitialBodyComponent>(out var body, SEntMan.ComponentFactory), Is.True);

            var brain = _proto.Index<EntityPrototype>(body!.Organs["Brain"]);
            Assert.That(brain.TryGetComponent<BrainComponent>(out _, SEntMan.ComponentFactory), Is.True);
            Assert.That(brain.TryGetComponent<EdibleComponent>(out _, SEntMan.ComponentFactory), Is.False);
        });
    }
}
