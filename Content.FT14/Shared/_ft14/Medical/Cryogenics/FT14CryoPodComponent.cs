// Ported from nuclear-14 PR 1855 (Vixting) and adapted to FT14 / Wizden APIs
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Content.Shared.MedicalScanner;
using Robust.Shared.Containers;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._ft14.Medical.Cryogenics;

/// <summary>
/// Non-atmos using reagent-driven cryo pod. Occupancy, power, and treatment live on this component;
/// </summary>
[RegisterComponent, NetworkedComponent]
[AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class FT14CryoPodComponent : Component
{

    public const string BodyContainerName = "scanner-body";

    [DataField]
    public string SolutionName = "cryoChamber";

    [ViewVariables]
    public Entity<SolutionComponent>? ChamberSolution;

    [DataField]
    public string BeakerSlotId = "beaker";

    [DataField]
    public string CoolantReagent = "Cryzine";

    [DataField]
    public float TransferTime = 1f;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    [AutoPausedField]
    public TimeSpan NextUpdateTime;

    [DataField, AutoNetworkedField]
    public FixedPoint2 TransferAmount = 2;

    [DataField]
    public FixedPoint2 MinTransferAmount = 0.1;

    [DataField]
    public FixedPoint2 MaxTransferAmount = 20;

    [DataField]
    public float TargetTemperature = 90f;

    [DataField]
    public float BaseCoolingFraction = 0.25f;

    [DataField]
    public float CoolingBoostPerUnit = 0.02f;

    [DataField]
    public float MaxCoolingFraction = 0.9f;

    /// <summary>
    /// Delay applied when inserting a mob into the pod, in seconds.
    /// </summary>
    [DataField]
    public float EntryDelay = 2f;

    /// <summary>
    /// Container for the patient. Created on init.
    /// </summary>
    [ViewVariables]
    public ContainerSlot BodyContainer = default!;
}

/// <summary>
/// Marker for a powered cryopod
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class FT14ActiveCryoPodComponent : Component;

/// <summary>
/// Applied to a mob while it is inside the pod
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class FT14InsideCryoPodComponent : Component
{
    [ViewVariables]
    public System.Numerics.Vector2 PreviousOffset;
}

[Serializable, NetSerializable]
public enum FT14CryoPodVisuals : byte
{
    Occupied,
    Powered,
}

[Serializable, NetSerializable]
public enum FT14CryoPodUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class FT14CryoReagentReadout
{
    public readonly string ReagentId;
    public readonly string Name;
    public readonly Color Color;
    public readonly FixedPoint2 Quantity;

    public FT14CryoReagentReadout(string reagentId, string name, Color color, FixedPoint2 quantity)
    {
        ReagentId = reagentId;
        Name = name;
        Color = color;
        Quantity = quantity;
    }
}

[Serializable, NetSerializable]
public sealed class FT14CryoPodBoundUserInterfaceState : BoundUserInterfaceState
{
    public readonly HealthAnalyzerUiState HealthScan;

    public readonly float PatientTemperature;
    public readonly float TargetTemperature;
    public readonly FT14CryoReagentReadout[] PatientReagents;

    public readonly FixedPoint2 ChamberMaxVolume;
    public readonly FT14CryoReagentReadout[] ChamberReagents;

    public readonly bool HasBeaker;
    public readonly string BeakerName;
    public readonly FixedPoint2 BeakerMaxVolume;
    public readonly FT14CryoReagentReadout[] BeakerReagents;

    public readonly FixedPoint2 TransferAmount;
    public readonly FixedPoint2 MinTransferAmount;
    public readonly FixedPoint2 MaxTransferAmount;

    public FT14CryoPodBoundUserInterfaceState(
        HealthAnalyzerUiState healthScan,
        float patientTemperature,
        float targetTemperature,
        FT14CryoReagentReadout[] patientReagents,
        FixedPoint2 chamberMaxVolume,
        FT14CryoReagentReadout[] chamberReagents,
        bool hasBeaker,
        string beakerName,
        FixedPoint2 beakerMaxVolume,
        FT14CryoReagentReadout[] beakerReagents,
        FixedPoint2 transferAmount,
        FixedPoint2 minTransferAmount,
        FixedPoint2 maxTransferAmount)
    {
        HealthScan = healthScan;
        PatientTemperature = patientTemperature;
        TargetTemperature = targetTemperature;
        PatientReagents = patientReagents;
        ChamberMaxVolume = chamberMaxVolume;
        ChamberReagents = chamberReagents;
        HasBeaker = hasBeaker;
        BeakerName = beakerName;
        BeakerMaxVolume = beakerMaxVolume;
        BeakerReagents = beakerReagents;
        TransferAmount = transferAmount;
        MinTransferAmount = minTransferAmount;
        MaxTransferAmount = maxTransferAmount;
    }
}

[Serializable, NetSerializable]
public sealed class FT14CryoPodDepositReagentMessage : BoundUserInterfaceMessage
{
    public readonly string ReagentId;
    public readonly FixedPoint2 Amount;

    public FT14CryoPodDepositReagentMessage(string reagentId, FixedPoint2 amount)
    {
        ReagentId = reagentId;
        Amount = amount;
    }
}

[Serializable, NetSerializable]
public sealed class FT14CryoPodSetTransferAmountMessage : BoundUserInterfaceMessage
{
    public readonly FixedPoint2 Amount;

    public FT14CryoPodSetTransferAmountMessage(FixedPoint2 amount)
    {
        Amount = amount;
    }
}

/// <summary>
/// Raised on the pod after a patient or beaker is inserted or removed so the UI can refresh properly
/// </summary>
[ByRefEvent]
public readonly record struct FT14CryoPodContentsChangedEvent;
