using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>A block that is gone from a grid. <paramref name="Kind"/>: which one, <paramref name="At"/> and <paramref name="Turn"/>: where it stood, seen from the grid.
/// <paramref name="Free"/>: it only fell off and a welder has taken it already, so it costs nothing.</summary>
internal sealed record LostBlock(Guid Kind, Vector3 At, Quaternion Turn, ColorHSV? Paint, bool Free = false);

/// <summary>
/// Remembers what the player's buildings and crafts consisted of. Welders take the parts that fell off and put them back
/// for nothing, and build what was destroyed anew for its price. The game makes a grid of its own out of a part that
/// falls off, in which every block keeps its place: that is how it is found. What the player's own grinders take down stays down. For buildings it is also kept
/// with the world. What stood on a lost piston or hinge was a grid of its own and does not come back. Server thread.
/// </summary>
internal static class Rebuilding
{
    public const string InTheWay = "something is in the way";
    private const int MostTries = 4, MostTests = 4; // per block before it rests; blocks tested in one stroke
    private const int MostReattached = 10;        // blocks in one stroke
    private const double PieceReach = 150;        // metres from the building or craft to a part that fell off it

    private sealed class Gap
    {
        public LostBlock Block = null!;
        public (Vector3I, Guid) Key;
        public EntityCompositeDefinition Kind = null!;
        public CubeBlockDefinition Cube = null!;
        public EntityObjectBuilder? Kept; // the block itself, taken from the part that fell off
        public bool Free => Kept != null || Block.Free;
        public BoundingBoxI[] Cells = Array.Empty<BoundingBoxI>();
        public double Since = RtsView.Now; // when it was missed
        public double TryAt;   // not before that
        public int Tries;      // how often something was in the way
        public string? Why;
        public double AddedUntil; // it was put back just now, the grid may not count it yet
    }

    private sealed class Plan
    {
        public string Name = "";
        public bool Fixed;
        public Vector3D At;
        public int Version;
        public bool Read;
        public Dictionary<(Vector3I, Guid), LostBlock> Whole = new();
        public Dictionary<(Vector3I, Guid), Gap> Gaps = new();
        public double GroundUntil; // its owner is taking it down
        public bool Saved;         // the world's file has gaps of it
        public bool Piece;         // broke off a building that is still there, so the file is not about it
    }

    private static readonly Dictionary<Entity, Plan> Plans = new();
    private static readonly Dictionary<Entity, double> Rests = new(); // nobody goes there by themselves before that
    private static readonly HashSet<Entity> Told = new();             // the player knows that there is too little material for it
    private static readonly List<Entity> Hurt = new();                // they have something to repair

    /// <summary>Parts that fell off, what they belong to and which of its blocks they have.</summary>
    private static readonly Dictionary<Entity, (Entity Whole, HashSet<(Vector3I, Guid)> Keys)> Pieces = new();

    public static void Forget()
    {
        Pieces.Clear();
        Plans.Clear();
        Rests.Clear();
        Told.Clear();
        Hurt.Clear();
    }

    // ------------------------------------------------------------------ the census

    /// <summary>Before the player's grids are gone through.</summary>
    public static void Begin()
    {
        foreach (var gone in Plans.Keys.Where(e => !GridScanner.Alive(e)).ToList())
        {
            Plans.Remove(gone);
            Rests.Remove(gone);
            Told.Remove(gone);
        }
        Hurt.Clear();
    }

    /// <summary>After the player's grids were gone through: which of them are parts that fell off another one.</summary>
    public static void End(IReadOnlyList<Counted> found)
    {
        Pieces.Clear();
        var torn = Plans.Where(p => p.Value.Gaps.Count > 0 && GridScanner.Alive(p.Key)).ToList();
        if (torn.Count == 0)
            return;
        int most = torn.Max(p => p.Value.Gaps.Count);
        foreach (var one in found)
        {
            if (one.Grid.CubeBlockStorage.CubeBlockCount > 2 * most + 20)
                continue; // most of it belongs to nobody else
            // Those of a loaded world don't know any more that they broke off, but debris is debris.
            if (!one.Grid.SpawnedFromSplit && !(one.AsBuilding && !GridScanner.Fixed(one.Entity)))
                continue;
            // Not from under somebody who sits in it.
            bool taken = false;
            one.Grid.VisitAllBlocksWithComponent<SeatComponent>(s => taken |= s.HasPilot, includeSubgrids: false);
            if (taken)
                continue;
            var keys = new HashSet<(Vector3I, Guid)>();
            one.Grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
            {
                if (!b.Generated && !b.IsDestroyed && KeyOf(b, out _) is { } key)
                    keys.Add(key);
            }, includeSubgrids: false);
            var middle = GridScanner.Bounds(one.Entity)?.Center ?? one.At;
            var best = torn.Where(p => !ReferenceEquals(p.Key, one.Entity) && !Pieces.ContainsKey(p.Key) && (GridScanner.Bounds(p.Key)?.Distance(middle) ?? double.PositiveInfinity) < PieceReach)
                .Select(p => (Whole: p.Key, Fits: keys.Count(p.Value.Gaps.ContainsKey))).Where(p => p.Fits * 2 > keys.Count).OrderByDescending(p => p.Fits).ThenBy(p => GridScanner.Bounds(p.Whole)?.Distance(middle) ?? double.PositiveInfinity).FirstOrDefault();
            if (best.Whole == null)
                continue;
            Pieces[one.Entity] = (best.Whole, keys);
            Hurt.Remove(one.Entity); // whoever repairs goes to the whole
        }
    }

    /// <summary>One of the player's grids.</summary>
    /// <param name="building">It stands on the ground for good. Debris is neither a building nor <paramref name="moves"/>.</param>
    /// <param name="damaged">One of its blocks is.</param>
    public static void See(Counted seen, bool building, bool moves, bool damaged)
    {
        if (!building && !moves)
            return;
        if (!Plans.TryGetValue(seen.Entity, out var plan))
        {
            string name = seen.Grid.DisplayName.ToString() ?? "";
            plan = new Plan { Name = name, Fixed = building, At = seen.At, Piece = Plans.Values.Any(p => p.Fixed && Cable.Near(p.At, seen.At)) };
            Plans[seen.Entity] = plan;
            // From before the world was loaded.
            if (building && !plan.Piece && WorldState.LossAt(seen.At, plan.Name) is { } lost)
            {
                plan.Saved = true;
                foreach (var block in lost)
                    if (Cells(block, out _) is { Length: > 0 } cells)
                        plan.Whole[(cells[0].Min, block.Kind)] = block;
            }
        }
        Update(plan, seen.Grid);
        if (damaged || plan.Gaps.Values.Any(g => g.TryAt <= RtsView.Now || g.Tries < MostTries))
            Hurt.Add(seen.Entity);
        else
        {
            Rests.Remove(seen.Entity);
            Told.Remove(seen.Entity);
        }
    }

    /// <summary>Compares it with what it was.</summary>
    private static void Update(Plan plan, CubeGridComponent grid)
    {
        bool ground = RtsView.Now < plan.GroundUntil;
        var storage = grid.CubeBlockStorage;
        if (plan.Read && storage.Version == plan.Version && !(ground && plan.Gaps.Count > 0))
            return;
        (plan.Read, plan.Version) = (true, storage.Version);
        var there = new HashSet<(Vector3I, Guid)>();
        if (ground)
            plan.Whole.Clear();
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            if (b.Generated)
                return;
            if (KeyOf(b, out var block) is not { } key)
                return;
            there.Add(key);
            plan.Whole[key] = block;
        }, includeSubgrids: false);
        var gaps = new Dictionary<(Vector3I, Guid), Gap>();
        foreach (var (key, block) in plan.Whole.Where(w => !there.Contains(w.Key)).ToList())
        {
            // Something else was built there, or the game doesn't have that block any more.
            if (Cells(block, out var kind) is not { Length: > 0 } cells || !cells.All(storage.IsAreaEmpty))
            {
                plan.Whole.Remove(key);
                continue;
            }
            var gap = plan.Gaps.GetValueOrDefault(key) ?? new Gap { Key = key, Block = block, Kind = kind!, Cube = kind!.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>()!, Cells = cells };
            if (gap.Why == null && RtsView.Now > gap.AddedUntil)
                (gap.TryAt, gap.Tries) = (0, 0); // it may have a neighbour now to hold on to
            gaps[key] = gap;
        }
        bool changed = gaps.Count != plan.Gaps.Count || gaps.Keys.Any(k => !plan.Gaps.ContainsKey(k));
        plan.Gaps = gaps;
        if (plan.Fixed && !plan.Piece && changed | (plan.Saved && gaps.Count == 0))
            Save(plan);
    }

    private static void Save(Plan plan)
    {
        if (!plan.Fixed || plan.Piece)
            return;
        plan.Saved = plan.Gaps.Count > 0;
        WorldState.SetLoss(plan.At, plan.Name, plan.Gaps.Values.Select(g => g.Block with { Free = g.Free }).ToArray());
    }

    /// <summary>How a block is found again: its place in the grid and what it is.</summary>
    private static (Vector3I, Guid)? KeyOf(CubeBlockComponent b, out LostBlock block)
    {
        var at = b.Data.Get<RelativeTransform>();
        block = new LostBlock(b.Entity.GetComposition().Guid, (Vector3)at.Position, at.Orientation, b.Color);
        return Cells(b.Definition, block) is { Length: > 0 } cells ? (cells[0].Min, block.Kind) : null;
    }

    private static BoundingBoxI[]? Cells(LostBlock block, out EntityCompositeDefinition? kind)
    {
        kind = Singleton<DefinitionManager>.Instance.TryGetDefinition<EntityCompositeDefinition>(block.Kind, out var known) ? known : null;
        if (kind != null && !Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>().DefaultPrefabs.ContainsKey(kind))
            return null; // the game can't make a new one
        return kind?.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } cube ? Cells(cube, block) : null;
    }

    /// <summary>Which cells of the grid it fills.</summary>
    private static BoundingBoxI[] Cells(CubeBlockDefinition cube, LostBlock block)
    {
        var stands = new RelativeTransform(block.At, block.Turn);
        var toGrid = CubeGridCoords.MakeBlockToGridMatrix(stands);
        var cells = cube.OccupiedGridCellsGroups.Select(g => BoundingBoxI.TransformMaxInclusive(g, toGrid)).ToArray();
        return cells.Length > 0 ? cells : new[] { cube.ComputeBlockBoundsAndRotation(stands).Bounds };
    }

    // ------------------------------------------------------------------ for the welders

    /// <summary>Where the closest of the player's grids is that needs a welder, for those who look for work by themselves.</summary>
    /// <param name="not">The welder itself, if it is a craft.</param>
    public static Vector3D? Near(Vector3D at, double reach, Team hostile, Entity? not = null)
    {
        if (hostile || Hurt.Count == 0)
            return null;
        return Hurt.Where(e => !ReferenceEquals(e, not) && GridScanner.Alive(e) && !(Rests.TryGetValue(e, out double until) && RtsView.Now < until))
            .Select(e => (Grid: e, Away: GridScanner.Bounds(e)?.Distance(at) ?? double.PositiveInfinity)).Where(e => e.Away < reach).OrderBy(e => e.Away)
            .Select(e => (Vector3D?)e.Grid.Data.GetWorldTransform().Position).FirstOrDefault();
    }

    /// <summary>There is not enough to pay for it now: those who look for work by themselves leave it alone for a minute.</summary>
    /// <returns>True for the first time.</returns>
    public static bool Rest(Entity grid)
    {
        Rests[grid] = RtsView.Now + 60;
        return Told.Add(grid);
    }

    /// <summary>A welder found nothing more to do there, though something may be missing that can't be put back now.</summary>
    public static void Finished(Entity grid) => Rests[grid] = RtsView.Now + 10;

    /// <summary>The player's own people take it down, so what is gone is gone.</summary>
    public static void TakenDown(Entity grid)
    {
        if (Plans.TryGetValue(grid, out var plan))
            plan.GroundUntil = RtsView.Now + 6; // longer than from one census to the next
    }

    /// <summary>The building or craft a piece belongs to, or the grid itself when it is no such piece.</summary>
    public static Entity WholeOf(Entity grid) => Pieces.TryGetValue(grid, out var piece) && GridScanner.Alive(piece.Whole) ? piece.Whole : grid;

    /// <summary>Takes the parts that fell off and puts them back as they are, for nothing.</summary>
    /// <returns>True as long as there is something to do now.</returns>
    public static bool Reattach(CubeGridComponent grid, Vector3D at)
    {
        if (!Plans.TryGetValue(grid.Entity, out var plan))
            return false;
        Update(plan, grid);
        if (plan.Gaps.Count == 0)
            return false;
        double now = RtsView.Now;
        var storage = grid.CubeBlockStorage;
        // A part is taken once it has something to hold on to. It is only gone from where it lay a moment later.
        if (Take(plan, grid.Entity, keys => keys.Any(k => plan.Gaps.TryGetValue(k, out var gap) && Touches(storage, gap))))
            return true;
        bool worked = false;
        int tests = 0;
        foreach (var gap in Closest(plan, grid, at).Where(g => g.Free && now >= g.TryAt).Take(MostReattached).ToList())
        {
            if (tests >= MostTests)
                break;
            if (Place(grid, gap, gap.Kept ?? New(gap, 1), now) == null)
                worked = true;
            else
                tests++;
        }
        return worked || plan.Gaps.Values.Any(g => g.AddedUntil > now) && plan.Gaps.Values.Any(g => g.Free);
    }

    /// <summary>Takes down the pieces of a grid that lie around; their blocks wait to be put back.</summary>
    private static bool Take(Plan plan, Entity whole, Func<HashSet<(Vector3I, Guid)>, bool> good)
    {
        bool any = false;
        foreach (var (piece, about) in Pieces.Where(p => ReferenceEquals(p.Value.Whole, whole)).ToList())
        {
            if (!GridScanner.Alive(piece) || piece.TryGet<CubeGridComponent>() is not { GridClosing: false } grid || !good(about.Keys))
                continue;
            Pieces.Remove(piece);
            TakenDown(piece); // nobody is to build it anew over there
            var blocks = new List<CubeBlockComponent>();
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(blocks.Add, includeSubgrids: false);
            int left = 0, taken = 0;
            foreach (var block in blocks.Where(b => !b.Generated))
            {
                if (block.IsDestroyed || KeyOf(block, out _) is not { } key || !plan.Gaps.TryGetValue(key, out var gap) || gap.Free || gap.AddedUntil > RtsView.Now)
                {
                    left++;
                    continue;
                }
                // With its settings and what is in it, but whole: with the side broken that holds it, it would fall off for ever.
                gap.Kept = block.Entity.Scene.EntitySerializer.Serialize(block.Entity);
                if (gap.Kept.TryGetOB<BreakableBlockComponent, BreakableBlockObjectBuilder>() is { } breaks)
                    breaks.DamagedFractures = null;
                (gap.TryAt, gap.Tries, gap.Why) = (0, 0, null);
                grid.RemoveBlock(block);
                taken++;
            }
            if (left == 0)
                foreach (var support in blocks.Where(b => b.Generated))
                    grid.RemoveBlock(support);
            if (taken == 0)
                continue;
            any = true;
            Log.Write($"Takes {taken} blocks that fell off \"{plan.Name}\" to put them back, {left} stay.");
        }
        if (any)
            Save(plan);
        return any;
    }

    /// <summary>Puts back what was destroyed, the closest to the welder first. The new blocks are hardly begun, welding goes on from there.</summary>
    /// <param name="blocks">How many blocks' worth of welding is left in this stroke.</param>
    /// <param name="lacks">Why nothing could be put back, or null.</param>
    /// <returns>False when there is nothing more to do.</returns>
    public static bool PutBack(CubeGridComponent grid, Vector3D at, double blocks, Team hostile, out string? lacks)
    {
        lacks = null;
        if (!Plans.TryGetValue(grid.Entity, out var plan))
            return false;
        Update(plan, grid);
        if (plan.Gaps.Count == 0)
            return false;
        double now = RtsView.Now;
        bool placed = false, waits = false;
        int tests = 0;
        // Nobody pays for what lies around whole.
        var fell = Pieces.Where(p => ReferenceEquals(p.Value.Whole, grid.Entity) && GridScanner.Alive(p.Key)).SelectMany(p => p.Value.Keys).ToHashSet();
        foreach (var gap in Closest(plan, grid, at))
        {
            if (gap.Free || now < gap.TryAt)
            {
                waits |= gap.Tries < MostTries;
                lacks ??= gap.Why;
                continue;
            }
            // In the first moments nobody knows yet whether it fell off or was destroyed.
            if (fell.Contains(gap.Key) || now < gap.Since + 3)
            {
                waits = true;
                continue;
            }
            if (blocks <= 0 || tests++ >= MostTests)
            {
                waits = true;
                break;
            }
            float begun = (float)Math.Clamp(blocks, 0.1, 1);
            string? not = null;
            string? why = Place(grid, gap, New(gap, begun), now, () => (not = Treasury.PayRepair(Army.PartsOf(gap.Cube, 0, begun), hostile)) == null);
            if (not != null)
            {
                lacks = placed ? null : not;
                return true;
            }
            if (why == null)
            {
                placed = true;
                blocks--;
                continue;
            }
            // Maybe it is a part that fell off and leans there.
            if (why == InTheWay && Take(plan, grid.Entity, _ => true))
                (gap.TryAt, gap.Tries, gap.Why) = (now + 1, 0, null);
            waits |= gap.Tries < MostTries;
            lacks ??= gap.Why;
        }
        if (placed)
            lacks = null;
        return placed || waits;
    }

    private static bool Touches(ICubeBlockStorage storage, Gap gap) => gap.Cells.Any(c => !storage.IsAreaEmpty(c.Inflate(1)));

    /// <summary>What could be put back now, because it has a neighbour.</summary>
    private static List<Gap> Closest(Plan plan, CubeGridComponent grid, Vector3D at)
    {
        Vector3D from = ConveyorTool.StandsOf(grid.Entity).Inverse.Point(at);
        return plan.Gaps.Values.Where(g => Touches(grid.CubeBlockStorage, g)).OrderBy(g => ((Vector3D)g.Block.At - from).LengthSquared()).ToList();
    }

    /// <summary>A new block, with an empty battery like those of new buildings.</summary>
    private static EntityObjectBuilder New(Gap gap, float progress)
    {
        var builder = Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>().GetDefaultOBFor(gap.Kind);
        builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = new RelativeTransform(gap.Block.At, gap.Block.Turn);
        var cube = builder.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
        (cube.Color, cube.BuildProgress) = (gap.Block.Paint, progress);
        BlockSettings.EmptyBattery(builder);
        return builder;
    }

    /// <summary>Puts one block into its place.</summary>
    /// <param name="pay">Asked when it fits. False: it stays out.</param>
    /// <returns>Null when it is there, else why not; "" when it has nothing to hold on to or was not paid.</returns>
    private static string? Place(CubeGridComponent grid, Gap gap, EntityObjectBuilder builder, double now, Func<bool>? pay = null)
    {
        var owner = grid.Entity.TryGet<OwnershipComponent>()?.Owner ?? default;
        OwnershipSessionComponent.ChangeOwnership(builder, owner);
        var can = new BlockPlacementTester(grid.Entity.GetSession(), Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>(), owner)
            .IsPlacementPossible(new GridPlacementTarget(grid), new List<EntityObjectBuilder> { builder });
        if (can != BuildResultEnum.Success)
        {
            gap.Tries++;
            gap.TryAt = now + (gap.Tries < MostTries ? 3 : can == BuildResultEnum.FailedMissingMountPoint ? 15 : 120); // the side it hangs on may be welded first
            gap.Why = can == BuildResultEnum.FailedMissingMountPoint ? null : InTheWay;
            return gap.Why ?? "";
        }
        if (pay != null && !pay())
            return "";
        // The grid only counts it a moment later.
        (gap.TryAt, gap.AddedUntil, gap.Why) = (now + 3, now + 3, null);
        bool kept = gap.Kept != null;
        (gap.Kept, gap.Block) = (null, gap.Block with { Free = false });
        try { grid.HierarchyComponent.AddChild(builder); }
        catch (Exception e) when (kept)
        {
            // Better a new one than none, and still for nothing.
            Log.Write($"A block that fell off can't be put back as it was: {e.Message}");
            (gap.AddedUntil, gap.Block) = (0, gap.Block with { Free = true });
            return "";
        }
        return null;
    }
}
