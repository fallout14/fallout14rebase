using Content.Shared.Interaction;
using Content.Shared.Materials;
using Content.Shared.Random.Helpers;
using Content.Shared.Storage;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Content.Shared.Whitelist;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Physics.Events;
using Robust.Shared.Timing;

namespace Content.Shared._ft14.Materials;

public sealed partial class FT14ReclaimerRefinerSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedMaterialReclaimerSystem _reclaimer = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    [Dependency] private EntityQuery<CollideMaterialReclaimerComponent> _collideQuery;
    [Dependency] private EntityQuery<MaterialReclaimerComponent> _reclaimerQuery;
    [Dependency] private EntityQuery<ToolRefinableComponent> _refinableQuery;

    public override void Initialize()
    {
        base.Initialize();

        // runs before reclaimer
        SubscribeLocalEvent<FT14ReclaimerRefinerComponent, InteractUsingEvent>(OnInteractUsing,
            before: [typeof(SharedMaterialReclaimerSystem)]);
        SubscribeLocalEvent<FT14ReclaimerRefinerComponent, StartCollideEvent>(OnStartCollide,
            before: [typeof(SharedMaterialReclaimerSystem)]);
    }

    private void OnInteractUsing(Entity<FT14ReclaimerRefinerComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = TryRefine(ent, args.Used, args.User);
    }

    private void OnStartCollide(Entity<FT14ReclaimerRefinerComponent> ent, ref StartCollideEvent args)
    {
        if (!_collideQuery.TryComp(ent, out var collide) || args.OurFixtureId != collide.FixtureId)
            return;

        TryRefine(ent, args.OtherEntity, null);
    }

    public bool TryRefine(Entity<FT14ReclaimerRefinerComponent> ent, EntityUid item, EntityUid? user)
    {
        if (EntityManager.IsQueuedForDeletion(item))
            return false;

        if (!_reclaimerQuery.TryComp(ent, out var reclaimer) || !_reclaimer.CanStart(ent, reclaimer))
            return false;

        if (!_refinableQuery.TryComp(item, out var refinable) ||
            refinable.QualityNeeded != ent.Comp.Quality ||
            refinable.RefineResult.Count == 0)
            return false;

        if (_whitelist.IsWhitelistFail(ent.Comp.Whitelist, item))
            return false;

        var attempt = new AttemptToolRefineEvent(ent);
        RaiseLocalEvent(item, ref attempt);
        if (attempt.IsCancelled)
            return false;

        var before = new BeforeToolRefinedEvent(user ?? ent.Owner);
        RaiseLocalEvent(item, ref before);
        if (before.Cancelled)
            return false;

        var rng = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(ent), GetNetEntity(item));
        var coords = Transform(ent).Coordinates;
        foreach (var proto in EntitySpawnCollection.GetSpawns(refinable.RefineResult, rng))
        {
            var spawned = PredictedSpawnAtPosition(proto, coords);
            var output = EnsureComp<FT14ReclaimerRefinedOutputComponent>(spawned);
            output.IgnoreUntil = _timing.CurTime + ent.Comp.OutputIgnoreTime;
            Dirty(spawned, output);
        }

        _audio.PlayPredicted(refinable.Sound, coords, user);
        QueueDel(item);
        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<FT14ReclaimerRefinedOutputComponent>();
        while (query.MoveNext(out var uid, out var output))
        {
            if (_timing.CurTime >= output.IgnoreUntil)
                RemCompDeferred(uid, output);
        }
    }
}
