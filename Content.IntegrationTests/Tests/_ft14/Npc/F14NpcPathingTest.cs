// #Astra Added - the customizable A* (PathfindingSystem.AStarCustom.cs) gives up after a total number of tiles
#nullable enable
using System.Threading;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._ft14.NPC.Components;
using Content.Server.NPC.Pathfinding;
using Content.Shared._ft14.CCVar;
using Content.Shared.CCVar;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._ft14.Npc;

public sealed class F14NpcPathingTest : GameTest
{
    // A 12 x 12 floor, two empty columns, then one floor tile nothing can walk to.
    // The test grid has no gravity, so the empty tiles can't be crossed.
    private const int FloorSize = 12;
    private const int IslandX = 14;
    private const int IslandY = 5;

    // Small numbers so the cap and "searched the whole floor" are many ticks apart:
    // 20 tiles at 2 a tick is 10 ticks, the 144 floor tiles at 2 a tick is at least 72.
    private const int Cap = 20;
    private const int NodesPerTick = 2;
    private const int CapTicks = 30;

    [SidedDependency(Side.Server)] private PathfindingSystem _pathfinding = default!;
    [SidedDependency(Side.Server)] private SharedMapSystem _map = default!;

    private EntityUid _mob;
    private PathfindingCustomizableComponent _comp = default!;

    [Test]
    [Description("A search for a tile that can't be reached returns NoPath once it has checked the capped number of tiles.")]
    public async Task UnreachableTargetGivesUpAtCap()
    {
        await OverrideCVar(Side.Server, PerformanceCVars.NPCPathMaxExpansions, Cap);
        await SetUpFloor();

        var reachable = await RequestPath(TileCentre(3, 0));
        await RunTicksSync(CapTicks);
        Assert.That(reachable.IsCompleted, "path across open floor never finished");
        Assert.That((await reachable).Result, Is.EqualTo(PathResult.Path), "the floor can't be pathed on, the test proves nothing");

        var unreachable = await RequestPath(TileCentre(IslandX, IslandY));
        await RunTicksSync(CapTicks);
        Assert.That(unreachable.IsCompleted, "search was still running past the cap");
        Assert.That((await unreachable).Result, Is.EqualTo(PathResult.NoPath));
    }

    [Test]
    [Description("With the cap off the same search keeps going, so the cap is what ended it.")]
    public async Task NoCapKeepsSearching()
    {
        await OverrideCVar(Side.Server, PerformanceCVars.NPCPathMaxExpansions, 0);
        await SetUpFloor();

        var unreachable = await RequestPath(TileCentre(IslandX, IslandY));
        await RunTicksSync(CapTicks);
        Assert.That(unreachable.IsCompleted, Is.False, "search ended without a cap, the cap test proves nothing");

        // Let it finish so nothing is left in the queue for the next test.
        await Server.WaitPost(() => _comp.NodeLimit = 4096);
        await RunTicksSync(CapTicks);
        Assert.That(unreachable.IsCompleted, "search never ran out of floor");
        Assert.That((await unreachable).Result, Is.EqualTo(PathResult.NoPath));
    }

    private async Task SetUpFloor()
    {
        // Tests run with pathfinding off
        await OverrideCVar(Side.Server, CCVars.PathfindingEnabled, true);
        await CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var grid = TestMap!.Grid;
            var tile = TestMap.Tile.Tile;

            for (var x = 0; x < FloorSize; x++)
            {
                for (var y = 0; y < FloorSize; y++)
                {
                    _map.SetTile(grid.Owner, grid.Comp, new Vector2i(x, y), tile);
                }
            }

            _map.SetTile(grid.Owner, grid.Comp, new Vector2i(IslandX, IslandY), tile);

            // No fixtures, so nothing on the floor blocks it and it stays where it is.
            _mob = SSpawnAtPosition(null, TileCentre(0, 0));
            _comp = SEntMan.AddComponent<PathfindingCustomizableComponent>(_mob);
            _comp.NodeLimit = NodesPerTick;
        });

        // The path graph is rebuilt 0.45 seconds after the tiles change
        await RunTicksSync(90);
    }

    private async Task<Task<PathResultEvent>> RequestPath(EntityCoordinates end)
    {
        Task<PathResultEvent> task = default!;
        await Server.WaitPost(() =>
        {
            task = _pathfinding.GetPath(_mob, TileCentre(0, 0), end, 0f, CancellationToken.None);
        });
        return task;
    }

    private EntityCoordinates TileCentre(int x, int y)
    {
        return new EntityCoordinates(TestMap!.Grid.Owner, x + 0.5f, y + 0.5f);
    }
}
