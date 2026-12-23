// Ported from nuclear-14 PR 1855 occupancy flow, without Wizden CryoPod or atmos.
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
/// Handles occupancy, power, and appearance for reagent cryo pods.
/// Treatment and the reagent UI stay on the server system.
/// </summary>
public sealed partial class SharedMisfitsCryoPodSystem : EntitySystem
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

        SubscribeLocalEvent<MisfitsCryoPodComponent, ComponentInit>(OnComponentInit);
        SubscribeLocalEvent<MisfitsCryoPodComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MisfitsCryoPodComponent, CanDropTargetEvent>(OnCanDropTarget);
        SubscribeLocalEvent<MisfitsCryoPodComponent, DragDropTargetEvent>(OnDragDrop);
        SubscribeLocalEvent<MisfitsCryoPodComponent, MisfitsCryoPodDragFinished>(OnDragFinished);
        SubscribeLocalEvent<MisfitsCryoPodComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAlternativeVerbs);
        SubscribeLocalEvent<MisfitsCryoPodComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<MisfitsCryoPodComponent, ActivatableUIOpenAttemptEvent>(OnActivateUIAttempt);
        SubscribeLocalEvent<MisfitsCryoPodComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<MisfitsCryoPodComponent, EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<MisfitsCryoPodComponent, ExaminedEvent>(OnExamined);

        SubscribeLocalEvent<MisfitsInsideCryoPodComponent, EntGotRemovedFromContainerMessage>(OnInsideRemoved);
        SubscribeLocalEvent<MisfitsInsideCryoPodComponent, DownAttemptEvent>(OnDownAttempt);
        SubscribeLocalEvent<MisfitsInsideCryoPodComponent, Content.Shared.Temperature.BeforeHeatExchangeEvent>(OnBeforeHeatExchange);
    }

    private void OnComponentInit(Entity<MisfitsCryoPodComponent> ent, ref ComponentInit args)
    {
        ent.Comp.BodyContainer = _container.EnsureContainer<ContainerSlot>(ent, MisfitsCryoPodComponent.BodyContainerName);
        UpdateAppearance(ent);
    }

    private void OnMapInit(Entity<MisfitsCryoPodComponent> ent, ref MapInitEvent args)
    {
        if (_power.IsPowered(ent.Owner))
            SetPowered(ent, true);
        else
            UpdateAppearance(ent);
    }

    private void OnCanDropTarget(Entity<MisfitsCryoPodComponent> ent, ref CanDropTargetEvent args)
    {
        if (args.Handled)
            return;

        args.CanDrop = CanInsertBody(ent, args.Dragged, quiet: true);
        args.Handled = true;
    }

    private void OnDragDrop(Entity<MisfitsCryoPodComponent> ent, ref DragDropTargetEvent args)
    {
        if (!CanInsertBody(ent, args.Dragged, quiet: true))
            return;

        var doAfterArgs = new DoAfterArgs(
            EntityManager,
            args.User,
            ent.Comp.EntryDelay,
            new MisfitsCryoPodDragFinished(),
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

    private void OnDragFinished(Entity<MisfitsCryoPodComponent> ent, ref MisfitsCryoPodDragFinished args)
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

    private void OnGetAlternativeVerbs(Entity<MisfitsCryoPodComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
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

    private void OnPowerChanged(Entity<MisfitsCryoPodComponent> ent, ref PowerChangedEvent args)
    {
        if (Terminating(ent))
            return;

        SetPowered(ent, args.Powered);
    }

    private void OnActivateUIAttempt(Entity<MisfitsCryoPodComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (ent.Comp.BodyContainer.ContainedEntity == args.User)
            args.Cancel();
    }

    private void OnInserted(Entity<MisfitsCryoPodComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == MisfitsCryoPodComponent.BodyContainerName)
            _ui.CloseUi(ent.Owner, MisfitsCryoPodUiKey.Key, args.Entity);

        RaiseContentsChanged(ent);
    }

    private void OnRemoved(Entity<MisfitsCryoPodComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == MisfitsCryoPodComponent.BodyContainerName)
            _ui.CloseUi(ent.Owner, MisfitsCryoPodUiKey.Key);

        RaiseContentsChanged(ent);
    }

    private void OnExamined(Entity<MisfitsCryoPodComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        using (args.PushGroup(nameof(MisfitsCryoPodComponent)))
        {
            if (ent.Comp.BodyContainer.ContainedEntity is { } patient)
                args.PushMarkup(Loc.GetString("ft14-reagent-cryo-pod-examine-occupied", ("patient", patient)));
            else
                args.PushMarkup(Loc.GetString("ft14-reagent-cryo-pod-examine-empty"));
        }
    }

    private void OnInsideRemoved(Entity<MisfitsInsideCryoPodComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        RemCompDeferred<MisfitsInsideCryoPodComponent>(ent);
    }

    private void OnDownAttempt(Entity<MisfitsInsideCryoPodComponent> ent, ref DownAttemptEvent args)
    {
        if (ent.Comp.LifeStage < ComponentLifeStage.Stopping)
            args.Cancel();
    }

    private void OnBeforeHeatExchange(Entity<MisfitsInsideCryoPodComponent> ent, ref Content.Shared.Temperature.BeforeHeatExchangeEvent args)
    {
        // The sealed chamber keeps the patient off the room air. Cooling is applied by the treatment cycle.
        args.HeatTransferModifier = 0f;
    }

    public bool TryInsertBody(Entity<MisfitsCryoPodComponent> ent, EntityUid target, EntityUid? user = null, bool quiet = false)
    {
        if (!CanInsertBody(ent, target, quiet))
            return false;

        var xform = Transform(target);
        _container.Insert((target, xform), ent.Comp.BodyContainer);
        EnsureComp<MisfitsInsideCryoPodComponent>(target);
        _standing.Stand(target, force: true);
        UpdateAppearance(ent);
        return true;
    }

    public bool CanInsertBody(Entity<MisfitsCryoPodComponent> ent, EntityUid target, bool quiet = false)
    {
        if (ent.Comp.BodyContainer.ContainedEntity != null)
            return false;

        return HasComp<MobStateComponent>(target);
    }

    public bool TryEjectBody(Entity<MisfitsCryoPodComponent> ent, EntityUid? user = null, bool quiet = false)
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

    public bool CanEjectBody(Entity<MisfitsCryoPodComponent> ent, bool quiet = false)
    {
        return ent.Comp.BodyContainer.ContainedEntity is { Valid: true };
    }

    /// <summary>
    /// Removes the contained patient, if any.
    /// </summary>
    public EntityUid? EjectBody(Entity<MisfitsCryoPodComponent> ent)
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

    private void SetPowered(Entity<MisfitsCryoPodComponent> ent, bool powered)
    {
        if (powered)
        {
            EnsureComp<MisfitsActiveCryoPodComponent>(ent);
            ent.Comp.NextUpdateTime = _timing.CurTime + TimeSpan.FromSeconds(ent.Comp.TransferTime);
        }
        else
        {
            RemComp<MisfitsActiveCryoPodComponent>(ent);
            _ui.CloseUi(ent.Owner, MisfitsCryoPodUiKey.Key);
        }

        UpdateAppearance(ent);
    }

    public void UpdateAppearance(Entity<MisfitsCryoPodComponent> ent)
    {
        var occupied = ent.Comp.BodyContainer.ContainedEntity != null;
        var powered = HasComp<MisfitsActiveCryoPodComponent>(ent);

        if (_light.TryGetLight(ent.Owner, out var light))
            _light.SetEnabled(ent.Owner, powered && occupied, light);

        _appearance.SetData(ent, MisfitsCryoPodVisuals.Occupied, occupied);
        _appearance.SetData(ent, MisfitsCryoPodVisuals.Powered, powered);
    }

    private void RaiseContentsChanged(Entity<MisfitsCryoPodComponent> ent)
    {
        var ev = new MisfitsCryoPodContentsChangedEvent();
        RaiseLocalEvent(ent, ref ev);
        UpdateAppearance(ent);
    }

    [Serializable, NetSerializable]
    public sealed partial class MisfitsCryoPodDragFinished : SimpleDoAfterEvent;
}
