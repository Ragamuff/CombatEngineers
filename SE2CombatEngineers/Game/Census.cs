using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>One of the player's grids on the server side.</summary>
/// <param name="Category">What its blocks make it, not what a population centre has grown to.</param>
/// <param name="Tips">Where cables are tied to its power connectors, in the world, and those blocks.</param>
internal sealed record Counted(Entity Entity, CubeGridComponent Grid, Vector3D At, IReadOnlyList<BlockTally> Blocks, float MassKg, bool AsBuilding, Classification Category, IReadOnlyList<(Vector3D At, PowerableBlockComponent Block)> Tips);

/// <summary>
/// Goes through the player's grids on the server side every two seconds, and lets cables, population centres
/// and the totals at the top work with what it found.
/// </summary>
internal static class Census
{
    private const int TicksBetween = 120;
    private static int _ticks;
    private static volatile bool _now;
    private static readonly LinkMemory Joined = new(); // server thread

    /// <summary>Any thread. Something changed that should show at once.</summary>
    public static void Soon() => _now = true;

    private static readonly List<(Vector3D At, double Until, Team Team)> Given = new(); // under its own lock

    /// <summary>Any thread. What was just placed here belongs to the renegades.</summary>
    public static void GiveTo(Vector3D at, Team team)
    {
        lock (Given) Given.Add((at, RtsView.Now + 10, team));
        _now = true;
    }

    /// <summary>Server thread: only there the owner can be changed. The grid may take a moment to appear.</summary>
    private static void HandOver(Session server)
    {
        lock (Given)
        {
            if (Given.Count == 0)
                return;
            foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
            {
                if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid)
                    continue;
                Vector3D at = entity.Data.GetWorldTransform().Position;
                int i = Given.FindIndex(g => (g.At - at).Length() < 0.5);
                if (i < 0 || Sides.Of(server, entity) == Given[i].Team.Side)
                    continue;
                // With everything on its pistons and hinges.
                foreach (var part in Docking.Parts(entity))
                    Sides.Give(server, part, Given[i].Team);
                Log.Write($"Given to: {SideText.NameOf(Given[i].Team)}.");
                Given.RemoveAt(i);
            }
            Given.RemoveAll(g => RtsView.Now > g.Until);
            _now |= Given.Count > 0;
        }
    }

    private static IEnumerator<bool>? _pass; // a count that is still going on
    private static Session? _passOf;
    private const double MostMs = 1.5; // of a tick

    /// <summary>
    /// Server thread, after each tick of the server's scene. With many buildings a count takes several milliseconds,
    /// so it is spread over some ticks, unless somebody waits for it.
    /// </summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        if (!ReferenceEquals(server, _passOf))
            (_pass, _passOf) = (null, server);
        bool all = _now;
        if (++_ticks % TicksBetween == 0 || all)
        {
            // One that is not done yet is finished first: what it began, others wait for.
            while (_pass?.MoveNext() == true) { }
            _now = false;
            HandOver(server);
            _pass = Pass(server);
        }
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            while (_pass != null && (all || System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds < MostMs))
                if (!_pass.MoveNext())
                    _pass = null;
        }
        catch
        {
            _pass = null;
            throw;
        }
    }

    private static IEnumerator<bool> Pass(Session server)
    {
        if (WorldState.Step(server))
        {
            CableGrid.Forget();
            CentreLife.Forget();
            Joined.Forget();
            Treasury.Forget();
            Research.Forget();
            StoreRoom.Forget();
            Rebuilding.Forget();
            Emptied.Clear();
            UnitPower.Forget();
        }
        Hooks.Costs.Run(() => BlueShip.Step(server));
        var found = new List<Counted>();
        var screens = new List<CloningScreens.Screen>();
        Hooks.Soldiers.Run(Rebuilding.Begin);
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
            if (GridScanner.Alive(entity) && entity.TryGet<CubeGridComponent>() is { GridClosing: false } grid && Sides.Of(server, entity) is Side.Yours or Side.Unknown)
            {
                found.Add(Read(entity, grid, screens));
                yield return true;
            }
        var steps = new Action[]
        {
            () => Hooks.Soldiers.Run(() => Rebuilding.End(found)),
            () => CloningScreens.Set(screens),
            () => Hooks.Cables.Run(() => EmptyPods(server, found)),
            () => Hooks.Cables.Run(() => CableGrid.Update(found)),
            () => Hooks.Make.Run(() => UnitPower.Update(found)),
            () => Hooks.People.Run(() => CentreLife.Update(server, found)),
            () => Hooks.Make.Run(() => Production.Update(found)),
            () => Hooks.Make.Run(() => Research.Update(found)),
            () => Hooks.Fog.Run(() => Fog.Radars(found)),
            () => Hooks.Costs.Run(Treasury.Update),
            () =>
            {
                if (!RtsView.Active && WorldState.Setup.Allies == 0 || !Hooks.Count.On)
                    return;
                Hooks.Count.Run(() => Economy.Count(found));
                StoreRoom.Update(server, found);
            },
        };
        foreach (var step in steps)
        {
            // It may be gone since it was read.
            found.RemoveAll(c => !GridScanner.Alive(c.Entity) || c.Grid.GridClosing);
            step();
            yield return true;
        }
    }

    private static readonly HashSet<string> Emptied = new(); // server thread: names of the drop pods seen to

    /// <summary>The game puts drop pods with charged batteries into a new world. Ours come empty, each once and only after it landed; in a loaded world they stay as they were.</summary>
    private static void EmptyPods(Session server, List<Counted> grids)
    {
        if (!FactoryWorld.Fresh)
            return;
        foreach (var grid in grids)
        {
            string name = grid.Grid.DisplayName.ToString() ?? "";
            if (!name.Contains("Drop Pod", StringComparison.OrdinalIgnoreCase) || Emptied.Contains(name)
                || grid.Entity.Data.TryGet<RigidBodyData>(out var body) && body.LinearVelocity.Length() > 0.3f
                || Army.GroundAt(server, grid.At) is not { } ground || (ground - grid.At).Length() > 30)
                continue;
            Emptied.Add(name);
            int batteries = 0;
            grid.Grid.VisitAllBlocksWithComponent<ResourceContainerComponent>(b =>
            {
                if (b.Entity.TryGet<CubeBlockComponent>() is not { } block || (string)block.Definition.UIData.Name != GridRules.BatteryBlock)
                    return;
                // The game takes it out of the cells inside by itself.
                b.ResourceEntity.GetWritePtr<ResourceContainerComponent.ResourceContainerData>().CurrentChargeValue = 0;
                batteries++;
            }, includeSubgrids: false);
            Log.Write($"\"{name}\": {batteries} batteries emptied.");
        }
    }

    private static Counted Read(Entity entity, CubeGridComponent grid, List<CloningScreens.Screen> screens)
    {
        var counts = new Dictionary<(string, float), int>();
        var tips = new List<(Vector3D, PowerableBlockComponent)>();
        float mass = 0;
        bool damaged = false;
        var stands = ConveyorTool.StandsOf(entity);
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            string name = (string)b.Definition.UIData.Name ?? "";
            var key = (name, b.Definition.DisplaySize);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            mass += b.Definition.Mass;
            damaged |= !b.IsDestroyed && b.EffectiveBuildProgress < Army.WholeEnough;
            if (name == GridRules.PowerConnector && b is PowerableBlockComponent power)
                tips.Add((stands.Point(PowerTips.Of(b)), power));
            CloningScreens.Find(b, name, stands, screens);
        }, includeSubgrids: false);
        var blocks = counts.Select(c => new BlockTally(c.Key.Item1, c.Key.Item2, c.Value)).ToList();
        int its = counts.Values.Sum();
        blocks.AddRange(Ores.Hanging(grid, blocks));
        bool isFixed = GridScanner.Fixed(entity);
        bool building = isFixed || !GridRules.CanMove(blocks);
        var category = BlueShip.Or(stands.At, GridRules.Classify(blocks, mass, building, RtsView.Rules, links: building ? Joined.Of(grid, its) : null));
        var counted = new Counted(entity, grid, stands.At, blocks, mass, building, category, tips);
        if (category.Group != "Wreck") // nobody puts that together again
            Hooks.Soldiers.Run(() => Rebuilding.See(counted, isFixed, !building, damaged));
        return counted;
    }
}

/// <summary>Where a cable is tied to a power connector.</summary>
internal static class PowerTips
{
    /// <summary>The top of the block, seen from its grid.</summary>
    public static Vector3D Of(CubeBlockComponent block)
    {
        var at = block.Data.Get<RelativeTransform>();
        Vector3D low = new(double.MaxValue), high = new(double.MinValue);
        foreach (var cells in block.Definition.OccupiedGridCellsGroups)
        {
            var box = CubeGridCoords.GridToLocal(cells);
            low = new(Math.Min(low.X, box.Min.X), Math.Min(low.Y, box.Min.Y), Math.Min(low.Z, box.Min.Z));
            high = new(Math.Max(high.X, box.Max.X), Math.Max(high.Y, box.Max.Y), Math.Max(high.Z, box.Max.Z));
        }
        if (low.X > high.X)
            (low, high) = (default, new Vector3D(0, 1, 0)); // no shape known: just above its middle
        return new Place((Vector3D)at.Position, at.Orientation).Point(new Vector3D((low.X + high.X) / 2, high.Y - 0.1, (low.Z + high.Z) / 2));
    }

    public static IReadOnlyList<Vector3D> Of(CubeGridComponent grid)
    {
        List<Vector3D>? found = null;
        grid.VisitAllBlocksWithComponent<PowerableBlockComponent>(b =>
        {
            if ((string)b.Definition.UIData.Name == GridRules.PowerConnector)
                (found ??= new()).Add(Of(b));
        }, includeSubgrids: false);
        return found ?? (IReadOnlyList<Vector3D>)Array.Empty<Vector3D>();
    }
}
