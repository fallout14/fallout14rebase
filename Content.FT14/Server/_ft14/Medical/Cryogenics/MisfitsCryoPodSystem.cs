// Ported from nuclear-14 PR 1855 treatment / UI cycle onto Wizden chemistry and health analyzer APIs.
using Content.Shared._ft14.Medical.Cryogenics;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Medical.HealthAnalyzer;
using Content.Shared.Temperature.Components;
using Content.Shared.Temperature.Systems;
using Content.Shared.UserInterface;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._ft14.Medical.Cryogenics;

/// <summary>
/// Runs reagent injection and cooling for occupied reagent cryo pods, and pushes the chamber UI state.
/// </summary>
public sealed partial class MisfitsCryoPodSystem : EntitySystem
{
    [Dependency] private BloodstreamSystem _bloodstream = default!;
    [Dependency] private HealthAnalyzerSystem _healthAnalyzer = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private ReactiveSystem _reactive = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private SharedTemperatureSystem _temperature = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MisfitsCryoPodComponent, AfterActivatableUIOpenEvent>(OnActivateUI);
        SubscribeLocalEvent<MisfitsCryoPodComponent, MisfitsCryoPodContentsChangedEvent>(OnContentsChanged);
        SubscribeLocalEvent<MisfitsCryoPodComponent, MisfitsCryoPodDepositReagentMessage>(OnDeposit);
        SubscribeLocalEvent<MisfitsCryoPodComponent, MisfitsCryoPodSetTransferAmountMessage>(OnSetTransferAmount);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var curTime = _timing.CurTime;
        var metaQuery = GetEntityQuery<MetaDataComponent>();
        var query = EntityQueryEnumerator<MisfitsActiveCryoPodComponent, MisfitsCryoPodComponent>();

        while (query.MoveNext(out var uid, out _, out var pod))
        {
            metaQuery.TryGetComponent(uid, out var meta);
            if (curTime < pod.NextUpdateTime + _metaData.GetPauseTime(uid, meta))
                continue;

            pod.NextUpdateTime = curTime + TimeSpan.FromSeconds(pod.TransferTime);
            ProcessCycle((uid, pod));
            PushState((uid, pod));
        }
    }

    private void OnActivateUI(Entity<MisfitsCryoPodComponent> ent, ref AfterActivatableUIOpenEvent args)
    {
        PushState(ent);
    }

    private void OnContentsChanged(Entity<MisfitsCryoPodComponent> ent, ref MisfitsCryoPodContentsChangedEvent args)
    {
        PushState(ent);
    }

    private void OnDeposit(Entity<MisfitsCryoPodComponent> ent, ref MisfitsCryoPodDepositReagentMessage args)
    {
        if (TryDepositReagent(ent, args.ReagentId, args.Amount))
            PushState(ent);
    }

    private void OnSetTransferAmount(Entity<MisfitsCryoPodComponent> ent, ref MisfitsCryoPodSetTransferAmountMessage args)
    {
        if (!TrySetTransferAmount(ent, args.Amount))
            return;

        PushState(ent);
    }

    public bool TryDepositReagent(Entity<MisfitsCryoPodComponent> ent, string reagentId, FixedPoint2 amount)
    {
        if (!CanDepositReagent(ent, reagentId, amount, out var beakerSoln, out var beakerSolution, out var chamberSolution))
            return false;

        var transfer = FixedPoint2.Min(amount, beakerSolution.GetTotalPrototypeQuantity(reagentId));
        transfer = FixedPoint2.Min(transfer, chamberSolution.AvailableVolume);
        if (transfer <= FixedPoint2.Zero)
            return false;

        _solution.RemoveReagent(beakerSoln, reagentId, transfer);
        _solution.TryAddReagent(ent.Comp.ChamberSolution!.Value, reagentId, transfer, out _);
        return true;
    }

    public bool CanDepositReagent(
        Entity<MisfitsCryoPodComponent> ent,
        string reagentId,
        FixedPoint2 amount,
        out Entity<SolutionComponent> beakerSoln,
        out Solution beakerSolution,
        out Solution chamberSolution)
    {
        beakerSoln = default;
        beakerSolution = default!;
        chamberSolution = default!;

        if (amount <= FixedPoint2.Zero || string.IsNullOrWhiteSpace(reagentId))
            return false;

        var beaker = _itemSlots.GetItemOrNull(ent.Owner, ent.Comp.BeakerSlotId);
        if (beaker is not { } beakerUid
            || !_solution.TryGetFitsInDispenser((beakerUid, null, null), out var resolvedBeaker, out var resolvedBeakerSolution)
            || resolvedBeaker is not { } beakerEntity)
        {
            return false;
        }

        if (!_solution.ResolveSolution(ent.Owner, ent.Comp.SolutionName, ref ent.Comp.ChamberSolution, out var resolvedChamber))
            return false;

        if (resolvedBeakerSolution.GetTotalPrototypeQuantity(reagentId) <= FixedPoint2.Zero
            || resolvedChamber.AvailableVolume <= FixedPoint2.Zero)
        {
            return false;
        }

        beakerSoln = beakerEntity;
        beakerSolution = resolvedBeakerSolution;
        chamberSolution = resolvedChamber;
        return true;
    }

    public bool TrySetTransferAmount(Entity<MisfitsCryoPodComponent> ent, FixedPoint2 amount)
    {
        if (!CanSetTransferAmount(ent, amount))
            return false;

        var clamped = FixedPoint2.Clamp(amount, ent.Comp.MinTransferAmount, ent.Comp.MaxTransferAmount);
        if (ent.Comp.TransferAmount.Equals(clamped))
            return true;

        ent.Comp.TransferAmount = clamped;
        Dirty(ent);
        return true;
    }

    public bool CanSetTransferAmount(Entity<MisfitsCryoPodComponent> ent, FixedPoint2 amount)
    {
        return amount > FixedPoint2.Zero;
    }

    private void ProcessCycle(Entity<MisfitsCryoPodComponent> ent)
    {
        var patient = ent.Comp.BodyContainer.ContainedEntity;
        if (patient is not { } patientUid)
            return;

        if (!_solution.ResolveSolution(ent.Owner, ent.Comp.SolutionName, ref ent.Comp.ChamberSolution, out var solution))
            return;

        var chamber = ent.Comp.ChamberSolution!.Value;

        if (solution.Volume > FixedPoint2.Zero && TryComp<BloodstreamComponent>(patientUid, out var bloodstream))
        {
            var toInject = _solution.SplitSolution(chamber, FixedPoint2.Min(ent.Comp.TransferAmount, solution.Volume));
            if (toInject.Volume > FixedPoint2.Zero)
            {
                _bloodstream.TryAddToBloodstream((patientUid, bloodstream), toInject);
                _reactive.DoEntityReaction(patientUid, toInject, ReactionMethod.Injection);
            }
        }

        if (!TryComp<TemperatureComponent>(patientUid, out var temperature))
            return;

        var diff = temperature.Temperature - ent.Comp.TargetTemperature;
        if (diff <= 0.5f)
            return;

        var coolant = solution.GetTotalPrototypeQuantity(ent.Comp.CoolantReagent).Float();
        var fraction = MathF.Min(
            ent.Comp.MaxCoolingFraction,
            ent.Comp.BaseCoolingFraction + coolant * ent.Comp.CoolingBoostPerUnit);
        var newTemp = MathF.Max(ent.Comp.TargetTemperature, temperature.Temperature - diff * fraction);
        _temperature.ChangeHeat(
            (patientUid, temperature),
            (newTemp - temperature.Temperature) * temperature.HeatCapacity,
            ignoreHeatResistance: true);
    }

    private void PushState(Entity<MisfitsCryoPodComponent> ent)
    {
        if (!_ui.IsUiOpen(ent.Owner, MisfitsCryoPodUiKey.Key))
            return;

        var patient = ent.Comp.BodyContainer.ContainedEntity;
        var patientTemp = 0f;
        if (patient is { } patientUid && TryComp<TemperatureComponent>(patientUid, out var temperature))
            patientTemp = temperature.Temperature;

        var healthScan = _healthAnalyzer.GetHealthAnalyzerUiState(patient, true);

        var patientReagents = Array.Empty<MisfitsCryoReagentReadout>();
        if (patient is { } patientForReagents
            && TryComp<BloodstreamComponent>(patientForReagents, out var patientBloodstream)
            && _solution.TryGetSolution(patientForReagents, patientBloodstream.BloodSolutionName, out _, out var chemSolution))
        {
            // Wizden keeps blood and drugs in one solution; list only what is not the patient's own blood.
            var drugs = new Solution();
            foreach (var (reagentId, quantity) in chemSolution.Contents)
            {
                var isBlood = false;
                foreach (var (bloodReagent, _) in patientBloodstream.BloodReferenceSolution.Contents)
                    isBlood |= bloodReagent.Prototype == reagentId.Prototype;

                if (!isBlood)
                    drugs.AddReagent(reagentId, quantity);
            }

            patientReagents = BuildReadouts(drugs);
        }

        var chamberMaxVol = FixedPoint2.Zero;
        var chamberReagents = Array.Empty<MisfitsCryoReagentReadout>();
        if (_solution.ResolveSolution(ent.Owner, ent.Comp.SolutionName, ref ent.Comp.ChamberSolution, out var chamberSolution))
        {
            chamberMaxVol = chamberSolution.MaxVolume;
            chamberReagents = BuildReadouts(chamberSolution);
        }

        var hasBeaker = false;
        var beakerName = string.Empty;
        var beakerMaxVol = FixedPoint2.Zero;
        var beakerReagents = Array.Empty<MisfitsCryoReagentReadout>();

        var beaker = _itemSlots.GetItemOrNull(ent.Owner, ent.Comp.BeakerSlotId);
        if (beaker is { } beakerUid
            && _solution.TryGetFitsInDispenser((beakerUid, null, null), out _, out var beakerSolution))
        {
            hasBeaker = true;
            beakerName = Name(beakerUid);
            beakerMaxVol = beakerSolution.MaxVolume;
            beakerReagents = BuildReadouts(beakerSolution);
        }

        var state = new MisfitsCryoPodBoundUserInterfaceState(
            healthScan,
            patientTemp,
            ent.Comp.TargetTemperature,
            patientReagents,
            chamberMaxVol,
            chamberReagents,
            hasBeaker,
            beakerName,
            beakerMaxVol,
            beakerReagents,
            ent.Comp.TransferAmount,
            ent.Comp.MinTransferAmount,
            ent.Comp.MaxTransferAmount);

        _ui.SetUiState(ent.Owner, MisfitsCryoPodUiKey.Key, state);
    }

    private MisfitsCryoReagentReadout[] BuildReadouts(Solution solution)
    {
        var readouts = new MisfitsCryoReagentReadout[solution.Contents.Count];
        for (var i = 0; i < solution.Contents.Count; i++)
        {
            var (reagentId, quantity) = solution.Contents[i];
            var proto = _prototype.Index<ReagentPrototype>(reagentId.Prototype);
            readouts[i] = new MisfitsCryoReagentReadout(
                reagentId.Prototype,
                proto.LocalizedName,
                proto.SubstanceColor,
                quantity);
        }

        return readouts;
    }
}
