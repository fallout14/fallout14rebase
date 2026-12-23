// #Cythisiax Added - ported from ColonialMarines14 (CMU) Content.CMU/Server/ZLevels/Core/CMUZLevelsSystem.cs @ 6b9050983c; see ATTRIBUTION.md
using System.Linq;
using Content.Server.GameTicking;
using Content.Server._ft14.Maps; // #Cythisiax Added - MapPreloadSystem
using Content.Server._ft14.MapRolls; // #Cythisiax Added
// #Cythisiax Commented - CMU planet ambient light (RMC day cycle) is not ported
using Content.Server._ft14.ZLevels.Weather;
using Content.Server.Station.Systems;
// #Cythisiax Commented - CMU ZLevelBuilding (ZAuthoredLevelComponent) is not ported
using Content.Shared._ft14.DayNightCycle; // #Cythisiax Added
using Content.Shared._ft14.ZLevels.Core;
using Content.Shared._ft14.ZLevels.Core.Components;
using Content.Shared._ft14.ZLevels.Core.EntitySystems;
using Content.Shared.Station.Components;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._ft14.ZLevels.Core;

public sealed partial class CMUZLevelsSystem : CMUSharedZLevelsSystem
{
    [Dependency] private MapSystem _map = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private MapPreloadSystem _mapPreload = default!; // #Cythisiax Added - lobby read ahead of the floor maps
    [Dependency] private MapRollSystem _mapRolls = default!; // #Cythisiax Added - random mobs and guns
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ServerStationSystem _station = default!; // #Cythisiax Edited - Wizden renamed the server StationSystem
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private CMUZLevelWeatherSystem _weather = default!;

    public CMUZLevelOpeningCache OpeningCache => _zOpeningCache;

    public override void Initialize()
    {
        base.Initialize();
        InitView();
        InitAudio();
        InitTransitionBudget();
        InitializeActivation();
        InitializeTopology();
        InitializeSupportActivation();
        // #Cythisiax Commented - InitializeMovementDeckQueries dropped with the dropship decks

        SubscribeLocalEvent<ExpandPvsEvent>(OnExpandOverheadEntityPvs);

        SubscribeLocalEvent<PostGameMapLoad>(OnGameMapLoad, after: [typeof(ServerStationSystem)]);
        SubscribeLocalEvent<CMUZLevelsNetworkComponent, EntityTerminatingEvent>(OnZNetworkTerminating);
    }

    private void OnZNetworkTerminating(Entity<CMUZLevelsNetworkComponent> ent, ref EntityTerminatingEvent args)
    {
        foreach (var mapUid in ent.Comp.ZLevels.Values)
        {
            if (mapUid is not { } map ||
                TerminatingOrDeleted(map) ||
                !TryComp(map, out CMUZLevelMapComponent? levelMap) ||
                levelMap.NetworkUid != ent.Owner)
            {
                continue;
            }

            RemComp<CMUZLevelMapComponent>(map);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateAudio();
        UpdateSupportActivation();

        if (!_zLevelsEnabled)
            return;

        UpdateZMovement(frameTime);
        UpdateView(frameTime);
    }

    public override void Shutdown()
    {
        ClearOverheadPvsStorage();
        base.Shutdown();
    }

    private void OnGameMapLoad(PostGameMapLoad ev)
    {
        // #Cythisiax Commented - CMU marked authored levels with ZAuthoredLevelComponent for its building system; not ported

        if (ev.GameMap.MapsAbove.Count == 0 && ev.GameMap.MapsBelow.Count == 0)
            return;

        var stationNetwork = CreateZNetwork();
        _meta.SetEntityName(stationNetwork, $"Station z-Network: {ev.GameMap.MapName}");

        var mainMap = _map.GetMap(ev.Map);
        Dictionary<EntityUid, int> dict = new();
        dict.Add(mainMap, 0);

        var stationsById = new Dictionary<string, EntityUid>(StringComparer.OrdinalIgnoreCase);
        var stations = new HashSet<EntityUid>();
        foreach (var grid in ev.Grids)
        {
            if (_station.GetOwningStation(grid) is not { } station)
                continue;

            stations.Add(station);
            if (TryComp<BecomesStationComponent>(grid, out var becomesStation))
                stationsById[becomesStation.Id] = station;
        }

        EntityManager.AddComponents(mainMap, ev.GameMap.ZLevelsComponentOverrides);

        //Loading maps below first
        var depth = -1;
        foreach (var mapBelow in ev.GameMap.MapsBelow)
        {
            var mapDepth = depth--;
            if (!_mapPreload.TryLoadMap(mapBelow, out var mapEnt, out var grids) // #Cythisiax Edited - uses the floor read during the lobby when there is one
                && !_mapLoader.TryLoadMap(mapBelow, out mapEnt, out grids))
            {
                Log.Error($"Failed to load map for Station zNetwork at depth {mapDepth}!");
                continue;
            }

            Log.Info($"Created map {mapEnt.Value.Comp.MapId} for Station zNetwork at level {mapDepth}");
            _mapRolls.RollMap(mapEnt.Value, mapBelow); // #Cythisiax Added - random mobs and guns
            EntityManager.AddComponents(mapEnt.Value, ev.GameMap.ZLevelsComponentOverrides);
            AddZLevelGridsToStations(grids, stationsById, stations);
            _meta.SetEntityName(mapEnt.Value, $"{ev.GameMap.MapName} [{mapDepth}]");
            dict.Add(mapEnt.Value, mapDepth);
        }

        //Loading maps above next
        depth = 1;
        foreach (var mapAbove in ev.GameMap.MapsAbove)
        {
            var mapDepth = depth++;
            if (!_mapPreload.TryLoadMap(mapAbove, out var mapEnt, out var grids) // #Cythisiax Edited - uses the floor read during the lobby when there is one
                && !_mapLoader.TryLoadMap(mapAbove, out mapEnt, out grids))
            {
                Log.Error($"Failed to load map for Station zNetwork at depth {mapDepth}!");
                continue;
            }

            Log.Info($"Created map {mapEnt.Value.Comp.MapId} for Station zNetwork at level {mapDepth}");
            _mapRolls.RollMap(mapEnt.Value, mapAbove); // #Cythisiax Added - random mobs and guns
            EntityManager.AddComponents(mapEnt.Value, ev.GameMap.ZLevelsComponentOverrides);
            AddZLevelGridsToStations(grids, stationsById, stations);
            _meta.SetEntityName(mapEnt.Value, $"{ev.GameMap.MapName} [{mapDepth}]");
            dict.Add(mapEnt.Value, mapDepth);
        }

        if (!TryAddMapsIntoZNetwork(stationNetwork, dict))
            return;

        // #Cythisiax Commented - _ambientLight.ApplyPlanetDayCycle / FollowMap dropped (RMC/NC14 day-night cycle not ported)
        foreach (var (map, mapDepth) in dict)
        {
            if (mapDepth != 0)
            {
                // #Cythisiax Fixed - only floors above ground copy the weather, it was snowing in the Vault and the Enclave bunker
                if (mapDepth > 0)
                {
                    _weather.FollowMap(map, mainMap);
                    FollowDay(map, mainMap); // #Cythisiax Added
                }

                _map.InitializeMap(Comp<MapComponent>(map).MapId);
            }
        }
    }

    /// <summary>
    /// #Cythisiax Added - gives a sky level the same daylight as the ground under it. The sky maps have no light of
    /// their own, so anything flying in them was pitch black. Levels that already have a day keep theirs.
    /// </summary>
    public void FollowDay(EntityUid sky, EntityUid ground)
    {
        if (HasComp<DayNightCycleComponent>(sky) || !TryComp<DayNightCycleComponent>(ground, out var day))
            return;

        EnsureComp<MapLightComponent>(sky);
        var copy = Factory.GetComponent<DayNightCycleComponent>();
        copy.CycleDurationMinutes = day.CycleDurationMinutes;
        copy.StartOffset = day.StartOffset;
        copy.Tint = day.Tint;
        copy.TimeEntries = new List<TimeEntry>(day.TimeEntries);
        AddComp(sky, copy);
    }

    private void AddZLevelGridsToStations(
        HashSet<Entity<MapGridComponent>> grids,
        IReadOnlyDictionary<string, EntityUid> stationsById,
        IReadOnlySet<EntityUid> stations)
    {
        foreach (var grid in grids)
        {
            EntityUid? station = null;
            if (TryComp<BecomesStationComponent>(grid, out var becomesStation) &&
                stationsById.TryGetValue(becomesStation.Id, out var matchingStation))
            {
                station = matchingStation;
            }
            else if (grids.Count == 1 && stations.Count == 1)
            {
                station = stations.First();
            }

            if (station is not { } resolvedStation)
            {
                Log.Warning($"Could not associate z-level grid {ToPrettyString(grid)} with a station.");
                continue;
            }

            _station.AddGridToStation(resolvedStation, grid);
        }
    }

}
