using Content.Shared._ft14.Medical.Cryogenics;
using Content.Shared.Containers.ItemSlots;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._ft14.Medical.Cryogenics;

[UsedImplicitly]
public sealed class FT14CryoPodBoundUserInterface : BoundUserInterface
{
    private const string BeakerSlotId = "beaker";

    private FT14CryoPodWindow? _window;

    public FT14CryoPodBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<FT14CryoPodWindow>();
        _window.OnDeposit += (reagentId, amount) => SendMessage(new FT14CryoPodDepositReagentMessage(reagentId, amount));
        _window.OnEject += () => SendMessage(new ItemSlotButtonPressedEvent(BeakerSlotId));
        _window.OnSetTransferAmount += amount => SendMessage(new FT14CryoPodSetTransferAmountMessage(amount));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is not FT14CryoPodBoundUserInterfaceState cryoState)
            return;

        _window?.UpdateState(cryoState);
    }
}
