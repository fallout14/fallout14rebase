// Content.Server/_ft14/Territory/TerritorySystem.ResourceSpawns.cs
// Tytos added - resource spawn system for territory regions
using System.Linq;
using Content.Shared._ft14.Territory;
using Content.Shared.NPC.Components;
using Robust.Shared.Map;


namespace Content.Server._ft14.Territory;

public sealed partial class TerritorySystem
{

    private readonly Dictionary<(MapId Map, int Index), TimeSpan> _nextSpawn = new();

    // cached base spawner per (map, faction)
    private readonly Dictionary<(MapId Map, string Faction), EntityUid> _baseSpawners = new();

    private float _resourceAccumulator;

    private void InitializeResourceSpawns()
    {
        // nothing to subscribe because its driven from update
    }

    private void UpdateResourceSpawns(float frameTime)
    {
        _resourceAccumulator += frameTime;
        if (_resourceAccumulator < 1f)
            return;
        _resourceAccumulator = 0f;

        var now = _timing.CurTime;

        // Refresh base spawner cache
        foreach (var ((map, index), region) in _regions)
        {
            if (region.State != TerritoryState.Captured || region.Owner is not { } owner)
                continue;

            if (!TryGetConfig(map, out var config) || index < 0 || index >= config.Regions.Count)
                continue;

            var regionDef = config.Regions[index];
            if (regionDef.Spawns.Count == 0)
                continue;

            var key = (map, index);
            if (!_nextSpawn.TryGetValue(key, out var nextAt))
                nextAt = now + TimeSpan.FromSeconds(config.SpawnInterval);

            if (now < nextAt)
            {
                _nextSpawn[key] = nextAt;
                continue;
            }

            _nextSpawn[key] = now + TimeSpan.FromSeconds(config.SpawnInterval);

            if (!TryGetBaseSpawner(map, owner, out var spawner))
                continue;

            var spawnerXform = Transform(spawner);
            var coords = _transform.GetMapCoordinates(spawner, spawnerXform);

            foreach (var entry in regionDef.Spawns)
            {
                for (var i = 0; i < entry.Amount; i++)
                {
                    Spawn(entry.Proto, coords);
                }
            }

            // Optionally notify the owning faction
            TellFaction(owner, Loc.GetString("territory-resource-spawned",
                ("area", regionDef.Name),
                ("count", regionDef.Spawns.Sum(s => s.Amount))));
        }
    }

    private bool TryGetBaseSpawner(MapId map, string faction, out EntityUid spawner)
    {
        if (_baseSpawners.TryGetValue((map, faction), out spawner) && !TerminatingOrDeleted(spawner))
            return true;

        spawner = EntityUid.Invalid;
        var query = EntityQueryEnumerator<FactionBaseSpawnerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var comp, out var xform))
        {
            if (xform.MapID != map)
                continue;

            if (Canon(comp.Faction.Id) != faction)
                continue;

            spawner = uid;
            _baseSpawners[(map, faction)] = uid;
            return true;
        }

        return false;
    }
}
