// #Cythisiax Added - swaps the mobs and guns placed on a map for others just as strong, so every round is different.
using System.Linq;
using System.Numerics;
using Content.Server._ft14.Maps;
using Content.Server.GameTicking;
using Content.Server.Spawners.Components;
using Content.Shared._ft14.MapRolls;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.GameTicking;
using Content.Shared.Item;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.Spawners.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server._ft14.MapRolls;

/// <summary>
/// Goes over a map right after its file is read and before anything on it wakes up. Mob spawners get pointed at
/// another mob from the same faction and danger tier, mobs and guns placed by hand get swapped for one from their pool,
/// and ammo lying next to a swapped gun is changed to fit it.
///
/// It only ever runs when a map file loads. Player bunkers, market items, loadouts and things admins saved to the
/// map come in some other way, so they never change.
/// </summary>
public sealed partial class MapRollSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly ProtoId<F14MapRollRulesPrototype> RulesId = "Default";

    // which pool each mob or gun belongs to, built from the yaml
    private readonly Dictionary<string, F14MobRollPoolPrototype> _mobPools = new();
    private readonly Dictionary<string, F14GunRollPoolPrototype> _gunPools = new();

    // what ammo a thing is or takes, remembered so each kind is only looked up once
    private readonly Dictionary<string, AmmoInfo> _ammoInfo = new();

    // the camps on maps that are still being filled in bit by bit
    private readonly Dictionary<EntityUid, List<Camp>> _filling = new();

    private readonly record struct AmmoInfo(string? Round, string? Magazine, bool Loose, bool Gun = false);

    private readonly record struct Camp(string Name, string Kind, Vector2 Pos);

    /// <summary>
    /// One thing on the map that could change. Uid is empty for things that are placed later.
    /// </summary>
    private sealed class Spot
    {
        public string Proto = default!;
        public Vector2 Pos;
        public EntityUid? Uid;
        public EntityUid? Holder; // the locker or shelf it's in
        public int PlainIndex;
        public string? Becomes;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PostGameMapLoad>(OnPostGameMapLoad);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _filling.Clear());
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        BuildPools();
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        BuildPools();
    }

    private void OnPostGameMapLoad(PostGameMapLoad ev)
    {
        RollMap(_map.GetMap(ev.Map), ev.GameMap.MapPath);
    }

    private void BuildPools()
    {
        _mobPools.Clear();
        _gunPools.Clear();
        _ammoInfo.Clear();

        foreach (var pool in _proto.EnumeratePrototypes<F14MobRollPoolPrototype>())
        {
            foreach (var mob in pool.OnlyReplaced)
            {
                _mobPools[mob.Id] = pool;
            }

            foreach (var mobs in pool.Kinds.Values)
            {
                foreach (var mob in mobs)
                {
                    _mobPools[mob.Id] = pool;
                }
            }
        }

        // lowest tier first, so a gun in two tiers rolls from the lower one
        foreach (var pool in _proto.EnumeratePrototypes<F14GunRollPoolPrototype>().OrderBy(p => p.Tier))
        {
            foreach (var gun in pool.Guns)
            {
                _gunPools.TryAdd(gun.Id, pool);
            }
        }
    }

    /// <summary>
    /// Rolls every mob and gun on a map that was just loaded. Has to be called before the map is started,
    /// it does nothing on one that's already running.
    /// </summary>
    /// <param name="mapUid">The map.</param>
    /// <param name="path">The file it came from.</param>
    /// <param name="later">Simple things from the same file that get placed over the next ticks.</param>
    /// <param name="laterOn">The grid or map those get placed on.</param>
    public void RollMap(EntityUid mapUid, ResPath path, List<PlainThing>? later = null, EntityUid? laterOn = null)
    {
        if (!TryComp<MapComponent>(mapUid, out var map) || map.MapInitialized)
            return;

        if (!_proto.TryIndex(RulesId, out var rules))
            return;

        var camps = new List<Camp>();
        var mobs = new List<Spot>();
        var items = new List<Spot>();
        var jobStarts = new List<Vector2>();

        GatherPlaced(mapUid, rules, mobs, items, jobStarts);
        if (later != null && laterOn != null)
        {
            GatherLater(later, laterOn.Value, rules, mobs, items, jobStarts);
            _filling[mapUid] = camps;
        }

        RollSpawners(mapUid, rules, camps);

        foreach (var spot in mobs)
        {
            spot.Becomes = RollMob(spot.Proto, spot.Pos, rules, camps);
        }

        if (!rules.KeepGunsOn.Contains(path))
            RollGuns(items, jobStarts, rules);

        var changed = 0;
        foreach (var spot in mobs.Concat(items))
        {
            if (spot.Becomes is not { } becomes || becomes == spot.Proto)
                continue;

            if (spot.Uid is { } uid)
            {
                if (!Swap(uid, becomes))
                    continue;
            }
            else
            {
                later![spot.PlainIndex] = later[spot.PlainIndex] with { Proto = becomes };
            }

            changed++;
        }

        Log.Info($"Rolled {path}, {changed} placed mobs, guns and ammo changed, {camps.Count} nests and camps");
    }

    /// <summary>
    /// Rolls a mob spawner that's about to be placed on a map that fills in over time. Call it before the
    /// spawner wakes up.
    /// </summary>
    public void RollLateSpawner(EntityUid uid, EntityUid mapUid, EntityCoordinates coords)
    {
        if (!_filling.TryGetValue(mapUid, out var camps) || !_proto.TryIndex(RulesId, out var rules))
            return;

        if (TryComp<ConditionalSpawnerComponent>(uid, out var spawner))
            spawner.Prototypes = RollList(spawner.Prototypes, _transform.ToMapCoordinates(coords).Position, rules, camps);
        else if (TryComp<TimedSpawnerComponent>(uid, out var timed))
            timed.Prototypes = RollList(timed.Prototypes, _transform.ToMapCoordinates(coords).Position, rules, camps);
    }

    private void GatherPlaced(EntityUid mapUid,
        F14MapRollRulesPrototype rules,
        List<Spot> mobs,
        List<Spot> items,
        List<Vector2> jobStarts)
    {
        var starts = AllEntityQuery<SpawnPointComponent, TransformComponent>();
        while (starts.MoveNext(out var uid, out var start, out var xform))
        {
            if (xform.MapUid == mapUid && OwnsBase(start, rules))
                jobStarts.Add(_transform.GetWorldPosition(uid));
        }

        var mobQuery = AllEntityQuery<NpcFactionMemberComponent, MobStateComponent, TransformComponent, MetaDataComponent>();
        while (mobQuery.MoveNext(out var uid, out _, out var state, out var xform, out var meta))
        {
            if (xform.MapUid != mapUid
                || state.CurrentState != MobState.Alive
                || meta.EntityPrototype is not { } proto
                || !_mobPools.ContainsKey(proto.ID)
                || meta.EntityName != proto.Name) // a mapper gave it its own name, so it's meant to be there
                continue;

            mobs.Add(new Spot { Proto = proto.ID, Uid = uid, Pos = _transform.GetWorldPosition(uid) });
        }

        var itemQuery = AllEntityQuery<ItemComponent, TransformComponent, MetaDataComponent>();
        while (itemQuery.MoveNext(out var uid, out _, out var xform, out var meta))
        {
            if (xform.MapUid != mapUid
                || meta.EntityPrototype is not { } proto
                || meta.EntityName != proto.Name)
                continue;

            var holder = _container.TryGetContainingContainer((uid, xform, meta), out var container)
                ? container.Owner
                : (EntityUid?) null;

            items.Add(new Spot { Proto = proto.ID, Uid = uid, Holder = holder, Pos = _transform.GetWorldPosition(uid) });
        }
    }

    private void GatherLater(List<PlainThing> later,
        EntityUid target,
        F14MapRollRulesPrototype rules,
        List<Spot> mobs,
        List<Spot> items,
        List<Vector2> jobStarts)
    {
        // big maps have tens of thousands of these, mostly the same few hundred kinds
        var isItem = new Dictionary<string, bool>();
        var isStart = new Dictionary<string, bool>();

        // older maps still use names that have changed since
        var renames = new BeforeEntityReadEvent();
        RaiseLocalEvent(renames);

        for (var i = 0; i < later.Count; i++)
        {
            var thing = later[i];
            var id = renames.RenamedPrototypes.GetValueOrDefault(thing.Proto, thing.Proto);

            if (!isItem.TryGetValue(id, out var item))
            {
                _proto.TryIndex<EntityPrototype>(id, out var proto);
                item = proto != null && proto.TryComp<ItemComponent>(out _, Factory);
                isItem[id] = item;
                isStart[id] = proto != null
                              && proto.TryComp<SpawnPointComponent>(out var start, Factory)
                              && OwnsBase(start, rules);
            }

            var mob = _mobPools.ContainsKey(id);
            if (!item && !mob && !isStart[id])
                continue;

            var pos = _transform.ToMapCoordinates(new EntityCoordinates(target, thing.Pos)).Position;
            if (isStart[id])
                jobStarts.Add(pos);
            else if (mob)
                mobs.Add(new Spot { Proto = id, PlainIndex = i, Pos = pos });
            else
                items.Add(new Spot { Proto = id, PlainIndex = i, Pos = pos });
        }
    }

    private static bool OwnsBase(SpawnPointComponent start, F14MapRollRulesPrototype rules)
    {
        return start.Job is { } job && !rules.JobsWithoutBase.Contains(job);
    }

    private void RollSpawners(EntityUid mapUid, F14MapRollRulesPrototype rules, List<Camp> camps)
    {
        var spawners = AllEntityQuery<ConditionalSpawnerComponent, TransformComponent>();
        while (spawners.MoveNext(out var uid, out var spawner, out var xform))
        {
            if (xform.MapUid == mapUid)
                spawner.Prototypes = RollList(spawner.Prototypes, _transform.GetWorldPosition(uid), rules, camps);
        }

        // These keep making mobs all round. The list is changed once, so a spot sticks with what it rolled
        // and the limits on how many can be alive still count the right mob.
        var timers = AllEntityQuery<TimedSpawnerComponent, TransformComponent>();
        while (timers.MoveNext(out var uid, out var timed, out var xform))
        {
            if (xform.MapUid == mapUid)
                timed.Prototypes = RollList(timed.Prototypes, _transform.GetWorldPosition(uid), rules, camps);
        }
    }

    /// <summary>
    /// Gives back a new list with every mob in it rolled. Anything without a pool stays as it was, and the list
    /// that came in is never touched since it may be shared with other spawners.
    /// </summary>
    private List<EntProtoId> RollList(List<EntProtoId> mobs, Vector2 pos, F14MapRollRulesPrototype rules, List<Camp> camps)
    {
        if (!mobs.Any(m => _mobPools.ContainsKey(m.Id)))
            return mobs;

        var rolled = new List<EntProtoId>(mobs.Count);
        foreach (var mob in mobs)
        {
            rolled.Add(RollMob(mob.Id, pos, rules, camps) ?? mob.Id);
        }

        return rolled;
    }

    private string? RollMob(string mob, Vector2 pos, F14MapRollRulesPrototype rules, List<Camp> camps)
    {
        if (!_mobPools.TryGetValue(mob, out var pool))
            return null;

        var kinds = pool.Kinds.Keys.ToList();
        if (!pool.SameKindNearby)
            return _random.Pick(pool.Kinds[_random.Pick(kinds)]).Id;

        var name = pool.Camp ?? pool.ID;
        Camp? nearest = null;
        var best = rules.CampRange * rules.CampRange;
        foreach (var camp in camps)
        {
            if (camp.Name != name)
                continue;

            var distance = (camp.Pos - pos).LengthSquared();
            if (distance > best)
                continue;

            best = distance;
            nearest = camp;
        }

        string kind;
        if (nearest is { } found && pool.Kinds.ContainsKey(found.Kind))
        {
            kind = found.Kind;
        }
        else
        {
            kind = _random.Pick(kinds);
            // a camp keeps its gang even when that gang has nobody for this spot
            if (nearest == null)
                camps.Add(new Camp(name, kind, pos));
        }

        return _random.Pick(pool.Kinds[kind]).Id;
    }

    private void RollGuns(List<Spot> items, List<Vector2> jobStarts, F14MapRollRulesPrototype rules)
    {
        var guns = items.Where(i => _gunPools.ContainsKey(i.Proto)).ToList();
        if (guns.Count == 0)
            return;

        var boxes = new HashSet<string>();
        foreach (var ammo in rules.Ammo.Values)
        {
            boxes.UnionWith(ammo.Boxes.Select(b => b.Id));
        }

        var ammoSpots = items.Where(i => !_gunPools.ContainsKey(i.Proto)).ToList();
        var baseRange = rules.JobStartRange * rules.JobStartRange;
        var ammoRange = rules.AmmoRange * rules.AmmoRange;

        foreach (var gun in guns)
        {
            if (jobStarts.Any(s => (s - gun.Pos).LengthSquared() < baseRange))
                continue;

            var becomes = _random.Pick(_gunPools[gun.Proto].Guns).Id;
            if (becomes == gun.Proto)
                continue;

            gun.Becomes = becomes;

            var oldAmmo = GetAmmo(gun.Proto);
            var newAmmo = GetAmmo(becomes);
            foreach (var spot in ammoSpots)
            {
                if (spot.Becomes != null
                    || spot.Holder != gun.Holder
                    || (spot.Pos - gun.Pos).LengthSquared() > ammoRange)
                    continue;

                spot.Becomes = MatchAmmo(spot.Proto, oldAmmo, newAmmo, boxes, rules);
            }
        }
    }

    /// <summary>
    /// What a piece of ammo that fit the old gun should be for the new one. Null if it never fit the old gun.
    /// </summary>
    private string? MatchAmmo(string item, AmmoInfo oldGun, AmmoInfo newGun, HashSet<string> boxes, F14MapRollRulesPrototype rules)
    {
        var info = GetAmmo(item);
        var isMagazine = oldGun.Magazine != null && item == oldGun.Magazine;
        if (!isMagazine && (info.Round == null || info.Round != oldGun.Round))
            return null;

        // another gun that takes the same rounds isn't ammo
        if (info.Gun)
            return null;

        if (info.Loose)
            return newGun.Round;

        F14RollAmmo? ammo = null;
        if (newGun.Round != null)
            rules.Ammo.TryGetValue(newGun.Round, out ammo);

        if (boxes.Contains(item))
            return newGun.Round == oldGun.Round ? null : ammo?.Boxes.FirstOrDefault().Id;

        return newGun.Magazine ?? ammo?.Loader?.Id ?? ammo?.Boxes.FirstOrDefault().Id;
    }

    /// <summary>
    /// Works out which round a gun, magazine, box or bullet goes with, and the magazine a gun comes with.
    /// </summary>
    private AmmoInfo GetAmmo(string id)
    {
        if (_ammoInfo.TryGetValue(id, out var info))
            return info;

        if (_proto.TryIndex<EntityPrototype>(id, out var proto))
        {
            if (proto.TryComp<CartridgeAmmoComponent>(out _, Factory))
            {
                info = new AmmoInfo(id, null, true);
            }
            else if (proto.TryComp<ItemSlotsComponent>(out var slotsComp, Factory) && MagazineOf(slotsComp) is { } magazine)
            {
                info = new AmmoInfo(GetAmmo(magazine).Round, magazine, false);
            }
            else if (proto.TryComp<BallisticAmmoProviderComponent>(out var ballistic, Factory))
            {
                info = new AmmoInfo(ballistic.Proto?.Id, null, false);
            }
            else if (proto.TryComp<RevolverAmmoProviderComponent>(out var revolver, Factory))
            {
                info = new AmmoInfo(revolver.FillPrototype?.Id, null, false);
            }

            if (proto.TryComp<GunComponent>(out _, Factory))
                info = info with { Gun = true };
        }

        _ammoInfo[id] = info;
        return info;
    }

    private static string? MagazineOf(ItemSlotsComponent comp)
    {
        // only looked at, never changed
        var slots = comp.Slots;
        return slots.TryGetValue("gun_magazine", out var slot) ? slot.StartingItem?.Id : null;
    }

    /// <summary>
    /// Puts a new thing where the old one was, in the same locker or on the same spot. If the new one won't fit
    /// in there, the old one goes back.
    /// </summary>
    private bool Swap(EntityUid old, string becomes)
    {
        if (TerminatingOrDeleted(old))
            return false;

        var xform = Transform(old);
        if (!_container.TryGetContainingContainer((old, xform, MetaData(old)), out var container))
        {
            SpawnAttachedTo(becomes, xform.Coordinates, rotation: xform.LocalRotation);
            Del(old);
            return true;
        }

        var beside = Transform(container.Owner).Coordinates;
        if (!_container.Remove(old, container, force: true))
            return false;

        var made = SpawnAttachedTo(becomes, beside);
        if (_container.Insert(made, container))
        {
            Del(old);
            return true;
        }

        Del(made);
        if (!_container.Insert(old, container))
            Log.Warning($"Could not put {ToPrettyString(old)} back in {ToPrettyString(container.Owner)}, it's lying next to it now");
        return false;
    }
}
