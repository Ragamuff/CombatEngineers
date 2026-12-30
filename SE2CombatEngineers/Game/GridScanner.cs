using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Something that can be clicked in the command view.</summary>
internal abstract record Selectable(Entity Entity, string Name, Health? Health);

/// <summary>One grid in the world with its category, as of the last scan.</summary>
internal sealed record ScannedGrid(Entity Entity, string Name, Health? Health, IReadOnlyList<BlockTally> Blocks, float MassKg, bool AsBuilding, Classification Category, Side Side)
    : Selectable(Entity, Name, Health)
{
    /// <summary>Its connectors, seen from the grid.</summary>
    public IReadOnlyList<Port> Ports { get; init; } = Array.Empty<Port>();

    /// <summary>Where cables are tied to it, seen from the grid.</summary>
    public IReadOnlyList<Vector3D> Tips { get; init; } = Array.Empty<Vector3D>();

    /// <summary>Whether its containers are joined to its connectors.</summary>
    public Links? Links { get; init; }
}

/// <summary>The player's own character, also while sitting in a craft.</summary>
internal sealed record Commander(Entity Entity, string Name, Health? Health) : Selectable(Entity, Name, Health);

/// <summary>A soldier of ours, or somebody hostile.</summary>
internal sealed record Trooper(Entity Entity, string Name, Health? Health, Person Person) : Selectable(Entity, Name, Health);

/// <summary>
/// Reads the client's grids and sorts them with GridRules. Everything here runs in the world step
/// (client scene). A pass is spread over frames so a big world doesn't hitch.
/// </summary>
internal static class GridScanner
{
    /// <summary>Single-block grids are wheels, rotor heads and debris, not something to select.</summary>
    private const int MinBlocks = 2;
    private const double MaxMsPerFrame = 3, SecondsBetweenPasses = 1;

    /// <summary>The player's building/unit choice per grid, for this session.</summary>
    private static readonly Dictionary<Entity, bool> Choice = new();
    /// <summary>The most blocks and strength each grid ever had, so blocks that were taken off count as missing.</summary>
    private static readonly Dictionary<Entity, (int Blocks, float Strength)> Whole = new();
    private static readonly HashSet<string> SeenNames = new();
    private static readonly LinkMemory Joined = new();

    private static Entity[]? _pass;
    private static int _next;
    private static double _nextPassAt;
    private static readonly List<ScannedGrid> Found = new();

    /// <summary>Result of the last complete pass.</summary>
    public static ScannedGrid[] Grids { get; private set; } = Array.Empty<ScannedGrid>();

    public static void Clear()
    {
        Choice.Clear();
        Whole.Clear();
        Joined.Forget();
        Grids = Array.Empty<ScannedGrid>();
        Restart();
    }

    /// <summary>Start a new pass on the next step.</summary>
    public static void Restart()
    {
        _pass = null;
        _nextPassAt = 0;
    }

    /// <summary>Does up to MaxMsPerFrame of scanning.</summary>
    public static void Step(Session client, RuleSettings rules, double now)
    {
        if (_pass == null)
        {
            if (now < _nextPassAt)
                return;
            _pass = client.GetEntitiesOfType<CubeGridComponent>().ToArray();
            _next = 0;
            Found.Clear();
        }

        long start = Stopwatch.GetTimestamp();
        while (_next < _pass.Length)
        {
            var entity = _pass[_next++];
            if (Alive(entity) && entity.TryGet<CubeGridComponent>() is { GridClosing: false } grid && Read(client, grid, rules) is { } scanned)
                Found.Add(scanned);
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > MaxMsPerFrame)
                return;
        }

        Grids = Found.ToArray();
        _pass = null;
        _nextPassAt = now + SecondsBetweenPasses;
        foreach (var gone in Choice.Keys.Where(e => !Alive(e)).ToList())
            Choice.Remove(gone);
        foreach (var gone in Whole.Keys.Where(e => !Alive(e)).ToList())
            Whole.Remove(gone);
    }

    /// <summary>The same grid as of the last pass, or null if it has gone.</summary>
    public static ScannedGrid? Latest(ScannedGrid grid) => Array.Find(Grids, g => ReferenceEquals(g.Entity, grid.Entity));

    /// <summary>Switches a grid between building and unit and shows the result at once.</summary>
    public static ScannedGrid Toggle(ScannedGrid grid, RuleSettings rules)
    {
        bool building = Choice[grid.Entity] = !grid.AsBuilding;
        var links = grid.Links ?? (grid.Entity.TryGet<CubeGridComponent>() is { } blocks ? Pipes.Of(blocks) : null);
        var changed = grid with { AsBuilding = building, Links = links, Category = GridRules.Classify(grid.Blocks, grid.MassKg, building, rules, StageOf(grid.Entity), links) };
        int i = Array.IndexOf(Grids, grid);
        if (i >= 0)
            Grids[i] = changed;
        Restart(); // a pass already under way may have read the old choice
        return changed;
    }

    private static ScannedGrid? Read(Session client, CubeGridComponent grid, RuleSettings rules)
    {
        var counts = new Dictionary<(string, float), int>();
        float mass = 0, strength = 0, left = 0;
        int total = 0, damaged = 0;
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            total++;
            mass += b.Definition.Mass;
            // Damage lowers the integrity, grinding the build progress. Both are 1 on a whole block. Strong blocks weigh more.
            float max = b.Definition.MaxHealth, intact = Math.Clamp(b.EffectiveIntegrity, 0f, 1f) * Math.Clamp(b.BuildProgress, 0f, 1f);
            strength += max;
            left += max * intact;
            if (intact < 0.995f)
                damaged++;
            // The key ("ToolDrill"), not ToString(): that gives the translated name.
            string name = (string)b.Definition.UIData.Name ?? "";
            var key = (name, b.Definition.DisplaySize);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }, includeSubgrids: false);
        if (total < MinBlocks)
            return null;
        var whole = Whole.GetValueOrDefault(grid.Entity);
        Whole[grid.Entity] = whole = (Math.Max(whole.Blocks, total), Math.Max(whole.Strength, strength));

        var blocks = counts.Select(kv => new BlockTally(kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
        blocks.AddRange(Ores.Hanging(grid, blocks));
        foreach (var b in blocks)
            if (SeenNames.Add(b.Name))
                Log.Write($"Block name seen: {b.Name} ({b.SizeMetres:0.##} m)");

        if (!Choice.TryGetValue(grid.Entity, out bool building))
        {
            // A grid fixed to the ground is a building. Otherwise it is a unit if it can move at all.
            bool isFixed = Fixed(grid.Entity);
            building = isFixed || !GridRules.CanMove(blocks);
        }
        Links? links = building ? Joined.Of(grid, total) : null;
        return new ScannedGrid(grid.Entity, grid.DisplayName.ToString() ?? "", Health.OfGrid(left, whole.Strength, damaged, whole.Blocks - total), blocks, mass, building,
            BlueShip.Or(grid.Entity.Data.GetWorldTransform().Position, GridRules.Classify(blocks, mass, building, rules, StageOf(grid.Entity), links)), Sides.Of(client, grid.Entity)) { Links = links, Ports = Ports.Of(grid), Tips = building ? PowerTips.Of(grid) : Array.Empty<Vector3D>() };
    }

    /// <summary>What a population centre has grown to, 0 for everything else.</summary>
    private static int StageOf(Entity entity) => WorldState.CentreAt(entity.Data.GetWorldTransform().Position)?.Stage ?? 0;

    /// <summary>The box around a grid in its own space.</summary>
    public static BoundingBox? LocalBox(Entity entity) =>
        Alive(entity) && entity.Data.TryGet<BoundingBoxData>(out var local) ? new BoundingBox((Vector3)local.BoundingBox.Min, (Vector3)local.BoundingBox.Max) : null;

    /// <summary>The box around a grid or character in the world right now, or null if it has gone.</summary>
    public static OrientedBoundingBoxD? Bounds(Entity entity)
    {
        if (!Alive(entity) || !entity.Data.TryGet<BoundingBoxData>(out var local))
            return null;
        var box = new BoundingBoxD((Vector3D)local.BoundingBox.Min, (Vector3D)local.BoundingBox.Max);
        return WorldTransform.TransformOriented(in box, entity.Data.GetWorldTransform());
    }

    public static bool Alive(Entity entity) => entity.Scene is { } scene && scene.IsEntityAlive(entity.DEntity);

    /// <summary>Fixed to the ground. On either side: the server knows the mass of such a grid too, only the client has it as endless.</summary>
    public static bool Fixed(Entity entity) => entity.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss.GridPhysicsComponent>() is { GridMotionType: BodyArgs.Motion.Static }
        || entity.Data.TryGet<RigidBodyMassProperties>(out var body) && body.InvMass == 0;
}
