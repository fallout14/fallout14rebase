// #Cythisiax Added - ported from fork Content.Server/NPC/Systems/NPCSystem.Followers.cs.
// The fork ran this as a partial of NPCSystem; here it is its own system so Wizden's NPCSystem stays untouched.
// Changes from the fork:
//  - the EE "Fire at will / Hold your fire" faction verbs (FriendlyOrderable) are not ported;
//  - EE AddFriendlyEntity is replaced by Wizden's faction-exception IgnoreEntity, which already stops the follower
//    targeting its commander;
//  - commander gunfire and hits are read from DamageChangedEvent on the victim (Wizden's projectile and hitscan
//    hit events are already claimed by other systems, and a component may subscribe to an event only once).
using System.Numerics;
using Content.Server.Chat.Systems;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared._ft14.Mountable;
using Content.Shared._ft14.Mountable.Components;
using Content.Shared._ft14.NPC;
using Content.Shared._ft14.NPC.Components;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared._ft14.Special;
using Content.Shared._ft14.Special.Prototypes;
using Content.Shared.Chat;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Pointing;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._ft14.NPC.Followers;

/// <summary>
/// Lets a player recruit friendly NPCs and give them follow / passive / hold / neutral orders.
/// </summary>
public sealed partial class FollowerSystem : EntitySystem
{
    [Dependency] private PowerArmorTargetSystem _powerArmor = default!;
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private NPCRetaliationSystem _npcRetaliation = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSpecialSystem _special = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private AwarenessNPCSystem _awareness = default!; // #Astra Added - a released follower's post is where it was released

    private const string IdleTimeKey = "IdleTime";
    private const string FollowIdleTargetKey = "FollowIdleTarget";
    private const string HoldPositionCompoundId = "HoldPositionCompound";
    private const float AutoHoldResumeRange = 3f;
    private const float NeutralDetectionInterval = 0.5f;
    private const float NeutralDetectionRange = 8f;

    private static readonly SpriteSpecifier OpenIcon = new SpriteSpecifier.Texture(new("/Textures/Interface/VerbIcons/open.svg.192dpi.png"));
    private static readonly SpriteSpecifier CloseIcon = new SpriteSpecifier.Texture(new("/Textures/Interface/VerbIcons/close.svg.192dpi.png"));

    private float _neutralDetectionAccumulator;
    private readonly List<EntityUid> _followersToHold = new();
    private readonly Dictionary<string, (string Follow, string Passive, string Neutral)> _compoundFamilies = new();

    public override void Initialize()
    {
        base.Initialize();

        BuildCompoundFamilies();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);

        SubscribeLocalEvent<GetVerbsEvent<Verb>>(AddFollowerVerbs);
        SubscribeLocalEvent<NpcFactionMemberComponent, DamageChangedEvent>(OnFactionMemberDamaged);
        SubscribeLocalEvent<FollowerCommanderComponent, DisarmedEvent>(OnCommanderDisarmed);
        SubscribeLocalEvent<FollowerCommanderComponent, AfterPointedAtEvent>(OnCommanderPointedAt);
        SubscribeLocalEvent<FollowerCommanderComponent, ComponentStartup>(OnCommanderStartup);
        SubscribeLocalEvent<RecruitedFollowerComponent, ComponentShutdown>(OnRecruitedFollowerShutdown);
        SubscribeLocalEvent<RecruitedFollowerComponent, MountMovementControlAttemptEvent>(OnFollowerMountMovementControlAttempt);
        SubscribeLocalEvent<FollowerAutoRecruitComponent, ComponentStartup>(OnFollowerAutoRecruitStartup);
        SubscribeNetworkEvent<IssueFollowerOrderMessage>(OnIssueFollowerOrder);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateFollowerNoPathTimeout(frameTime);
        UpdateAutoHeldFollowers();
        UpdateNeutralEscortDetection(frameTime);
        UpdateGridTeleports(frameTime);
    }

    /// <summary>
    /// True if the NPC is a recruited follower; proximity sleep keeps these awake.
    /// </summary>
    public bool IsFollower(EntityUid uid)
    {
        return HasComp<RecruitedFollowerComponent>(uid);
    }

    /// <summary>
    /// Called after a warper moves a follower along with its commander.
    /// </summary>
    public void OnFollowerWarped(EntityUid follower)
    {
        if (!TryComp<RecruitedFollowerComponent>(follower, out var recruited) ||
            !TryComp<HTNComponent>(follower, out var htn))
            return;

        if (recruited.WasAutoHeld)
            ApplyFollowerOrder(follower, recruited.Commander, htn, recruited, FollowerOrderType.Follow);
        else
            _htn.Replan(htn);
    }

    #region Updates

    private void UpdateFollowerNoPathTimeout(float frameTime)
    {
        var query = EntityQueryEnumerator<RecruitedFollowerComponent, HTNComponent>();
        while (query.MoveNext(out var follower, out var recruited, out _))
        {
            if (recruited.Order == FollowerOrderType.HoldPosition)
            {
                recruited.NoPathAccumulator = 0f;
                continue;
            }

            if (TryComp<NPCSteeringComponent>(follower, out var steering) && steering.Status == SteeringStatus.NoPath)
                recruited.NoPathAccumulator += frameTime;
            else
                recruited.NoPathAccumulator = 0f;

            if (recruited.NoPathAccumulator >= recruited.NoPathTimeoutSeconds)
                _followersToHold.Add(follower);
        }

        foreach (var follower in _followersToHold)
        {
            if (!TryComp<RecruitedFollowerComponent>(follower, out var recruited) ||
                !TryComp<HTNComponent>(follower, out var htn))
                continue;

            recruited.NoPathAccumulator = 0f;
            ApplyFollowerOrder(follower, recruited.Commander, htn, recruited, FollowerOrderType.HoldPosition);
            recruited.WasAutoHeld = true;
            _popup.PopupEntity(Loc.GetString("npc-follower-lost"), follower, recruited.Commander, PopupType.Small);
        }

        _followersToHold.Clear();
    }

    private void UpdateNeutralEscortDetection(float frameTime)
    {
        _neutralDetectionAccumulator += frameTime;
        if (_neutralDetectionAccumulator < NeutralDetectionInterval)
            return;
        _neutralDetectionAccumulator = 0f;

        var commanders = new Dictionary<EntityUid, (Vector2 Pos, NpcFactionMemberComponent? Faction)>();
        var followerQuery = EntityQueryEnumerator<RecruitedFollowerComponent>();
        while (followerQuery.MoveNext(out _, out var recruited))
        {
            if (recruited.Order != FollowerOrderType.Neutral || commanders.ContainsKey(recruited.Commander))
                continue;
            if (TerminatingOrDeleted(recruited.Commander))
                continue;
            TryComp<NpcFactionMemberComponent>(recruited.Commander, out var commanderFaction);
            commanders[recruited.Commander] = (_transform.GetWorldPosition(recruited.Commander), commanderFaction);
        }

        if (commanders.Count == 0)
            return;

        var handled = new HashSet<EntityUid>();
        var targetQuery = EntityQueryEnumerator<NpcFactionMemberComponent, MobStateComponent>();
        while (targetQuery.MoveNext(out var target, out var targetFaction, out _))
        {
            if (handled.Count == commanders.Count)
                break;
            if (!_mobState.IsAlive(target))
                continue;

            var targetPos = _transform.GetWorldPosition(target);

            foreach (var (commander, (commanderPos, commanderFaction)) in commanders)
            {
                if (handled.Contains(commander) || target == commander)
                    continue;
                if ((targetPos - commanderPos).Length() > NeutralDetectionRange)
                    continue;
                if (!IsEntityHostile((target, targetFaction), (commander, commanderFaction)))
                    continue;

                IssueNeutralEscortTarget(commander, target);
                handled.Add(commander);
            }
        }
    }

    private void UpdateAutoHeldFollowers()
    {
        var query = EntityQueryEnumerator<RecruitedFollowerComponent, HTNComponent>();
        while (query.MoveNext(out var follower, out var recruited, out var htn))
        {
            if (!recruited.WasAutoHeld || recruited.Order != FollowerOrderType.HoldPosition)
                continue;
            if (TerminatingOrDeleted(recruited.Commander))
                continue;

            var dist = (_transform.GetWorldPosition(follower) - _transform.GetWorldPosition(recruited.Commander)).Length();
            if (dist <= AutoHoldResumeRange)
                ApplyFollowerOrder(follower, recruited.Commander, htn, recruited, FollowerOrderType.Follow);
        }
    }

    private void UpdateGridTeleports(float frameTime)
    {
        var query = EntityQueryEnumerator<FollowerCommanderComponent>();
        while (query.MoveNext(out var commander, out var comp))
        {
            var commanderXform = Transform(commander);

            var newGrid = commanderXform.GridUid;
            if (newGrid != comp.LastKnownGrid)
            {
                var oldGrid = comp.LastKnownGrid;
                comp.LastKnownGrid = newGrid;

                if (oldGrid != null && newGrid != null)
                    comp.GridTeleportAccumulator = FollowerCommanderComponent.GridTeleportDelaySeconds;
            }

            if (comp.GridTeleportAccumulator <= 0f)
                continue;

            comp.GridTeleportAccumulator -= frameTime;
            if (comp.GridTeleportAccumulator > 0f)
                continue;

            comp.GridTeleportAccumulator = 0f;

            var commanderMapCoords = _transform.GetMapCoordinates(commander, commanderXform);
            var followerQuery = EntityQueryEnumerator<RecruitedFollowerComponent>();
            while (followerQuery.MoveNext(out var follower, out var recruited))
            {
                if (recruited.Commander != commander || recruited.Order == FollowerOrderType.HoldPosition)
                    continue;

                // The commander is riding this follower.
                if (commanderXform.ParentUid == follower)
                    continue;

                _transform.SetMapCoordinates(follower, commanderMapCoords);
            }
        }
    }

    #endregion

    #region Verbs and recruiting

    private void AddFollowerVerbs(GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.User == args.Target || HasComp<ActorComponent>(args.Target))
            return;

        if (!TryComp<HTNComponent>(args.Target, out var htn) ||
            !TryComp<NpcFactionMemberComponent>(args.Target, out var member))
            return;

        var target = args.Target;
        var user = args.User;

        if (TryComp<RecruitedFollowerComponent>(target, out var recruited))
        {
            if (recruited.Commander != user)
                return;

            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString("npc-order-stop-following-neutral"),
                Icon = CloseIcon,
                Act = () => StopFollowingUser(target, user, htn),
            });
            return;
        }

        if (!CanRecruitNeutralFollower(user, target, htn, member))
            return;

        var currentCount = GetFollowerCountForCommander(user);
        var maxCount = GetNeutralFollowerCapacity(user);

        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("npc-order-follow-neutral"),
            Message = Loc.GetString("npc-order-follow-neutral-count", ("current", currentCount), ("max", maxCount)),
            Icon = OpenIcon,
            Act = () => StartFollowingUser(target, user, htn),
        });
    }

    private bool CanRecruitNeutralFollower(EntityUid user, EntityUid target, HTNComponent htn, NpcFactionMemberComponent targetFaction)
    {
        if (!TryComp<NpcFactionMemberComponent>(user, out var userFaction))
            return false;

        if (GetFollowerCountForCommander(user) >= GetNeutralFollowerCapacity(user))
            return false;

        if (IsEntityHostile((target, targetFaction), (user, userFaction)) ||
            IsEntityHostile((user, userFaction), (target, targetFaction)))
            return false;

        return _compoundFamilies.ContainsKey(htn.RootTask.Task);
    }

    private void StartFollowingUser(EntityUid target, EntityUid user, HTNComponent htn)
    {
        if (HasComp<RecruitedFollowerComponent>(target))
            return;

        if (GetFollowerCountForCommander(user) >= GetNeutralFollowerCapacity(user))
        {
            _popup.PopupEntity(Loc.GetString("npc-order-follow-cap-reached"), target, user, PopupType.Small);
            return;
        }

        Recruit(target, user, htn);
        _popup.PopupEntity(Loc.GetString("npc-order-followed-neutral"), target, user, PopupType.Small);
        _chat.TrySendInGameICMessage(user, Loc.GetString("npc-order-response-recruit"), InGameICChatType.Speak, false);
    }

    private void OnFollowerAutoRecruitStartup(Entity<FollowerAutoRecruitComponent> ent, ref ComponentStartup args)
    {
        var commander = ent.Comp.Commander;
        RemCompDeferred<FollowerAutoRecruitComponent>(ent);

        if (TryComp<HTNComponent>(ent, out var htn))
            Recruit(ent, commander, htn);
    }

    private void Recruit(EntityUid follower, EntityUid commander, HTNComponent htn)
    {
        _npcFaction.IgnoreEntity(follower, commander);

        var recruited = EnsureComp<RecruitedFollowerComponent>(follower);
        recruited.Commander = commander;
        if (string.IsNullOrEmpty(recruited.OriginalRootTask))
            recruited.OriginalRootTask = htn.RootTask.Task;

        // #Cythisiax Fixed - followers path around or wait instead of smashing doors and walls to reach their owner
        recruited.OriginalNavSmash ??= htn.Blackboard.TryGetValue<bool>(NPCBlackboard.NavSmash, out var smash, EntityManager) && smash;
        htn.Blackboard.SetValue(NPCBlackboard.NavSmash, false);

        ApplyFollowerOrder(follower, commander, htn, recruited, FollowerOrderType.Follow);
        SetCoFollowerIgnores(follower, commander, true);
        UpdateCommanderFollowerCount(commander);
    }

    private void StopFollowingUser(EntityUid target, EntityUid user, HTNComponent htn)
    {
        if (!TryComp<RecruitedFollowerComponent>(target, out var recruited) || recruited.Commander != user)
            return;

        _npc.SleepNPC(target, htn);
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.FollowTarget);
        ClearFollowBlackboardState(htn);
        if (!string.IsNullOrEmpty(recruited.OriginalRootTask))
            htn.RootTask.Task = recruited.OriginalRootTask;
        if (recruited.OriginalNavSmash is { } smash) // #Cythisiax Added - hostile mobs get their smashing back
            htn.Blackboard.SetValue(NPCBlackboard.NavSmash, smash);

        SetCoFollowerIgnores(target, user, false);
        _npcFaction.UnignoreEntity(target, user);
        RemComp<RecruitedFollowerComponent>(target);
        _awareness.SetHome(target, htn); // #Astra Added - stay here. Without this it set off for where it was recruited until the next sleep sweep noticed.
        _htn.ForceReplan(htn); // #Astra Edited - the root changed, a plan made from the old root must not keep running
        _npc.WakeNPC(target, htn);
        _popup.PopupEntity(Loc.GetString("npc-order-stopped-following-neutral"), target, user, PopupType.Small);
    }

    private void OnRecruitedFollowerShutdown(Entity<RecruitedFollowerComponent> ent, ref ComponentShutdown args)
    {
        var commanderUid = ent.Comp.Commander;
        if (TerminatingOrDeleted(commanderUid) || !TryComp<FollowerCommanderComponent>(commanderUid, out var commander))
            return;

        if (commander.FollowerCount <= 1)
        {
            if (commander.InnateFollowerCapacity <= 0)
            {
                RemCompDeferred<FollowerCommanderComponent>(commanderUid);
                return;
            }

            commander.FollowerCount = 0;
            Dirty(commanderUid, commander);
            return;
        }

        commander.FollowerCount--;
        Dirty(commanderUid, commander);
    }

    private void OnFollowerMountMovementControlAttempt(Entity<RecruitedFollowerComponent> ent, ref MountMovementControlAttemptEvent args)
    {
        // Only the commander gets to steer a recruited mount.
        if (args.Rider != ent.Comp.Commander)
            args.Cancelled = true;
    }

    #endregion

    #region Orders

    [Dependency] private Robust.Shared.Timing.IGameTiming _ftOrderTiming = default!; // #Cythisiax Added
    private readonly Dictionary<EntityUid, TimeSpan> _lastOrderTime = new(); // #Cythisiax Added

    private void OnIssueFollowerOrder(IssueFollowerOrderMessage msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } commander)
            return;

        // #Cythisiax Fixed - cooldown so order spam can't force constant replans and chat lines
        var orderNow = _ftOrderTiming.CurTime;
        if (_lastOrderTime.TryGetValue(commander, out var lastOrder) && orderNow - lastOrder < TimeSpan.FromSeconds(1))
            return;
        _lastOrderTime[commander] = orderNow;

        var followers = new List<(EntityUid Uid, HTNComponent Htn, RecruitedFollowerComponent Recruited)>();
        var query = EntityQueryEnumerator<RecruitedFollowerComponent, HTNComponent>();
        while (query.MoveNext(out var uid, out var recruited, out var htn))
        {
            if (recruited.Commander == commander)
                followers.Add((uid, htn, recruited));
        }

        if (followers.Count == 0)
        {
            _popup.PopupEntity(Loc.GetString("npc-order-command-no-followers"), commander, commander, PopupType.Small);
            return;
        }

        foreach (var (uid, htn, recruited) in followers)
        {
            ApplyFollowerOrder(uid, commander, htn, recruited, msg.Order);
        }

        _chat.TrySendInGameICMessage(commander, Loc.GetString(GetFollowerOrderSpeech(msg.Order)), InGameICChatType.Speak, false);
        _popup.PopupEntity(Loc.GetString(GetFollowerOrderPopup(msg.Order)), commander, commander, PopupType.Small);
    }

    private void ApplyFollowerOrder(EntityUid target, EntityUid commander, HTNComponent htn, RecruitedFollowerComponent recruited, FollowerOrderType order)
    {
        recruited.Order = order;
        recruited.WasAutoHeld = false;
        _npc.SleepNPC(target, htn);
        ClearFollowBlackboardState(htn);

        htn.RootTask.Task = MapRootForFollowerOrder(recruited.OriginalRootTask, order);

        if (order is FollowerOrderType.Follow or FollowerOrderType.Passive or FollowerOrderType.Neutral)
            htn.Blackboard.SetValue(NPCBlackboard.FollowTarget, new EntityCoordinates(commander, Vector2.Zero));
        else
            htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.FollowTarget);

        _htn.ForceReplan(htn); // #Astra Edited - the root changed, a plan made from the old root must not keep running
        EnsureComp<InputMoverComponent>(target);

        // A ridden mount is steered by its rider, not its brain.
        if (TryComp<MountableComponent>(target, out var mountable) && mountable.RiderControlsMovement)
            return;

        _npc.WakeNPC(target, htn);
    }

    private void ClearFollowBlackboardState(HTNComponent htn)
    {
        htn.Blackboard.Remove<float>(IdleTimeKey);
        htn.Blackboard.Remove<EntityCoordinates>(FollowIdleTargetKey);
        htn.Blackboard.Remove<EntityUid>(NPCBlackboard.CurrentOrderedTarget);
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.MovementTarget);
        htn.Blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        htn.Blackboard.Remove<EntityUid>("Target");
        htn.Blackboard.Remove<EntityCoordinates>("TargetCoordinates");
        htn.Blackboard.Remove<PathResultEvent>("TargetPathfind");
        htn.Blackboard.Remove<PathResultEvent>(NPCBlackboard.PathfindKey);

        if (TryComp<FactionExceptionComponent>(htn.Owner, out var factionException) && factionException.Hostiles.Count > 0)
        {
            foreach (var hostile in new List<EntityUid>(factionException.Hostiles))
            {
                _npcFaction.DeAggroEntity((htn.Owner, factionException), hostile);
            }
        }
    }

    private string MapRootForFollowerOrder(string originalRootTask, FollowerOrderType order)
    {
        if (order == FollowerOrderType.HoldPosition)
            return HoldPositionCompoundId;

        if (!_compoundFamilies.TryGetValue(originalRootTask, out var family))
            return originalRootTask;

        return order switch
        {
            FollowerOrderType.Follow => family.Follow,
            FollowerOrderType.Passive => family.Passive,
            FollowerOrderType.Neutral => family.Neutral,
            _ => originalRootTask,
        };
    }

    private static string GetFollowerOrderPopup(FollowerOrderType order)
    {
        return order switch
        {
            FollowerOrderType.Passive => "npc-order-command-passive",
            FollowerOrderType.HoldPosition => "npc-order-command-hold-position",
            FollowerOrderType.Neutral => "npc-order-command-neutral",
            _ => "npc-order-command-follow",
        };
    }

    private static string GetFollowerOrderSpeech(FollowerOrderType order)
    {
        return order switch
        {
            FollowerOrderType.Passive => "npc-order-response-passive",
            FollowerOrderType.HoldPosition => "npc-order-response-hold-position",
            FollowerOrderType.Neutral => "npc-order-response-neutral",
            _ => "npc-order-response-follow",
        };
    }

    #endregion

    #region Compound families

    private void BuildCompoundFamilies()
    {
        _compoundFamilies.Clear();
        foreach (var proto in _prototypeManager.EnumeratePrototypes<HTNCompoundPrototype>())
        {
            if (proto.FollowerFollow == null)
                continue;

            var follow = proto.FollowerFollow;
            var entry = (follow, proto.FollowerPassive ?? follow, proto.FollowerNeutral ?? follow);

            _compoundFamilies[proto.ID] = entry;
            _compoundFamilies[entry.Item1] = entry;
            _compoundFamilies[entry.Item2] = entry;
            _compoundFamilies[entry.Item3] = entry;
        }
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<HTNCompoundPrototype>())
            BuildCompoundFamilies();
    }

    #endregion

    #region Commander counts

    private void OnCommanderStartup(Entity<FollowerCommanderComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.LastKnownGrid = Transform(ent.Owner).GridUid;
    }

    private void UpdateCommanderFollowerCount(EntityUid commander)
    {
        var count = GetFollowerCountForCommander(commander);
        var hasCommanderComponent = TryComp<FollowerCommanderComponent>(commander, out var component);

        if (count <= 0)
        {
            if (!hasCommanderComponent)
                return;

            if (component!.InnateFollowerCapacity <= 0)
            {
                RemCompDeferred<FollowerCommanderComponent>(commander);
                return;
            }

            if (component.FollowerCount == 0)
                return;

            component.FollowerCount = 0;
            Dirty(commander, component);
            return;
        }

        component ??= EnsureComp<FollowerCommanderComponent>(commander);
        if (component.FollowerCount == count)
            return;

        component.FollowerCount = count;
        Dirty(commander, component);
    }

    private int GetFollowerCountForCommander(EntityUid commander)
    {
        var count = 0;
        var query = EntityQueryEnumerator<RecruitedFollowerComponent>();
        while (query.MoveNext(out _, out var recruited))
        {
            if (recruited.Commander == commander)
                count++;
        }

        return count;
    }

    private int GetNeutralFollowerCapacity(EntityUid commander, FollowerCommanderComponent? component = null)
    {
        var charismaCapacity = GetCharismaFollowerCapacity(_special.GetEffective(commander, SpecialStat.Charisma), _special.GetTuning());
        var innateCapacity = Resolve(commander, ref component, false) ? component.InnateFollowerCapacity : 0;
        return charismaCapacity + innateCapacity;
    }

    private static int GetCharismaFollowerCapacity(int charisma, SpecialTuningPrototype tuning)
    {
        if (charisma < tuning.CharismaNeutralFollowerMinimum)
            return 0;

        return charisma - tuning.CharismaNeutralFollowerMinimum + 1;
    }

    #endregion

    #region Neutral escort

    private void OnFactionMemberDamaged(Entity<NpcFactionMemberComponent> ent, ref DamageChangedEvent args)
    {
        // the attacker can be gone before their shot lands
        if (!args.DamageIncreased || args.Origin is not { } origin || TerminatingOrDeleted(origin))
            return;

        // Hitscan damage names the gun as its origin; walk up to whoever is holding it.
        var attacker = _powerArmor.Occupant(origin); // a punch from power armour is its pilot's
        if (!HasComp<MobStateComponent>(attacker) && Transform(attacker).ParentUid is { Valid: true } holder)
            attacker = holder;

        // The commander was hurt: neutral followers go after the attacker.
        if (HasComp<FollowerCommanderComponent>(ent))
            IssueNeutralEscortTarget(ent, attacker);

        // A neutral follower was hurt by someone who isn't on its side.
        if (TryComp<RecruitedFollowerComponent>(ent, out var recruited) &&
            recruited.Order == FollowerOrderType.Neutral &&
            !(TryComp<RecruitedFollowerComponent>(attacker, out var attackerRecruited) &&
              attackerRecruited.Commander == recruited.Commander))
        {
            IssueNeutralEscortTarget(recruited.Commander, attacker);
        }

        // The commander hit something: neutral followers join in.
        if (attacker != ent.Owner && HasComp<FollowerCommanderComponent>(attacker))
            IssueNeutralEscortTarget(attacker, ent);
    }

    private void OnCommanderDisarmed(Entity<FollowerCommanderComponent> ent, ref DisarmedEvent args)
    {
        IssueNeutralEscortTarget(ent.Owner, args.Source);
    }

    private void OnCommanderPointedAt(Entity<FollowerCommanderComponent> ent, ref AfterPointedAtEvent args)
    {
        IssueNeutralEscortTarget(ent.Owner, args.Pointed);
    }

    private void IssueNeutralEscortTarget(EntityUid commander, EntityUid target)
    {
        target = _powerArmor.Occupant(target); // pointing at a frame means whoever is in it
        if (!HasComp<MobStateComponent>(target))
            return;

        var query = EntityQueryEnumerator<RecruitedFollowerComponent, HTNComponent>();
        while (query.MoveNext(out var follower, out var recruited, out var htn))
        {
            if (recruited.Commander != commander || recruited.Order != FollowerOrderType.Neutral)
                continue;

            SetNeutralEscortTarget(follower, commander, target, htn);
        }
    }

    private void SetNeutralEscortTarget(EntityUid follower, EntityUid commander, EntityUid target, HTNComponent htn)
    {
        if (target == follower || target == commander)
            return;
        if (TryComp<RecruitedFollowerComponent>(target, out var targetRecruited) && targetRecruited.Commander == commander)
            return;
        if (!_mobState.IsAlive(target))
            return;

        _npcFaction.AggroEntity(follower, target);
        htn.Blackboard.SetValue(NPCBlackboard.CurrentOrderedTarget, target);

        if (TryComp<NPCRetaliationComponent>(follower, out var retaliation))
            _npcRetaliation.TryRetaliate((follower, retaliation), target);
        else
            _htn.Replan(htn);
    }

    private void SetCoFollowerIgnores(EntityUid follower, EntityUid commander, bool ignore)
    {
        var query = EntityQueryEnumerator<RecruitedFollowerComponent>();
        while (query.MoveNext(out var other, out var recruited))
        {
            if (other == follower || recruited.Commander != commander)
                continue;

            if (ignore)
            {
                _npcFaction.IgnoreEntity(follower, other);
                _npcFaction.IgnoreEntity(other, follower);
            }
            else
            {
                _npcFaction.UnignoreEntity(follower, other);
                _npcFaction.UnignoreEntity(other, follower);
            }
        }
    }

    /// <summary>
    /// The fork's NpcFactionSystem.IsEntityHostile: hostile by faction, or by an explicit aggro exception.
    /// </summary>
    private bool IsEntityHostile(Entity<NpcFactionMemberComponent?> ent, Entity<NpcFactionMemberComponent?> other)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !Resolve(other, ref other.Comp, false))
            return false;

        var otherFactions = other.Comp.Factions; // RA0002: read into a local, then call
        foreach (var faction in ent.Comp.HostileFactions)
        {
            if (otherFactions.Contains(faction))
                return true;
        }

        if (!TryComp<FactionExceptionComponent>(ent, out var exception))
            return false;

        var hostiles = exception.Hostiles; // RA0002: read into a local, then call
        return hostiles.Contains(other);
    }

    #endregion
}
