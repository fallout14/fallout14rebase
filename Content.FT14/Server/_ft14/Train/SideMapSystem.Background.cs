// #Cythisiax Added - Loads huge side maps like Mohave Valley in the background so round start never freezes the server.
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._ft14.Maps;
using Content.Server._ft14.MapRolls; // #Cythisiax Added
using Content.Shared._ft14.Train;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Server._ft14.Train;

/// <summary>
/// Background loading for side maps marked loadInBackground.
///
/// Loading a giant map in one go freezes the whole server, and past a minute the watchdog thinks it died and kills it.
/// So instead the map files get read on a side thread while the game keeps running. Most of a big map is plain stuff
/// like rock walls and weather markers that only have a spot and a facing. Those get pulled out and placed a few
/// thousand at a time each tick. Everything else, the ground tiles and anything with real settings on it, is a small
/// file that loads in one quick go once the reading is done.
/// </summary>
public sealed partial class SideMapSystem
{
    [Dependency] private IResourceManager _res = default!;
    [Dependency] private MapPreloadSystem _preload = default!;
    [Dependency] private MapRollSystem _mapRolls = default!; // #Cythisiax Added - random mobs and guns

    /// <summary>
    /// How long each tick is allowed to spend placing things, so the server keeps up while a map fills in.
    /// </summary>
    private static readonly TimeSpan PlaceBudget = TimeSpan.FromMilliseconds(8);

    private readonly List<BackgroundJob> _jobs = new();
    private readonly Queue<PlaceBatch> _placing = new();
    private readonly Queue<PlaceBatch> _placingFirst = new(); // #Cythisiax Added - maps someone is waiting on, like the random towns
    private readonly Stopwatch _placeWatch = new();
    private int _generation; // goes up every round so leftovers from the last round get thrown away

    private sealed class BackgroundJob
    {
        public SideMapPrototype Side = default!;
        public ResPath Path;
        public EntityUid MainMap;
        public string GameMapId = default!;
        public int Generation;
        public Task<Dictionary<ResPath, PreparedMapFile>> Task = default!;
        public Stopwatch Watch = default!;
        public Action<EntityUid?>? Done; // #Cythisiax Added - told the ground map once it's put together
    }

    private sealed class PlaceBatch
    {
        public string SideId = default!;
        public ResPath Path;
        public EntityUid Target;
        public MapId MapId;
        public List<PlainThing> Things = default!;
        public int Next;
        public int Generation;
        public Stopwatch Watch = default!;
    }

    /// <summary>
    /// Starts reading every file of a side map on a side thread. It gets put together in Update once that's done.
    /// </summary>
    private void StartBackgroundLoad(SideMapPrototype side, ResPath path, EntityUid mainMap, string gameMapId,
        Action<EntityUid?>? done = null) // #Cythisiax Edited - optional callback for on demand loads
    {
        var files = new List<ResPath> { path };
        files.AddRange(side.MapsAbove);
        files.AddRange(side.MapsBelow);

        // Open the files here on the main thread, only the slow reading happens on the side thread.
        var readers = new List<(ResPath Path, TextReader Reader)>();
        foreach (var file in files)
        {
            try
            {
                readers.Add((file, _res.ContentFileReadText(file.ToRootedPath())));
            }
            catch (Exception e)
            {
                Log.Error($"Could not open {file} for side map {side.ID}: {e.Message}");
            }
        }

        var job = new BackgroundJob
        {
            Side = side,
            Path = path,
            MainMap = mainMap,
            GameMapId = gameMapId,
            Generation = _generation,
            Watch = Stopwatch.StartNew(),
            Done = done,
            Task = Task.Run(() =>
            {
                var read = new Dictionary<ResPath, PreparedMapFile>();
                // #Cythisiax Fixed - every reader gets closed even if one of the files blows up partway
                try
                {
                    foreach (var (file, reader) in readers)
                    {
                        if (MapFilePrep.Prepare(reader, splitPlain: true, pullRoofs: true) is { } prepared)
                            read[file] = prepared;
                    }
                }
                finally
                {
                    foreach (var (_, reader) in readers)
                    {
                        reader.Dispose();
                    }
                }

                return read;
            }),
        };

        _jobs.Add(job);
        Log.Info($"Reading side map {side.ID} in the background, {readers.Count} file(s)");
    }

    /// <summary>
    /// Loads one side map file, either the normal way or from what the side thread already read.
    /// Plain things get queued up to be placed over the next ticks.
    /// </summary>
    private bool TryLoadSideFile(
        ResPath path,
        string sideId,
        Dictionary<ResPath, PreparedMapFile>? prepared,
        [NotNullWhen(true)] out Entity<MapComponent>? map)
    {
        map = null;
        if (prepared == null)
        {
            // #Cythisiax Edited - random mobs and guns
            if (!_loader.TryLoadMap(path, out map, out _))
                return false;

            _mapRolls.RollMap(map.Value.Owner, path);
            return true;
        }

        if (!prepared.TryGetValue(path, out var file))
            return false;

        var opts = new MapLoadOptions { ExpectedCategory = FileCategory.Map };
        var stall = Stopwatch.StartNew(); // how long this file holds up the server
        if (!_loader.TryLoadGeneric(file.Skeleton, path.ToString(), out var result, opts))
            return false;

        if (result.Maps.Count != 1)
        {
            _loader.Delete(result);
            return false;
        }

        map = result.Maps.First();

        // Roof markers became roof data on the way, put them on the map or its only grid.
        var roofTarget = map.Value.Owner;
        if (!file.PlainOnMap && result.Grids.Count == 1)
            roofTarget = result.Grids.First().Owner;
        _preload.ApplyRoofs(roofTarget, file.RoofTiles);
        Log.Info($"Loaded {path} for side map {sideId} in {stall.Elapsed.TotalSeconds:F1}s, {file.Plain.Count} plain things to place, {file.RoofTiles.Count} roof markers turned into roof data, {file.Linked} held back because something links to them");

        if (file.Plain.Count == 0)
        {
            _mapRolls.RollMap(map.Value.Owner, path); // #Cythisiax Added - random mobs and guns
            return true;
        }

        // The plain things go on the map itself, or on the file's only grid.
        var target = map.Value.Owner;
        if (!file.PlainOnMap)
        {
            if (result.Grids.Count != 1)
            {
                Log.Error($"Side map file {path} lost {file.Plain.Count} things, it has no single grid to put them on");
                return true;
            }

            target = result.Grids.First().Owner;
        }

        _mapRolls.RollMap(map.Value.Owner, path, file.Plain, target); // #Cythisiax Added - random mobs and guns

        // #Cythisiax Fixed - a random town used to queue behind Mohave, which takes minutes, so its station wasn't there yet
        // when the countdown ran out and the train never left. Its stops now go down with the map and the rest jumps the queue.
        PlaceTrainStops(file.Plain, target, map.Value.Comp.MapId);
        var queue = _proto.TryIndex<SideMapPrototype>(sideId, out var side) && side.OnDemand ? _placingFirst : _placing;

        queue.Enqueue(new PlaceBatch
        {
            SideId = sideId,
            Path = path,
            Target = target,
            MapId = map.Value.Comp.MapId,
            Things = file.Plain,
            Generation = _generation,
            Watch = Stopwatch.StartNew(),
        });

        return true;
    }

    // #Cythisiax Added
    /// <summary>
    /// Takes the train stops out of the things to place later and puts them down right away.
    /// </summary>
    private void PlaceTrainStops(List<PlainThing> things, EntityUid target, MapId mapId)
    {
        var isStop = new Dictionary<string, bool>();
        var stops = new List<PlainThing>();
        things.RemoveAll(thing =>
        {
            if (!isStop.TryGetValue(thing.Proto, out var stop))
            {
                stop = _proto.TryIndex<EntityPrototype>(thing.Proto, out var proto)
                       && proto.HasComp<TrainWaypointComponent>(Factory);
                isStop[thing.Proto] = stop;
            }

            if (stop)
                stops.Add(thing);

            return stop;
        });

        foreach (var stop in stops)
        {
            var uid = EntityManager.CreateEntityUninitialized(stop.Proto, new EntityCoordinates(target, stop.Pos), null, stop.Rot);
            EntityManager.InitializeAndStartEntity(uid, mapId);
        }
    }

    /// <summary>
    /// Puts together side maps whose files are done reading, then places plain things until this tick's time is up.
    /// </summary>
    private void UpdateBackground()
    {
        for (var i = _jobs.Count - 1; i >= 0; i--)
        {
            var job = _jobs[i];
            if (!job.Task.IsCompleted)
                continue;

            _jobs.RemoveAt(i);

            if (job.Generation != _generation || TerminatingOrDeleted(job.MainMap))
                continue;

            if (job.Task.IsFaulted)
            {
                Log.Error($"Reading side map {job.Side.ID} failed: {job.Task.Exception}");
                job.Done?.Invoke(null); // #Cythisiax Added
                continue;
            }

            Log.Info($"Read side map {job.Side.ID} in {job.Watch.Elapsed.TotalSeconds:F1}s, loading it now");
            // The task is already finished here, so this never waits.
#pragma warning disable RA0004
            var prepared = job.Task.Result;
#pragma warning restore RA0004
            // #Cythisiax Edited - whoever asked always hears back, even if loading blows up
            EntityUid? ground = null;
            try
            {
                ground = LoadSide(job.Side, job.Path, job.MainMap, job.GameMapId, prepared);
            }
            catch (Exception e)
            {
                Log.Error($"Putting side map {job.Side.ID} together failed: {e}");
            }

            job.Done?.Invoke(ground);
        }

        if (_placing.Count == 0 && _placingFirst.Count == 0) // #Cythisiax Edited
            return;

        // Old names and removed things, same as the normal map loader would handle them.
        var renames = new BeforeEntityReadEvent();
        RaiseLocalEvent(renames);

        _placeWatch.Restart();
        while (_placeWatch.Elapsed < PlaceBudget)
        {
            // #Cythisiax Edited - maps someone is waiting on go first
            var queue = _placingFirst.Count > 0 ? _placingFirst : _placing;
            if (!queue.TryPeek(out var batch))
                break;

            if (batch.Generation != _generation || TerminatingOrDeleted(batch.Target))
            {
                queue.Dequeue();
                continue;
            }

            var batchMap = _map.GetMap(batch.MapId); // #Cythisiax Added
            var skipped = 0;
            while (batch.Next < batch.Things.Count && _placeWatch.Elapsed < PlaceBudget)
            {
                // Check the clock every few things, it isn't free either.
                var stop = Math.Min(batch.Next + 64, batch.Things.Count);
                for (; batch.Next < stop; batch.Next++)
                {
                    var thing = batch.Things[batch.Next];
                    var proto = thing.Proto;
                    if (renames.RenamedPrototypes.TryGetValue(proto, out var renamed))
                        proto = renamed;

                    if (renames.DeletedPrototypes.Contains(proto) || !_proto.HasIndex<EntityPrototype>(proto))
                    {
                        skipped++;
                        continue;
                    }

                    var uid = EntityManager.CreateEntityUninitialized(proto, new EntityCoordinates(batch.Target, thing.Pos), null, thing.Rot);
                    _mapRolls.RollLateSpawner(uid, batchMap, new EntityCoordinates(batch.Target, thing.Pos)); // #Cythisiax Added - random mobs
                    EntityManager.InitializeAndStartEntity(uid, batch.MapId);
                }
            }

            if (skipped > 0)
                Log.Warning($"Skipped {skipped} things on side map {batch.SideId} with missing prototypes");

            if (batch.Next < batch.Things.Count)
                break;

            queue.Dequeue();
            Log.Info($"Finished placing {batch.Things.Count} things from {batch.Path} for side map {batch.SideId} in {batch.Watch.Elapsed.TotalSeconds:F1}s");
            batch.Things = new List<PlainThing>(); // let the big list go
        }
    }

    private void ClearBackground()
    {
        _generation++;
        _jobs.Clear();
        _placing.Clear();
        _placingFirst.Clear();
    }
}
