using System.IO; // #Cythisiax Added - for reading the top of a map file
using System.Linq;
using System.Numerics;
using System.Threading.Tasks; // #Cythisiax Added
using Content.Server._ft14.MapRolls; // #Cythisiax Added
using Content.Server.Administration;
using Content.Server.Chat.Managers;
using Content.Server.Chat.Systems;
using Content.Server.Gravity;
using Content.Server.Warps;
using Content.Shared.Ghost; // #Cythisiax Added - so ghosts can be told apart from living players
using Content.Shared.Ghost.Components; // #Cythisiax Fixed - Wizden moved GhostComponent here
using Content.Shared.GameTicking; // #Cythisiax Added - forget which fixed maps were used when the round restarts
using Content.Shared._ft14.CCVar;
using Content.Shared._ft14.Expeditions;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack; // #Cythisiax Added - to peek at an expedition file before loading it
using Robust.Shared.Utility; // #Cythisiax Added - for the map file path type
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Popups;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
// #Cythisiax Removed - unused Serilog using


namespace Content.Server._ft14.Expeditions;

/// <summary>
/// Manages the full expedition lifecycle:
/// - BUI open/message handling for the chalkboard board
/// - Launch countdown with group detection
/// - Map loading from salvage YML files
/// - Expedition timer with popup warnings at 5min, 1min, 30sec
/// - Early return via exit point interaction
/// - Force extraction and map cleanup on expiry
/// </summary>
public sealed partial class N14ExpeditionSystem : EntitySystem // #Cythisiax Edited - partial (RA0049)
{
    [Dependency] private IChatManager _chatManager = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private QuickDialogSystem _quickDialog = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private MapRollSystem _mapRolls = default!; // #Cythisiax Added - random mobs and guns
    [Dependency] private IResourceManager _resources = default!; // #Cythisiax Added - peeks at map files so the wrong loader is not tried first
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private WarperSystem _warper = default!;

    // #Cythisiax Added - prototype ids as fields, literals are refused in calls (RA0033)
    private static readonly EntProtoId WarpMarkerProto = "N14ExpeditionWarpMarker";
    private static readonly EntProtoId ExitPointProto = "N14ExpeditionExitPoint";

    // #Cythisiax Added - boards whose expedition map is still being built over several ticks
    private readonly HashSet<EntityUid> _launchingBoards = new();
    // #Cythisiax Added - who chose to go down at each entrance, cleared when the launch ends
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _joinedByEntrance = new();
    // #Cythisiax Added - fixed expedition maps already played this round, each one is only used once a round
    private readonly HashSet<string> _usedFixedMaps = new();
    // #Cythisiax Added - sessions that already got the rescue hint, so it only shows once per session
    private readonly HashSet<N14ExpeditionSession> _rescueHinted = new();
    private bool _enabled;

    // #Misfits Tweak - Throttle session-timer scanning. Warnings fire at 10-min, 5-min, 1-min, 30-sec
    // intervals — sub-second resolution is unnecessary. Per-tick scan at 30 Hz is wasteful.
    private float _sessionScanAccumulator;
    private const float SessionScanInterval = 0.5f;
    // #Cythisiax Added - reads just the top of the file to see if it was saved as a whole map
    // rather than a lone grid. The header is only a few lines so this is cheap
    private bool IsSavedAsWholeMap(ResPath path)
    {
        if (!_resources.TryContentFileRead(path, out var stream))
            return false;

        using var reader = new StreamReader(stream);
        for (var i = 0; i < 20; i++)
        {
            var line = reader.ReadLine();
            if (line == null)
                break;

            var trimmed = line.Trim();
            if (trimmed.StartsWith("category:"))
                return trimmed.EndsWith("Map");

            // the header ended without saying, so let the normal order handle it
            if (trimmed.StartsWith("maps:") || trimmed.StartsWith("entities:"))
                break;
        }

        return false;
    }

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_config, ExpeditionCVars.Enabled, enabled => _enabled = enabled, true);
        // BUI events
        SubscribeLocalEvent<N14ExpeditionBoardComponent, AfterActivatableUIOpenEvent>(OnBoardOpened);
        SubscribeLocalEvent<N14ExpeditionBoardComponent, N14ExpeditionLaunchMessage>(OnLaunchMessage);
        SubscribeLocalEvent<N14ExpeditionBoardComponent, InteractHandEvent>(OnDirectEntranceInteracted);
        SubscribeLocalEvent<N14ExpeditionBoardComponent, ActivateInWorldEvent>(OnDirectEntranceActivated);
        SubscribeLocalEvent<N14ExpeditionBoardComponent, GetVerbsEvent<AlternativeVerb>>(OnDirectEntranceVerbs);

        // Return rope interaction (press E/click).
        SubscribeLocalEvent<N14ExpeditionExitComponent, ActivateInWorldEvent>(OnExitActivated);
        // Do not subscribe this system on MobStateComponent: SharedStunSystem
        // owns that directed component/event pair. The unrestricted event still
        // reaches every state change and is filtered to expedition members below.
        SubscribeLocalEvent<MobStateChangedEvent>(OnParticipantMobStateChanged);
        // #Cythisiax Added - forget the theme and hint bookkeeping when an expedition map goes away
        SubscribeLocalEvent<N14ExpeditionComponent, ComponentShutdown>(OnExpeditionShutdown);
        // #Cythisiax Added - a new round can use every fixed map again
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _usedFixedMaps.Clear());
    }

    // #Cythisiax Added - picks a fixed map from the pool, maps already played this round are skipped
    // If every map was used the pool starts over. Procedural maps were dropped in the Wizden port.
    private N14ExpeditionMapEntry PickExpeditionMap(N14ExpeditionDifficultyPrototype diff)
    {
        var fresh = diff.Maps.Where(m => m.Path != null && !_usedFixedMaps.Contains(m.Path.Value.ToString())).ToList();
        if (fresh.Count == 0)
        {
            foreach (var m in diff.Maps)
            {
                if (m.Path != null)
                    _usedFixedMaps.Remove(m.Path.Value.ToString());
            }
            fresh = diff.Maps.Where(m => m.Path != null).ToList();
        }

        var pick = _random.Pick(fresh.Count > 0 ? fresh : diff.Maps);
        if (pick.Path != null)
            _usedFixedMaps.Add(pick.Path.Value.ToString());
        return pick;
    }

    // #Cythisiax Added - clears the per map bookkeeping kept by this system
    private void OnExpeditionShutdown(EntityUid uid, N14ExpeditionComponent component, ComponentShutdown args)
    {
        foreach (var session in component.Sessions)
        {
            _rescueHinted.Remove(session);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;

        // --- Check pending launch countdowns on boards ---
        var boardQuery = EntityQueryEnumerator<N14ExpeditionBoardComponent, TransformComponent>();
        while (boardQuery.MoveNext(out var uid, out var board, out var xform))
        {
            // #Cythisiax Changed - skip boards still building their map, ExecuteLaunch clears the countdown when done
            if (board.PendingLaunchTime == null || _launchingBoards.Contains(uid))
                continue;

            if (now >= board.PendingLaunchTime.Value)
                ExecuteLaunch(uid, board, xform);
        }

        // --- Check active expedition session timers (multi-session) ---
        // #Misfits Tweak - Gate to 2 Hz; warnings fire at ≥30-second intervals so 0.5s granularity
        // is imperceptible. Avoids scanning all expedition maps every tick.
        _sessionScanAccumulator += frameTime;
        if (_sessionScanAccumulator >= SessionScanInterval)
        {
            _sessionScanAccumulator = 0f;
            // #Cythisiax Added - forget joined lists for entrances that no longer exist
            if (_joinedByEntrance.Count > 0)
            {
                foreach (var entrance in _joinedByEntrance.Keys.ToList())
                {
                    if (!Exists(entrance) || Deleted(entrance))
                        _joinedByEntrance.Remove(entrance);
                }
            }

            var expQuery = EntityQueryEnumerator<N14ExpeditionComponent>();
        while (expQuery.MoveNext(out var mapUid, out var expedition))
        {
            // Check each session's timer independently
            for (var i = expedition.Sessions.Count - 1; i >= 0; i--)
            {
                var session = expedition.Sessions[i];
                if (session.Finished)
                    continue;

                // A direct ladder traversal or external teleport can move a member
                // off-map without waiting for the expedition timer. Once nobody
                // from this session remains underground, complete and regenerate
                // on the next post-cooldown launch.
                session.Players.RemoveWhere(player =>
                    !Exists(player) || Deleted(player) || Transform(player).MapID != Transform(mapUid).MapID);
                if (session.Players.Count == 0)
                {
                    EndSession(mapUid, expedition, session);
                    continue;
                }

                var remaining = session.EndTime - now;

                // Chat-based time announcements at every 10-minute interval.
                var remainingMinutes = (int) remaining.TotalMinutes;
                if (remainingMinutes > 0
                    && remainingMinutes % 10 == 0
                    && session.LastChatWarningMinutes != remainingMinutes)
                {
                    session.LastChatWarningMinutes = remainingMinutes;
                    ChatAnnounceToSession(mapUid, session,
                        Loc.GetString("n14-expedition-chat-time",
                            ("minutes", remainingMinutes)));
                }

                // 5-minute warning (popup + chat)
                if (!session.Warned5Min && remaining <= TimeSpan.FromMinutes(5))
                {
                    session.Warned5Min = true;
                    var msg = Loc.GetString("n14-expedition-warning-5min");
                    AnnounceToSession(mapUid, session, msg);
                    ChatAnnounceToSession(mapUid, session, msg);
                }

                // 1-minute warning (popup + chat)
                if (!session.Warned1Min && remaining <= TimeSpan.FromMinutes(1))
                {
                    session.Warned1Min = true;
                    var msg = Loc.GetString("n14-expedition-warning-1min");
                    AnnounceToSession(mapUid, session, msg);
                    ChatAnnounceToSession(mapUid, session, msg);
                }

                // 30-second final warning (popup + chat)
                if (!session.Warned30Sec && remaining <= TimeSpan.FromSeconds(30))
                {
                    session.Warned30Sec = true;
                    var msg = Loc.GetString("n14-expedition-warning-30sec");
                    AnnounceToSession(mapUid, session, msg);
                    ChatAnnounceToSession(mapUid, session, msg);
                }

                // Time's up for this session — force extract only this group
                if (remaining <= TimeSpan.Zero)
                {
                    EndSession(mapUid, expedition, session);
                }
            }

            // If all sessions are finished, check if any players remain on the map.
            // If not, delete the map (it's orphaned).
            if (expedition.Sessions.All(s => s.Finished))
            {
                var mapXform = Transform(mapUid);
                var hasPlayers = false;

                // #Misfits Fix - scoped player check instead of full-server mob scan
                // Previously used EntityQueryEnumerator<MobStateComponent> which scanned
                // every mob on the entire server each frame — O(all mobs) lag source.
                // Now checks only active player sessions (typically <50 entities).
                foreach (var playerSession in _playerManager.Sessions)
                {
                    if (playerSession.AttachedEntity is not { } playerEnt)
                        continue;
                    // #Cythisiax Fixed - ghosts watching the map no longer keep it alive
                    if (HasComp<GhostComponent>(playerEnt))
                        continue;
                    if (Transform(playerEnt).MapID == mapXform.MapID)
                    {
                        hasPlayers = true;
                        break;
                    }
                }

                if (!hasPlayers)
                {
                    QueueDel(mapUid);
                }
            }
        }
        } // end if (_sessionScanAccumulator >= SessionScanInterval)

    }

    #region BUI Handlers

    /// <summary>
    /// Sends the current board state when a player opens the expedition UI.
    /// </summary>
    private void OnBoardOpened(EntityUid uid, N14ExpeditionBoardComponent board, AfterActivatableUIOpenEvent args)
    {
        UpdateBoardUi(uid, board);
    }

    /// <summary>
    /// Handles a player clicking "Launch Expedition" in the GUI.
    /// </summary>
    private void OnLaunchMessage(EntityUid uid, N14ExpeditionBoardComponent board, N14ExpeditionLaunchMessage args)
    {
        StartLaunchCountdown(uid, board, args.DifficultyId, args.Actor); // #Cythisiax Changed - the person who starts it is joined
    }

    private void OnDirectEntranceInteracted(
        EntityUid uid,
        N14ExpeditionBoardComponent board,
        InteractHandEvent args)
    {
        if (args.Handled || !board.DirectLaunch)
            return;
        OpenDirectLaunchPrompt(uid, board, args.User);
        args.Handled = true;
    }

    private void OnDirectEntranceActivated(
        EntityUid uid,
        N14ExpeditionBoardComponent board,
        ActivateInWorldEvent args)
    {
        if (args.Handled || !board.DirectLaunch)
            return;
        OpenDirectLaunchPrompt(uid, board, args.User);
        args.Handled = true;
    }

    private void OpenDirectLaunchPrompt(EntityUid entranceUid, N14ExpeditionBoardComponent entrance, EntityUid user)
    {
        if (!_enabled)
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-disabled"), entranceUid, user);
            return;
        }

        // #Cythisiax Added - a countdown is already running so this click joins or leaves instead of asking again
        if (entrance.PendingLaunchTime != null)
        {
            TryToggleJoin(entranceUid, entrance, user);
            return;
        }

        if (!_playerManager.TryGetSessionByEntity(user, out var playerSession))
            return;

        _quickDialog.OpenConfirmationDialog(
            playerSession,
            // #Cythisiax Changed - the helper on Wizden takes only a title, so the entrance name and the action share it
            MetaData(entranceUid).EntityName + ": " + Loc.GetString("n14-expedition-launch-button"),
            () =>
            {
                if (!Exists(entranceUid) || Deleted(entranceUid) || !Exists(user) || Deleted(user))
                    return;

                if (!Transform(user).Coordinates.TryDistance(
                        EntityManager,
                        Transform(entranceUid).Coordinates,
                        out var distance)
                    || distance > entrance.GatherRadius)
                {
                    _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-too-far"), entranceUid, user);
                    return;
                }

                TryStartDirectLaunch(entranceUid, entrance, user);
            },
            () => { });
    }

    private bool TryStartDirectLaunch(EntityUid entranceUid, N14ExpeditionBoardComponent entrance, EntityUid user)
    {
        if (!_enabled)
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-disabled"), entranceUid, user);
            return false;
        }

        // #Cythisiax Added - while the countdown runs another activation joins or leaves the group
        if (entrance.PendingLaunchTime != null)
        {
            if (_launchingBoards.Contains(entranceUid))
            {
                _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-opening"), entranceUid, user);
                return false;
            }

            return TryToggleJoin(entranceUid, entrance, user);
        }

        if (entrance.ActiveExpedition is { } active && Exists(active) && !Deleted(active))
        {
            return TryJoinActiveExpedition(entranceUid, active, user);
        }

        if (entrance.CooldownEnd is { } cooldownEnd && _timing.CurTime < cooldownEnd)
        {
            var minutes = Math.Max(1, (int) Math.Ceiling((cooldownEnd - _timing.CurTime).TotalMinutes));
            _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-cooldown", ("minutes", minutes)), entranceUid, user);
            return false;
        }

        entrance.ActiveExpedition = null;
        StartLaunchCountdown(entranceUid, entrance, entrance.DirectDifficultyId.Id, user); // #Cythisiax Changed - starter is joined
        return entrance.PendingLaunchTime != null;
    }

    // #Cythisiax Added - adds or removes a player from the group that will go down when the countdown ends
    private bool TryToggleJoin(EntityUid entranceUid, N14ExpeditionBoardComponent entrance, EntityUid user)
    {
        if (!HasComp<MobStateComponent>(user) || !_playerManager.TryGetSessionByEntity(user, out _))
            return false;

        // #Cythisiax Added - once the way down is being built the group is locked, so say so instead of pretending to join
        if (_launchingBoards.Contains(entranceUid))
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-opening"), entranceUid, user);
            return false;
        }

        if (!IsWithinRadius(user, Transform(entranceUid).Coordinates, entrance.GatherRadius))
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-too-far"), entranceUid, user);
            return false;
        }

        if (!_joinedByEntrance.TryGetValue(entranceUid, out var joined))
        {
            joined = new HashSet<EntityUid>();
            _joinedByEntrance[entranceUid] = joined;
        }

        if (joined.Remove(user))
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-leave"), entranceUid, user);
            return true;
        }

        joined.Add(user);
        _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-join"), entranceUid, user);
        return true;
    }

    // #Cythisiax Added - shared distance check for joining and for the final roster
    private bool IsWithinRadius(EntityUid ent, EntityCoordinates origin, float radius)
    {
        return Transform(ent).Coordinates.TryDistance(EntityManager, origin, out var distance)
               && distance <= radius;
    }

    /// <summary>
    /// An active surface entrance remains an entrance.  Latecomers join the
    /// existing session at its recorded safe hub; they never make a second map
    /// or restart its timer/encounter scaling.
    /// </summary>
    private bool TryJoinActiveExpedition(EntityUid entranceUid, EntityUid mapUid, EntityUid user)
    {
        if (!TryComp<N14ExpeditionComponent>(mapUid, out var expedition))
            return false;

        var session = expedition.Sessions.FirstOrDefault(candidate =>
            !candidate.Finished && candidate.SourceBoard == entranceUid && candidate.EndTime > _timing.CurTime);
        if (session == null)
        {
            _popup.PopupEntity(Loc.GetString("n14-expedition-entrance-busy"), entranceUid, user);
            return false;
        }

        // Do not duplicate a roster entry if somebody clicks the ladder after
        // their warp has already completed.
        if (session.Players.Contains(user))
            return true;

        if (!TeleportEntitySafely(user, session.EntryPoint))
            return false;

        session.Players.Add(user);
        var joined = Loc.GetString("n14-expedition-joined");
        _popup.PopupEntity(joined, user, user, PopupType.Medium);
        if (_playerManager.TryGetSessionByEntity(user, out var playerSession))
            _chatManager.DispatchServerMessage(playerSession, joined);
        return true;
    }

    private void OnDirectEntranceVerbs(
        EntityUid uid,
        N14ExpeditionBoardComponent board,
        GetVerbsEvent<AlternativeVerb> args)
    {
        if (!board.DirectLaunch || !args.CanAccess || !args.CanInteract)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            // #Cythisiax Changed - shows a join wording while a countdown is running
            Text = Loc.GetString(board.PendingLaunchTime != null ? "n14-expedition-join-verb" : "n14-expedition-launch-button"),
            Act = () => TryStartDirectLaunch(uid, board, user),
            ConfirmationPopup = true,
        });
    }

    #endregion

    #region Launch

    /// <summary>
    /// Starts a launch countdown. After the countdown, all mobs in range get teleported.
    /// </summary>
    private void StartLaunchCountdown(EntityUid boardUid, N14ExpeditionBoardComponent board, string difficultyId, EntityUid? starter = null) // #Cythisiax Changed - starter is joined automatically
    {
        if (!_enabled)
            return;

        // Block if busy or cooling down
        if (board.ActiveExpedition != null || board.PendingLaunchTime != null || _launchingBoards.Contains(boardUid)) // #Cythisiax Changed
            return;

        if (board.CooldownEnd != null && _timing.CurTime < board.CooldownEnd.Value)
            return;

        if (!_proto.TryIndex<N14ExpeditionDifficultyPrototype>(difficultyId, out var diff))
            return;

        if (diff.Maps.Count == 0)
            return;

        board.PendingDifficulty = difficultyId;
        board.PendingLaunchTime = _timing.CurTime + TimeSpan.FromSeconds(board.LaunchCountdownSeconds);
        board.CooldownEnd = null;
        Dirty(boardUid, board);

        // #Cythisiax Added - fresh group for this countdown with the starter already in it
        var joined = new HashSet<EntityUid>();
        if (starter is { } starterUid)
            joined.Add(starterUid);
        _joinedByEntrance[boardUid] = joined;

        // Popup + chat countdown notice to everyone near the board
        var countdownMsg = Loc.GetString("n14-expedition-countdown-start",
            ("seconds", (int) board.LaunchCountdownSeconds),
            ("tier", Loc.GetString(diff.Name)));
        AnnounceNearby(boardUid, board.GatherRadius, countdownMsg);
        ChatAnnounceNearby(boardUid, board.GatherRadius, countdownMsg);

        UpdateBoardUi(boardUid, board);
    }

    /// <summary>
    /// Fires when the countdown hits zero — loads a map (or reuses one) and teleports nearby mobs.
    /// If another board already rolled the same map path, adds a new session to the existing
    /// expedition instead of loading a duplicate.
    /// </summary>
    // #Cythisiax Added - runs the launch while the map builds over several ticks, then clears the countdown
    private async void ExecuteLaunch(EntityUid boardUid, N14ExpeditionBoardComponent board, TransformComponent boardXform)
    {
        if (!_launchingBoards.Add(boardUid))
            return;

        try
        {
            await ExecuteLaunchAsync(boardUid, board, boardXform);
        }
        catch (Exception e)
        {
            Log.Error($"Failed to launch expedition: {e}");
            if (Exists(boardUid) && !Deleted(boardUid))
                AnnounceNearby(boardUid, board.GatherRadius, Loc.GetString("n14-expedition-launch-failed"));
        }
        finally
        {
            _launchingBoards.Remove(boardUid);
            _joinedByEntrance.Remove(boardUid); // #Cythisiax Added - the joined group never outlives its launch
            if (Exists(boardUid) && !Deleted(boardUid))
            {
                board.PendingLaunchTime = null;
                board.PendingDifficulty = null;
                Dirty(boardUid, board);
                UpdateBoardUi(boardUid, board);
            }
        }
    }

    private async Task ExecuteLaunchAsync(EntityUid boardUid, N14ExpeditionBoardComponent board, TransformComponent boardXform)
    {
        Log.Info($"Attempting to execute expedition on Coords:{boardXform.Coordinates}");
        if (board.PendingDifficulty == null)
            return;

        if (!_proto.TryIndex<N14ExpeditionDifficultyPrototype>(board.PendingDifficulty, out var diff))
            return;

        if (diff.Maps.Count == 0)
            return;
        Log.Info($"Executing expedition");
        // Lock the expedition roster before generating a procedural map. This is
        // the authoritative party size for encounter scaling; late arrivals
        // cannot change a ruin that is already being generated.
        // #Cythisiax Changed - only people who chose to go, still existing, with a session and close by
        var nearby = new HashSet<Entity<MobStateComponent>>();
        if (_joinedByEntrance.TryGetValue(boardUid, out var joinedSet))
        {
            foreach (var joinedEnt in joinedSet)
            {
                if (!Exists(joinedEnt) || Deleted(joinedEnt)
                    || !TryComp<MobStateComponent>(joinedEnt, out var joinedMob)
                    || !_playerManager.TryGetSessionByEntity(joinedEnt, out _)
                    || !IsWithinRadius(joinedEnt, boardXform.Coordinates, board.GatherRadius))
                    continue;

                nearby.Add((joinedEnt, joinedMob));
            }
        }
        // #Cythisiax Added - nobody is standing close so quietly cancel before any map is made, no cooldown starts
        if (nearby.Count == 0)
        {
            Log.Info("Expedition launch cancelled because nobody was near the entrance.");
            return;
        }
        // Pick a random map entry from the difficulty pool
        var mapEntry = PickExpeditionMap(diff); // #Cythisiax Changed - fixed maps never repeat in one round
        var mapPath = mapEntry.Path?.ToString() ?? string.Empty;
        Log.Info($"mapPath chosen: {mapPath}");
        // Check if an existing expedition is already using this map path.
        // If so, add a new session to it instead of loading a duplicate.
        EntityUid existingMapUid = EntityUid.Invalid;
        N14ExpeditionComponent? existingExpedition = null;

        var expQuery = EntityQueryEnumerator<N14ExpeditionComponent>();
        while (expQuery.MoveNext(out var uid, out var exp))
        {
            if (exp.MapPath == mapPath && !exp.Sessions.All(s => s.Finished))
            {
                // Found an active expedition using this map — reuse it
                Log.Info($"Found existing expedition UID:{uid}");
                existingMapUid = uid;
                existingExpedition = exp;
                break;
            }
        }

        EntityUid mapUid;
        EntityUid gridUid;
        var createdMap = existingExpedition == null; // #Cythisiax Added - only a map this launch made may be deleted if nobody goes down

        // Either reuse the existing map or load a new one
        if (existingExpedition != null)
        {
            mapUid = existingMapUid;
            gridUid = existingExpedition.GridUid;
        }
        else
        {
            // #Cythisiax Changed - files saved as a whole map skip the grid loader, it always failed on them
            // and dumped a scary red error in the log even though the map then loaded fine
            if (mapEntry.Path != null
                     && !IsSavedAsWholeMap(mapEntry.Path.Value)
                     && _mapLoader.TryLoadGrid(mapEntry.Path.Value, out var gridMapResult, out var gridResult))
            {
                Log.Info($"Setting to dungeon grid found from mapEntry Path:{mapEntry.Path}");
                mapUid = gridMapResult.Value.Owner;
                gridUid = gridResult.Value.Owner;
            }
            else if (mapEntry.Path != null
                     && _mapLoader.TryLoadMap(mapEntry.Path.Value, out var mapResult, out var grids)
                     && grids is { Count: > 0 })
            {
                Log.Info($"Setting to dungeon map found from mapEntry Path:{mapEntry.Path}");
                mapUid = mapResult.Value.Owner;
                gridUid = grids.First().Owner;
            }
            else
            {
                AnnounceNearby(boardUid, board.GatherRadius,
                    Loc.GetString("n14-expedition-launch-failed"));
                return;
            }

            // #Cythisiax Added - random mobs and guns, has to be done before the map starts
            if (mapEntry.Path != null)
                _mapRolls.RollMap(mapUid, mapEntry.Path.Value);

            // Initialize fresh-loaded map.
            _mapSystem.InitializeMap(mapUid);

            _gravity.EnableGravity(gridUid);
        }
        // #Cythisiax Removed - misleading log line that printed on every launch
        // Majority-faction vote for the spawn point
        var defaultSpawn = ResolveFactionSpawn(mapEntry, nearby, gridUid);

        // #Cythisiax Added - generation takes a while so only take people who still exist and are still close
        // Party size used for scaling stays as it was gathered before generation.
        if (!Exists(boardUid) || Deleted(boardUid))
        {
            if (createdMap && Exists(mapUid) && !Deleted(mapUid))
                QueueDel(mapUid);
            return;
        }

        var stillHere = new List<Entity<MobStateComponent>>();
        foreach (var ent in nearby)
        {
            if (!Exists(ent.Owner) || Deleted(ent.Owner))
                continue;

            if (!Transform(ent.Owner).Coordinates.TryDistance(
                    EntityManager,
                    boardXform.Coordinates,
                    out var stillDistance)
                || stillDistance > board.GatherRadius)
                continue;

            stillHere.Add(ent);
        }

        // Mark this new session
        var expedition = EnsureComp<N14ExpeditionComponent>(mapUid);
        expedition.MapPath = mapPath;
        expedition.GridUid = gridUid;
        // Create new session for this board's group
        var session = new N14ExpeditionSession
        {
            SourceBoard = boardUid,
            ReturnPoint = boardXform.Coordinates,
            EntryPoint = defaultSpawn,
            EndTime = _timing.CurTime + TimeSpan.FromSeconds(diff.Duration),
            DifficultyId = board.PendingDifficulty,
        };
        Log.Info($"Expedition session: boardCoords: {boardXform.Coordinates} Difficulty: {board.PendingDifficulty}");
        // Track which entities belong to this session + teleport to per-faction hub positions
        // #Misfits Fix - Per-faction spawn: each player goes to their faction's hub, not all to center
        foreach (var ent in stillHere) // #Cythisiax Changed - only people who stayed close
        {

            var dest = defaultSpawn;
            if (TeleportEntitySafely(ent, dest))
                session.Players.Add(ent);
        }

        // #Cythisiax Added - nobody went down so throw away the map this launch made and leave no session or cooldown
        if (session.Players.Count == 0)
        {
            if (createdMap && Exists(mapUid) && !Deleted(mapUid))
                QueueDel(mapUid);
            return;
        }

        // #Misfits Fix - Re-register session, spawn exits, link board state
        expedition.Sessions.Add(session);

        if (existingExpedition == null)
            SpawnExitPoints(mapEntry, gridUid, mapUid);

        board.ActiveExpedition = mapUid;
        Dirty(boardUid, board);

        // Notify teleported players (popup + chat)
        var launchMsg = Loc.GetString("n14-expedition-launched",
            ("tier", Loc.GetString(diff.Name)));
        AnnounceToSession(mapUid, session, launchMsg);
        ChatAnnounceToSession(mapUid, session, launchMsg);
    }

    #endregion

    #region Expedition End

    /// <summary>
    /// Ends a single session on the expedition map. Only extracts that session's players
    /// back to their return point. Resets the source board. Map is deleted only when
    /// ALL sessions are finished AND no players remain.
    /// </summary>
    private void EndSession(EntityUid mapUid, N14ExpeditionComponent expedition, N14ExpeditionSession session)
    {
        if (session.Finished)
            return;

        session.Finished = true;

        // Announce extraction (popup + chat) to only this session's players
        var extractMsg = Loc.GetString("n14-expedition-extracting");
        AnnounceToSession(mapUid, session, extractMsg);
        ChatAnnounceToSession(mapUid, session, extractMsg);

        // Teleport only this session's players back to their return point
        ReturnSessionPlayers(mapUid, session);

        // Reset the source board so it can be used again
        if (TryComp<N14ExpeditionBoardComponent>(session.SourceBoard, out var board))
        {
            board.ActiveExpedition = null;
            board.CooldownEnd = _timing.CurTime + TimeSpan.FromSeconds(board.CooldownSeconds);
            Dirty(session.SourceBoard, board);
            UpdateBoardUi(session.SourceBoard, board);
        }
    }

    /// <summary>
    /// Teleports only the players in this session back to the return point.
    /// Also extracts nearby items/crates that don't belong to other sessions.
    /// </summary>
    private void ReturnSessionPlayers(EntityUid mapUid, N14ExpeditionSession session)
    {
        // Validate the return point still exists
        if (!Exists(session.ReturnPoint.EntityId) || Deleted(session.ReturnPoint.EntityId))
        {
            Log.Warning($"Session return point entity {session.ReturnPoint.EntityId} is gone — cannot extract.");
            return;
        }

        // #Misfits Fix - Resolve expedition map ID once; skip entities already extracted
        var expMapId = Transform(mapUid).MapID;

        // Teleport each registered player back
        var playersToReturn = session.Players.ToList();
        foreach (var uid in playersToReturn)
        {
            if (!Exists(uid) || Deleted(uid))
                continue;

            // Skip entities that have already left the expedition map (e.g. early exit)
            if (Transform(uid).MapID != expMapId)
                continue;

            TeleportEntitySafely(uid, session.ReturnPoint);
        }

        session.Players.Clear();
    }

    /// <summary>
    /// Moves an expedition participant through the same transport path as a
    /// normal ladder. The temporary destination marker lets WarperSystem carry
    /// a pulled person/crate and recruited followers to arbitrary coordinates.
    /// </summary>
    private bool TeleportEntitySafely(EntityUid uid, EntityCoordinates destination)
    {
        var marker = Spawn(WarpMarkerProto, destination);
        var warped = _warper.WarpEntityTo(uid, marker);
        QueueDel(marker);
        return warped;
    }

    /// <summary>
    /// Critical is recoverable inside an expedition.  A full death is not: move
    /// the body back through the source ladder immediately and remove it from
    /// the session so it cannot be stranded until the timer expires.
    /// </summary>
    private void OnParticipantMobStateChanged(MobStateChangedEvent args)
    {
        // #Cythisiax Added - the first time anyone in a session goes critical the living party hears they can drag them to the rope
        if (args.NewMobState == MobState.Critical)
        {
            TryShowRescueHint(args.Target);
            return;
        }

        if (args.NewMobState != MobState.Dead)
            return;

        var uid = args.Target;

        var expQuery = EntityQueryEnumerator<N14ExpeditionComponent>();
        while (expQuery.MoveNext(out var mapUid, out var expedition))
        {
            if (Transform(uid).MapID != Transform(mapUid).MapID)
                continue;

            var session = expedition.Sessions.FirstOrDefault(candidate =>
                !candidate.Finished && candidate.Players.Contains(uid));
            if (session == null)
                continue;

            if (TeleportEntitySafely(uid, session.ReturnPoint))
            {
                session.Players.Remove(uid);
                var extracted = Loc.GetString("n14-expedition-death-extracting");
                _popup.PopupEntity(extracted, uid, uid, PopupType.Medium);
                if (_playerManager.TryGetSessionByEntity(uid, out var playerSession))
                    _chatManager.DispatchServerMessage(playerSession, extracted);
            }

            if (session.Players.Count == 0)
                EndSession(mapUid, expedition, session);

            return;
        }
    }

    // #Cythisiax Added - one line to the living members of the session, shown once per session
    private void TryShowRescueHint(EntityUid downed)
    {
        if (!_playerManager.TryGetSessionByEntity(downed, out _))
            return;

        var expQuery = EntityQueryEnumerator<N14ExpeditionComponent>();
        while (expQuery.MoveNext(out var mapUid, out var expedition))
        {
            if (Transform(downed).MapID != Transform(mapUid).MapID)
                continue;

            var session = expedition.Sessions.FirstOrDefault(candidate =>
                !candidate.Finished && candidate.Players.Contains(downed));
            if (session == null)
                continue;

            if (!_rescueHinted.Add(session))
                return;

            var hint = Loc.GetString("n14-expedition-rescue-hint");
            foreach (var member in session.Players)
            {
                if (member == downed || !Exists(member) || Deleted(member))
                    continue;

                if (!TryComp<MobStateComponent>(member, out var memberState) || memberState.CurrentState != MobState.Alive)
                    continue;

                _popup.PopupEntity(hint, member, member, PopupType.Medium);
                if (_playerManager.TryGetSessionByEntity(member, out var memberSession))
                    _chatManager.DispatchServerMessage(memberSession, hint);
            }

            return;
        }
    }

    #endregion

    #region Exit Point (Early Return)

    /// <summary>
    /// Spawns random green-flare return markers across the expedition map.
    /// We sample 5-8 points from faction edge spawns so players can exit from
    /// multiple locations instead of walking back to a single entry location.
    /// </summary>
    private void SpawnExitPoints(N14ExpeditionMapEntry mapEntry, EntityUid gridUid, EntityUid mapUid)
    {
        // Keep all exits bound to this expedition map so each player returns to their own board session.
        void SpawnExitAt(Vector2 position)
        {
            Log.Info($"exit spawned at {position} for grid {gridUid}");
            var coords = new EntityCoordinates(gridUid, position);
            var exitUid = Spawn(ExitPointProto, coords);
            var exitComp = EnsureComp<N14ExpeditionExitComponent>(exitUid);
            exitComp.ExpeditionMap = mapUid;
        }

        if (mapEntry.FactionSpawns is { Count: > 0 })
        {
            var candidates = mapEntry.FactionSpawns.Select(s => s.Position).ToList();

            var minExits = Math.Min(5, candidates.Count);
            var maxExits = Math.Min(8, candidates.Count);
            var targetExits = maxExits > minExits
                ? _random.Next(minExits, maxExits + 1)
                : maxExits;

            for (var i = 0; i < targetExits && candidates.Count > 0; i++)
            {
                var idx = _random.Next(candidates.Count);
                var pos = candidates[idx];
                candidates.RemoveAt(idx);
                SpawnExitAt(pos);
            }

            return;
        }

        // #Cythisiax Added - fixed maps made by the expedition map kit bring their own exits, already placed on
        // open floor. Tie those to this expedition and skip the guessed spots, which could land inside rock.
        var ownExits = 0;
        var exitQuery = EntityQueryEnumerator<N14ExpeditionExitComponent, TransformComponent>();
        while (exitQuery.MoveNext(out _, out var ownExit, out var ownXform))
        {
            if (ownXform.GridUid != gridUid)
                continue;
            ownExit.ExpeditionMap = mapUid;
            ownExits++;
        }
        if (ownExits > 0)
            return;

        // Fallback for maps without faction spawn metadata: random subset of edge-ish offsets around origin.
        var fallback = new List<Vector2>
        {
            new(-25f, -25f),
            new(-25f, 0f),
            new(-25f, 25f),
            new(0f, -25f),
            new(0f, 25f),
            new(25f, -25f),
            new(25f, 0f),
            new(25f, 25f),
        };

        var fallbackCount = _random.Next(5, 9);
        for (var i = 0; i < fallbackCount && fallback.Count > 0; i++)
        {
            var idx = _random.Next(fallback.Count);
            var pos = fallback[idx];
            fallback.RemoveAt(idx);
            SpawnExitAt(pos);
        }
    }

    /// <summary>Returns a player through the rope to this session's surface entrance.</summary>
    private void OnExitActivated(EntityUid uid, N14ExpeditionExitComponent exit, ActivateInWorldEvent args)
    {
        if (args.Handled)
            return;

        if (exit.ExpeditionMap is not { } expeditionMap // #Cythisiax Fixed - CS1503, ExpeditionMap is nullable, unwrap it once
            || !TryComp<N14ExpeditionComponent>(expeditionMap, out var expedition))
            return;

        var session = expedition.Sessions.FirstOrDefault(candidate =>
            !candidate.Finished && candidate.Players.Contains(args.User));
        if (session == null || !Exists(session.SourceBoard) || Deleted(session.SourceBoard))
            return;

        if (!_warper.WarpEntityTo(args.User, session.SourceBoard))
            return;

        session.Players.Remove(args.User);
        var returnMsg = Loc.GetString("n14-expedition-returned");
        _popup.PopupEntity(returnMsg, args.User, args.User, PopupType.Medium);
        if (_playerManager.TryGetSessionByEntity(args.User, out var playerSession))
            _chatManager.DispatchServerMessage(playerSession, returnMsg);

        if (session.Players.Count == 0)
            EndSession(expeditionMap, expedition, session); // #Cythisiax Fixed - CS1503, non-null map uid

        args.Handled = true;
    }

    #endregion

    #region Announcements

    /// <summary>
    /// Shows a large popup to every player in the specific session.
    /// </summary>
    private void AnnounceToSession(EntityUid mapUid, N14ExpeditionSession session, string message)
    {
        foreach (var uid in session.Players)
        {
            if (Exists(uid) && !Deleted(uid) && HasComp<MobStateComponent>(uid))
            {
                _popup.PopupEntity(message, uid, uid, PopupType.LargeCaution);
            }
        }
    }

    /// <summary>
    /// Shows a large popup to every mob near a specific entity.
    /// </summary>
    private void AnnounceNearby(EntityUid originUid, float radius, string message)
    {
        var nearby = new HashSet<Entity<MobStateComponent>>();
        _lookup.GetEntitiesInRange(Transform(originUid).Coordinates, radius, nearby);

        foreach (var ent in nearby)
        {
            _popup.PopupEntity(message, ent, ent, PopupType.LargeCaution);
        }
    }

    /// <summary>
    /// Sends a server chat message to every player in the specific session.
    /// </summary>
    private void ChatAnnounceToSession(EntityUid mapUid, N14ExpeditionSession session, string message)
    {
        foreach (var uid in session.Players)
        {
            if (_playerManager.TryGetSessionByEntity(uid, out var playerSession))
                _chatManager.DispatchServerMessage(playerSession, message);
        }
    }

    /// <summary>
    /// Sends a server message to the chatbox of every player near a specific entity.
    /// Used for events near the board (countdown start, launch failed, etc.)
    /// so they appear in the chatbox, not just as a transient popup.
    /// </summary>
    private void ChatAnnounceNearby(EntityUid originUid, float radius, string message)
    {
        var nearby = new HashSet<Entity<MobStateComponent>>();
        _lookup.GetEntitiesInRange(Transform(originUid).Coordinates, radius, nearby);

        foreach (var ent in nearby)
        {
            if (_playerManager.TryGetSessionByEntity(ent, out var session))
                _chatManager.DispatchServerMessage(session, message);
        }
    }

    #endregion

    #region UI State

    /// <summary>
    /// Pushes the current board state to all open UIs.
    /// </summary>
    public void UpdateBoardUi(EntityUid boardUid, N14ExpeditionBoardComponent board)
    {
        if (!HasComp<UserInterfaceComponent>(boardUid))
            return;

        var tiers = new List<N14ExpeditionTierInfo>();

        foreach (var proto in _proto.EnumeratePrototypes<N14ExpeditionDifficultyPrototype>()
                     .OrderBy(p => p.SortOrder))
        {
            tiers.Add(new N14ExpeditionTierInfo(
                proto.ID,
                Loc.GetString(proto.Name),
                proto.Color,
                proto.Maps.Count,
                proto.Duration / 60f));
        }

        TimeSpan? expeditionEnd = null;
        if (board.ActiveExpedition != null
            && TryComp<N14ExpeditionComponent>(board.ActiveExpedition.Value, out var exp))
        {
            // Find the active session from this board (if any)
            var boardSession = exp.Sessions.FirstOrDefault(s => s.SourceBoard == boardUid && !s.Finished);
            if (boardSession != null)
            {
                expeditionEnd = boardSession.EndTime;
            }
        }

        var now = _timing.CurTime;
        var onCooldown = board.CooldownEnd != null && now < board.CooldownEnd.Value;

        var state = new N14ExpeditionBoardState(
            board.ActiveExpedition != null,
            expeditionEnd,
            board.PendingLaunchTime,
            tiers,
            onCooldown,
            onCooldown ? board.CooldownEnd : null);

        _ui.SetUiState(boardUid, N14ExpeditionBoardUiKey.Key, state);
    }

    #endregion

    #region Spawn Point Resolution

    /// <summary>
    /// Resolves spawn coordinates using majority-faction voting when the map
    /// defines faction spawn groups. All players (including minority factions)
    /// teleport to the winning faction's location.
    /// Falls back to grid origin if no faction data is defined for the map.
    /// </summary>
    private EntityCoordinates ResolveFactionSpawn(
        N14ExpeditionMapEntry mapEntry,
        HashSet<Entity<MobStateComponent>> nearby,
        EntityUid gridUid)
    {
        // No faction spawn data — use grid origin
        if (mapEntry.FactionSpawns is not { Count: > 0 })
            return new EntityCoordinates(gridUid, Vector2.Zero);

        // Count how many gathered mobs belong to each faction group.
        // Each mob is counted once, in the first matching group.
        var groupCounts = new int[mapEntry.FactionSpawns.Count];

        foreach (var mob in nearby)
        {
            for (var i = 0; i < mapEntry.FactionSpawns.Count; i++)
            {
                var group = mapEntry.FactionSpawns[i];

                if (_factions.IsMemberOfAny(
                        (mob.Owner, (NpcFactionMemberComponent?) null),
                        group.Factions))
                {
                    groupCounts[i]++;
                    break; // each mob counts toward at most one group
                }
            }
        }

        // The group with the most members wins; first group breaks ties.
        var bestIdx = 0;
        for (var i = 1; i < groupCounts.Length; i++)
        {
            if (groupCounts[i] > groupCounts[bestIdx])
                bestIdx = i;
        }

        return new EntityCoordinates(gridUid, mapEntry.FactionSpawns[bestIdx].Position);
    }

    #endregion
}
