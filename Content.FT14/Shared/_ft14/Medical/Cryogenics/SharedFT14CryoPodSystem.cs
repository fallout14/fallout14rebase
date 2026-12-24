// Ported from nuclear-14 PR 1855 occupancy flow, without Wizden CryoPod or atmos
// Split from editing base-code components or systems
using Content.Shared.Administration.Logs;
using Content.Shared.Climbing.Systems;
using Content.Shared.Database;
using Content.Shared.DoAfter;
using Content.Shared.DragDrop;
using Content.Shared.Examine;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Power;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Shared._ft14.Medical.Cryogenics;

/// <summary>
/// Handles occupancy, power, and appearance for cryo pod
/// Treatment and the reagent UI stay on the server system
/// </summary>
public sealed partial class SharedFT14CryoPodSystem : EntitySystem
{
    [Dependency] private ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private ClimbSystem _climb = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPointLightSystem _light = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FT14CryoPodComponent, ComponentInit>(OnComponentInit);
        SubscribeLocalEvent<FT14CryoPodComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<FT14CryoPodComponent, CanDropTargetEvent>(OnCanDropTarget);
        SubscribeLocalEvent<FT14CryoPodComponent, DragDropTargetEvent>(OnDragDrop);
        SubscribeLocalEvent<FT14CryoPodComponent, FT14CryoPodDragFinished>(OnDragFinished);
        SubscribeLocalEvent<FT14CryoPodComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAlternativeVerbs);
        SubscribeLocalEvent<FT14CryoPodComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<FT14CryoPodComponent, ActivatableUIOpenAttemptEvent>(OnActivateUIAttempt);
        SubscribeLocalEvent<FT14CryoPodComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<FT14CryoPodComponent, EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<FT14CryoPodComponent, ExaminedEvent>(OnExamined);

        SubscribeLocalEvent<FT14InsideCryoPodComponent, EntGotRemovedFromContainerMessage>(OnInsideRemoved);
        SubscribeLocalEvent<FT14InsideCryoPodComponent, DownAttemptEvent>(OnDownAttempt);
        SubscribeLocalEvent<FT14InsideCryoPodComponent, Content.Shared.Temperature.BeforeHeatExchangeEvent>(OnBeforeHeatExchange);
    }

    private void OnComponentInit(Entity<FT14CryoPodComponent> ent, ref ComponentInit args)
    {
        ent.Comp.BodyContainer = _container.EnsureContainer<ContainerSlot>(ent, FT14CryoPodComponent.BodyContainerName);
        UpdateAppearance(ent);
    }

    private void OnMapInit(Entity<FT14CryoPodComponent> ent, ref MapInitEvent args)
    {
        if (_power.IsPowered(ent.Owner))
            SetPowered(ent, true);
        else
            UpdateAppearance(ent);
    }

    private void OnCanDropTarget(Entity<FT14CryoPodComponent> ent, ref CanDropTargetEvent args)
    {
        if (args.Handled)
            return;

        args.CanDrop = CanInsertBody(ent, args.Dragged, quiet: true);
        args.Handled = true;
    }

    private void OnDragDrop(Entity<FT14CryoPodComponent> ent, ref DragDropTargetEvent args)
    {
        if (!CanInsertBody(ent, args.Dragged, quiet: true))
            return;

        var doAfterArgs = new DoAfterArgs(
            EntityManager,
            args.User,
            ent.Comp.EntryDelay,
            new FT14CryoPodDragFinished(),
            ent,
            target: args.Dragged,
            used: ent)
        {
            BreakOnDamage = true,
            BreakOnMove = true,
            NeedHand = false,
        };

        _doAfter.TryStartDoAfter(doAfterArgs);
        args.Handled = true;
    }

    private void OnDragFinished(Entity<FT14CryoPodComponent> ent, ref FT14CryoPodDragFinished args)
    {
        if (args.Cancelled || args.Handled || args.Args.Target == null)
            return;

        if (TryInsertBody(ent, args.Args.Target.Value, args.User))
        {
            _adminLogger.Add(
                LogType.Action,
                LogImpact.Medium,
                $"{ToPrettyString(args.User)} inserted {ToPrettyString(args.Args.Target.Value)} into {ToPrettyString(ent.Owner)}");
        }

        args.Handled = true;
    }

    private void OnGetAlternativeVerbs(Entity<FT14CryoPodComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        if (ent.Comp.BodyContainer.ContainedEntity == null)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("ft14-reagent-cryo-pod-verb-occupant"),
            Category = VerbCategory.Eject,
            Priority = 1,
            Act = () => TryEjectBody(ent, user),
        });
    }

    private void OnPowerChanged(Entity<FT14CryoPodComponent> ent, ref PowerChangedEvent args)
    {
        if (Terminating(ent))
            return;

        // Newly created client entities apply component state before ComponentInit
        // Without this, error logs out the wazoo and client side load loops break the game
        // ApcPowerReceiver HandleState raises this event while BodyContainer is still unset
        // Appearance and FT14ActiveCryoPod already arrive in the same gamestate
        // Ghouls be breaking my shit
        if (_timing.ApplyingState)
            return;

        SetPowered(ent, args.Powered);
    }

    private void OnActivateUIAttempt(Entity<FT14CryoPodComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (ent.Comp.BodyContainer.ContainedEntity == args.User)
            args.Cancel();
    }

    private void OnInserted(Entity<FT14CryoPodComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == FT14CryoPodComponent.BodyContainerName)
            _ui.CloseUi(ent.Owner, FT14CryoPodUiKey.Key, args.Entity);

        RaiseContentsChanged(ent);
    }

    private void OnRemoved(Entity<FT14CryoPodComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == FT14CryoPodComponent.BodyContainerName)
            _ui.CloseUi(ent.Owner, FT14CryoPodUiKey.Key);

        RaiseContentsChanged(ent);
    }

    private void OnExamined(Entity<FT14CryoPodComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        using (args.PushGroup(nameof(FT14CryoPodComponent)))
        {
            if (ent.Comp.BodyContainer.ContainedEntity is { } patient)
                args.PushMarkup(Loc.GetString("ft14-reagent-cryo-pod-examine-occupied", ("patient", patient)));
            else
                args.PushMarkup(Loc.GetString("ft14-reagent-cryo-pod-examine-empty"));
        }
    }

    private void OnInsideRemoved(Entity<FT14InsideCryoPodComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        RemCompDeferred<FT14InsideCryoPodComponent>(ent);
    }

    private void OnDownAttempt(Entity<FT14InsideCryoPodComponent> ent, ref DownAttemptEvent args)
    {
        if (ent.Comp.LifeStage < ComponentLifeStage.Stopping)
            args.Cancel();
    }

    private void OnBeforeHeatExchange(Entity<FT14InsideCryoPodComponent> ent, ref Content.Shared.Temperature.BeforeHeatExchangeEvent args)
    {
        // Pod is sealed and removes mob from atmos elements. Cooling is applied by the treatment cycle.
        args.HeatTransferModifier = 0f;
    }

    public bool TryInsertBody(Entity<FT14CryoPodComponent> ent, EntityUid target, EntityUid? user = null, bool quiet = false)
    {
        if (!CanInsertBody(ent, target, quiet))
            return false;

        var xform = Transform(target);
        _container.Insert((target, xform), ent.Comp.BodyContainer);
        EnsureComp<FT14InsideCryoPodComponent>(target);
        _standing.Stand(target, force: true);
        UpdateAppearance(ent);
        return true;
    }

    public bool CanInsertBody(Entity<FT14CryoPodComponent> ent, EntityUid target, bool quiet = false)
    {
        if (ent.Comp.BodyContainer.ContainedEntity != null)
            return false;

        return HasComp<MobStateComponent>(target);
    }

    public bool TryEjectBody(Entity<FT14CryoPodComponent> ent, EntityUid? user = null, bool quiet = false)
    {
        if (!CanEjectBody(ent, quiet))
            return false;

        var ejected = EjectBody(ent);
        if (ejected != null && user != null)
        {
            _adminLogger.Add(
                LogType.Action,
                LogImpact.Medium,
                $"{ToPrettyString(ejected.Value)} ejected from {ToPrettyString(ent.Owner)} by {ToPrettyString(user.Value)}");
        }

        return ejected != null;
    }

    public bool CanEjectBody(Entity<FT14CryoPodComponent> ent, bool quiet = false)
    {
        return ent.Comp.BodyContainer.ContainedEntity is { Valid: true };
    }

    /// <summary>
    /// Removes the contained patient, if any. gtfo of my pod
    /// </summary>
    public EntityUid? EjectBody(Entity<FT14CryoPodComponent> ent)
    {
        if (ent.Comp.BodyContainer.ContainedEntity is not { Valid: true } contained)
            return null;

        _container.Remove(contained, ent.Comp.BodyContainer);

        if (HasComp<KnockedDownComponent>(contained) || _mobState.IsIncapacitated(contained))
            _standing.Down(contained);
        else
            _standing.Stand(contained);

        _climb.ForciblySetClimbing(contained, ent);
        UpdateAppearance(ent);
        return contained;
    }

    private void SetPowered(Entity<FT14CryoPodComponent> ent, bool powered)
    {
        if (powered)
        {
            EnsureComp<FT14ActiveCryoPodComponent>(ent);
            ent.Comp.NextUpdateTime = _timing.CurTime + TimeSpan.FromSeconds(ent.Comp.TransferTime);
        }
        else
        {
            RemComp<FT14ActiveCryoPodComponent>(ent);
            _ui.CloseUi(ent.Owner, FT14CryoPodUiKey.Key);
        }

        UpdateAppearance(ent);
    }

    public void UpdateAppearance(Entity<FT14CryoPodComponent> ent)
    {
        TryAssignBodyContainer(ent);

        // Container state and power events can arrive before ComponentInit assigns BodyContainer
        var occupied = ent.Comp.BodyContainer?.ContainedEntity != null;
        var powered = HasComp<FT14ActiveCryoPodComponent>(ent);

        if (_light.TryGetLight(ent.Owner, out var light))
            _light.SetEnabled(ent.Owner, powered && occupied, light);

        _appearance.SetData(ent, FT14CryoPodVisuals.Occupied, occupied);
        _appearance.SetData(ent, FT14CryoPodVisuals.Powered, powered);
    }

    /// <summary>
    /// Assigns <see cref="FT14CryoPodComponent.BodyContainer"/> if the slot already exists.
    /// Safe to call before <see cref="ComponentInit"/>, when the prototype container is present
    /// Client breaks without this when loading in certain use cases
    /// </summary>
    private void TryAssignBodyContainer(Entity<FT14CryoPodComponent> ent)
    {
        if (ent.Comp.BodyContainer != null)
            return;

        if (_container.TryGetContainer(ent.Owner, FT14CryoPodComponent.BodyContainerName, out var container)
            && container is ContainerSlot slot)
        {
            ent.Comp.BodyContainer = slot;
        }
    }

    private void RaiseContentsChanged(Entity<FT14CryoPodComponent> ent)
    {
        var ev = new FT14CryoPodContentsChangedEvent();
        RaiseLocalEvent(ent, ref ev);
        UpdateAppearance(ent);
    }

    [Serializable, NetSerializable]
    public sealed partial class FT14CryoPodDragFinished : SimpleDoAfterEvent;
}
