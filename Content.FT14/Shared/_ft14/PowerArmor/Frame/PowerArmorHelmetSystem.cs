// #Cythisiax Added - Power armour frame: helmet lamp and night vision granted to the pilot.
using Content.Shared._ft14.Overlays.Switchable;
using Content.Shared._ft14.WastelandMap;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Eye.Blinding.Systems;
using Content.Shared.Popups;
using Content.Shared.Toggleable;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;

namespace Content.Shared._ft14.PowerArmor.Frame;

/// <summary>
/// Gives the pilot the helmet's lamp toggle, tactical map, welding protection and night vision while a working helmet is
/// fitted. It does not subscribe to the frame events itself, <see cref="PowerArmorEnergySystem"/> calls
/// <see cref="Refresh"/> and <see cref="Revoke"/>.
/// Night vision: the pilot is not wearing the helmet, so the pilot gets a mob-vision SwitchableNightVision copied from
/// the helmet's one, and loses it again when the helmet goes or the pilot leaves.
/// </summary>
public sealed partial class PowerArmorHelmetSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private PowerArmorEnergySystem _energy = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private static readonly SoundSpecifier LightOnSound = new SoundPathSpecifier("/Audio/Items/flashlight_on.ogg");
    private static readonly SoundSpecifier LightOffSound = new SoundPathSpecifier("/Audio/Items/flashlight_off.ogg");

    public override void Initialize()
    {
        base.Initialize();

        // The action lives in the helmet's action container, so the event is raised on the helmet part.
        SubscribeLocalEvent<PowerArmorHelmetLightComponent, ToggleActionEvent>(OnToggleLight);
        SubscribeLocalEvent<PowerArmorPilotComponent, GetEyeProtectionEvent>(OnPilotEyeProtection);
    }

    /// <summary>
    /// The pilot does not wear the helmet, so ask the fitted one to shield their eyes from welding.
    /// </summary>
    private void OnPilotEyeProtection(EntityUid uid, PowerArmorPilotComponent comp, GetEyeProtectionEvent args)
    {
        if (comp.Frame is { } frame && _energy.TryGetIntactPart(frame, PowerArmorPartSlot.Helmet, out var helmet))
            RaiseLocalEvent(helmet.Owner, args);
    }

    /// <summary>
    /// Makes the pilot's helmet actions match the fitted, intact helmet. Server only.
    /// </summary>
    public void Refresh(Entity<PowerArmorFrameComponent> frame, EntityUid? pilot)
    {
        if (_net.IsClient)
            return;

        if (pilot is not { } user)
        {
            TurnLightOff(frame);
            return;
        }

        var marker = EnsureComp<PowerArmorPilotActionsComponent>(user);
        marker.Frame = frame.Owner;

        EntityUid? wanted = _energy.TryGetIntactPart(frame.Owner, PowerArmorPartSlot.Helmet, out var helmet)
            ? helmet.Owner
            : null;

        if (marker.Helmet == wanted)
            return;

        RevokeHelmet(frame, user, marker);

        if (wanted is { } fitted)
            GrantHelmet(user, marker, fitted);
    }

    /// <summary>
    /// Takes the helmet actions and any night vision we added back from a pilot who left. Server only.
    /// </summary>
    public void Revoke(Entity<PowerArmorFrameComponent> frame, EntityUid pilot)
    {
        if (_net.IsClient || TerminatingOrDeleted(pilot))
            return;

        if (TryComp<PowerArmorPilotActionsComponent>(pilot, out var marker))
            RevokeHelmet(frame, pilot, marker);
    }

    /// <summary>
    /// Switches the helmet lamp off and clears the frame flag. Server only.
    /// </summary>
    public void TurnLightOff(Entity<PowerArmorFrameComponent> frame)
    {
        if (_net.IsClient)
            return;

        if (_energy.TryGetIntactPart(frame.Owner, PowerArmorPartSlot.Helmet, out var helmet))
            SetLamp(helmet.Owner, false, false);

        if (!frame.Comp.LightOn)
            return;

        frame.Comp.LightOn = false;
        Dirty(frame.Owner, frame.Comp);
    }

    private void GrantHelmet(EntityUid pilot, PowerArmorPilotActionsComponent marker, EntityUid helmet)
    {
        marker.Helmet = helmet;

        if (TryComp<PowerArmorHelmetLightComponent>(helmet, out var light)
            && _actions.AddAction(pilot, ref light.ActionEntity, light.Action, helmet))
        {
            marker.LightAction = light.ActionEntity;
            _actions.SetToggled(light.ActionEntity, false);
        }

        if (TryComp<WastelandMapActionComponent>(helmet, out var map))
        {
            var mapAction = map.ActionEntity;
            if (_actions.AddAction(pilot, ref mapAction, map.Action, helmet))
                marker.MapAction = mapAction;
        }

        if (TryComp<SwitchableNightVisionComponent>(helmet, out var helmetVision)
            && !HasComp<SwitchableNightVisionComponent>(pilot))
        {
            var vision = EnsureComp<SwitchableNightVisionComponent>(pilot);
            vision.IsEquipment = false;
            vision.Color = helmetVision.Color;
            vision.Tint = helmetVision.Tint;
            vision.Strength = helmetVision.Strength;
            vision.Noise = helmetVision.Noise;
            vision.DrawOverlay = helmetVision.DrawOverlay;
            vision.ActivateSound = helmetVision.ActivateSound;
            vision.DeactivateSound = helmetVision.DeactivateSound;
            Dirty(pilot, vision);
            marker.AddedNightVision = true;
        }

        if (TryComp<ThermalVisionComponent>(helmet, out var helmetThermal)
            && !HasComp<ThermalVisionComponent>(pilot))
        {
            var thermal = Factory.GetComponent<ThermalVisionComponent>();
            thermal.Color = helmetThermal.Color;
            thermal.DrawOverlay = helmetThermal.DrawOverlay;
            thermal.LightRadius = helmetThermal.LightRadius;
            thermal.PulseTime = helmetThermal.PulseTime;
            thermal.ToggleAction = helmetThermal.ToggleAction;
            thermal.ActivateSound = helmetThermal.ActivateSound;
            thermal.DeactivateSound = helmetThermal.DeactivateSound;
            AddComp(pilot, thermal);
            marker.AddedThermalVision = true;
        }
    }

    private void RevokeHelmet(Entity<PowerArmorFrameComponent> frame, EntityUid pilot, PowerArmorPilotActionsComponent marker)
    {
        if (marker.Helmet is { } old)
            SetLamp(old, false, false);

        if (frame.Comp.LightOn)
        {
            frame.Comp.LightOn = false;
            Dirty(frame.Owner, frame.Comp);
        }

        if (marker.LightAction is { } action)
            DropAction(pilot, action);

        if (marker.MapAction is { } openMap)
            DropAction(pilot, openMap);

        if (marker.Helmet is { } mapHelmet && !TerminatingOrDeleted(mapHelmet))
            _ui.CloseUi(mapHelmet, WastelandMapUiKey.Key, pilot);

        if (marker.AddedNightVision)
            RemComp<SwitchableNightVisionComponent>(pilot);

        if (marker.AddedThermalVision)
            RemComp<ThermalVisionComponent>(pilot);

        marker.Helmet = null;
        marker.LightAction = null;
        marker.MapAction = null;
        marker.AddedNightVision = false;
        marker.AddedThermalVision = false;
    }

    private void DropAction(EntityUid pilot, EntityUid action)
    {
        if (!Exists(action) || !TryComp<ActionComponent>(action, out var comp) || comp.AttachedEntity != pilot)
            return;

        _actions.RemoveAction(pilot, action);
    }

    /// <summary>
    /// Sets the lamp on one helmet: its PointLight and the toggle state of its action.
    /// </summary>
    private void SetLamp(EntityUid helmet, bool on, bool sound)
    {
        if (!TryComp<PowerArmorHelmetLightComponent>(helmet, out var light))
            return;

        if (_lights.TryGetLight(helmet, out var point) && point.Enabled != on)
        {
            _lights.SetEnabled(helmet, on, point);
            if (sound)
                _audio.PlayPvs(on ? LightOnSound : LightOffSound, helmet);
        }

        if (light.ActionEntity is { } action && Exists(action))
            _actions.SetToggled(action, on);
    }

    private void OnToggleLight(EntityUid uid, PowerArmorHelmetLightComponent comp, ToggleActionEvent args)
    {
        if (_net.IsClient || args.Handled)
            return;

        if (!TryComp<PowerArmorPartComponent>(uid, out var part)
            || part.Broken
            || part.Frame is not { } frameUid
            || !TryComp<PowerArmorFrameComponent>(frameUid, out var frame))
            return;

        var on = !frame.LightOn;
        if (on && !frame.Powered)
        {
            _popup.PopupEntity(Loc.GetString("pa-energy-light-no-power"), frameUid, args.Performer);
            return;
        }

        frame.LightOn = on;
        Dirty(frameUid, frame);
        SetLamp(uid, on, true);
        args.Handled = true;
    }
}
