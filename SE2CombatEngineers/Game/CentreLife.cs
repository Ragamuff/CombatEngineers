using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Population centres on the server side: takes what they use out of everything connected to them, has their
/// power connector draw their electricity, and lets them grow. The numbers are in PopulationRules.
/// </summary>
internal static class CentreLife
{
    /// <summary>How much faster everything grows with the debug switch.</summary>
    public const double FastSpeed = 60;
    private const int PassesUntilGone = 30;
    private const double SecondsBetweenWrites = 15, SecondsPlacing = 15;

    private static readonly Guid[] Items =
    {
        BlockCopies.Water, new("cb651320-76fb-413d-bdde-c46f35b7180d"), BlockCopies.Coal, Guid.Empty, BlockCopies.PlateItem, BlockCopies.Steam,
    };

    // Server thread.
    private sealed class Keep
    {
        public readonly double[] Store = new double[PopulationRules.Resources.Count]; // taken, but not used up yet
        public int Missed;
        public double Cut = 1; // of the electricity it could have, when the net gives less than it seemed
    }
    private static readonly List<(Vector3D At, Keep Keep)> Keeps = new();
    private static double _last, _written;

    // Replaced as a whole. What power connectors of centres draw, in kW.
    private static volatile Dictionary<PowerableBlockComponent, double> _draws = new();

    /// <summary>A centre whose building is being replaced by a bigger one.</summary>
    public sealed record Swap(Vector3D From, int FromBlocks, Vector3D To, int ToBlocks, double Until);
    private static volatile Swap? _swap;
    private static volatile bool _swapReady;
    private static (Vector3D At, double Until)[]? _placing; // replaced as a whole

    public static double Speed => DebugMenu.FastGrowth ? FastSpeed : 1;

    public static void Forget()
    {
        Keeps.Clear();
        _draws = new();
        _swap = null;
        _last = 0;
    }

    /// <summary>Any thread. Stages of all centres of the player, also one that was placed a moment ago.</summary>
    public static IReadOnlyCollection<int> Stages()
    {
        var stages = WorldState.Centres.Where(c => !c.Gone).Select(c => c.Stage).ToList();
        if (Volatile.Read(ref _placing) is { } placing && RtsView.Now < placing[0].Until && WorldState.CentreAt(placing[0].At) == null)
            stages.Add(0);
        stages.AddRange(Enumerable.Repeat(0, Construction.Centres));
        return stages;
    }

    /// <summary>Any thread. A centre has just been ordered here.</summary>
    public static void OnPlaced(Vector3D at)
    {
        Volatile.Write(ref _placing, new[] { (at, RtsView.Now + SecondsPlacing) });
        Census.Soon();
    }

    /// <summary>Client. The bigger building is about to be placed; nothing new is founded there meanwhile.</summary>
    public static void BeginSwap(Swap swap)
    {
        _swapReady = false;
        _swap = swap;
    }

    /// <summary>Client. It stands, or it did not work out.</summary>
    public static void EndSwap(bool placed)
    {
        if (placed)
            _swapReady = true;
        else
            _swap = null;
        Census.Soon();
    }

    public static bool Swapping => _swap != null;

    private static int _called; // people who left since the last step

    /// <summary>Any thread. People are trained or go away for good.</summary>
    /// <remarks>They go with the next step.</remarks>
    public static void Call(int people) => Interlocked.Add(ref _called, people);

    /// <summary>Whenever the game asks a block how much it uses.</summary>
    public static void OnDraw(PowerableBlockComponent block, ref FixedPoint amount)
    {
        if (_draws is { Count: > 0 } draws && draws.TryGetValue(block, out double more))
            amount += (FixedPoint)more;
    }

    /// <summary>Server thread.</summary>
    public static void Update(Session server, List<Counted> grids)
    {
        double now = RtsView.Now, seconds = _last == 0 ? 0 : Math.Clamp(now - _last, 0, 5);
        _last = now;
        var rules = RtsView.Rules;
        if (_swap is { } swap)
        {
            if (_swapReady)
                Finish(server, grids, swap);
            else if (now > swap.Until)
                _swap = null;
            else
                return; // two buildings of the same centre at once: wait
        }

        var old = WorldState.Centres;
        var centres = new List<Centre>();
        var draws = new Dictionary<PowerableBlockComponent, double>();
        var hungry = new List<(List<CubeGridComponent> Net, PowerableBlockComponent Block, double Wants, Keep Keep)>();
        bool write = now - _written > SecondsBetweenWrites;
        foreach (var grid in grids)
        {
            if (!grid.AsBuilding)
                continue;
            var was = Array.Find(old, c => Cable.Near(c.At, grid.At));
            if (GridRules.People(grid.Blocks) == 0 && was == null)
                continue;
            bool whole = grid.Category is { Complete: true, Group: DesignGroups.Population };
            if (was == null && !whole || centres.Any(c => Cable.Near(c.At, grid.At)))
                continue;
            int built = GridRules.StageOf(grid.Blocks, rules);
            var keep = KeepOf(grid.At);
            keep.Missed = 0;
            if (was == null)
            {
                was = new Centre(grid.At, built, 0, new double[PopulationRules.Resources.Count], built, true);
                write = true;
                Log.Write($"New population centre: {GridRules.Centre(built)}.");
            }
            // Someone built it bigger by hand.
            int stage = Math.Max(was.Stage, built);
            if (was.People < 0)
                was = was with { People = GridRules.People(grid.Blocks) };
            double development = stage > was.Stage ? 0 : was.Development;
            if (!whole)
            {
                centres.Add(was with { At = grid.At, Stage = stage, Development = development, Supplied = new double[was.Supplied.Length], Built = built, Running = false, Gone = false });
                continue;
            }
            int off = WorldState.OffAt(grid.At);
            var supplied = Feed(grid, keep, stage, seconds, rules, off);
            if (grid.Tips.Count > 0)
            {
                var block = grid.Tips[0].Block;
                // Its own battery is for its own lights. It only takes what something makes.
                if (!PopulationRules.Off(off, PopulationRules.Electricity) && CableGrid.HasGenerator(grid))
                {
                    double wants = PopulationRules.Wanted(stage, PopulationRules.Electricity, rules);
                    hungry.Add((CableGrid.Net(grid), block, wants, keep));
                    // Asked before it draws anything, the block says yes for the little it uses itself.
                    double drawn = _draws.GetValueOrDefault(block);
                    if (drawn <= 0)
                        keep.Cut = PopulationRules.Cut(keep.Cut, true); // or it would never ask again
                    else
                    {
                        keep.Cut = PopulationRules.Cut(keep.Cut, block.Supplied || !block.Enabled || !block.Functional); // broken is not short of power
                        supplied[PopulationRules.Electricity] = block.Supplied && wants > 0 ? Math.Min(1, drawn / wants) : 0;
                    }
                }
            }
            PopulationRules.Raise(supplied, DebugMenu.Prosperity);
            var (next, grown) = PopulationRules.Grow(stage, development, supplied, seconds / 60 * Speed, rules);
            if (next > stage)
            {
                write = true;
                Log.Write($"A population centre grew into a {GridRules.Centre(next)}.");
            }
            double people = was.People + PopulationRules.PeoplePerMinute(stage, supplied, rules) * seconds / 60 * Speed;
            centres.Add(new Centre(grid.At, next, grown, supplied, built, true) { People = people });
        }
        Portion(hungry, draws);
        // One that is gone can come back when its deletion is taken back.
        foreach (var lost in old.Where(o => !centres.Any(c => Cable.Near(c.At, o.At))))
            if (++KeepOf(lost.At).Missed <= PassesUntilGone)
                centres.Add(lost with { Running = false, Gone = true });
            else
            {
                Keeps.RemoveAll(k => Cable.Near(k.At, lost.At));
                write = true;
            }
        // Those who were called up come from where most people are. Below 0: some were sent home again, to the biggest one.
        int called = Interlocked.Exchange(ref _called, 0);
        if (called < 0 && centres.Count > 0)
        {
            int most = centres.IndexOf(centres.MaxBy(c => c.People)!);
            centres[most] = centres[most] with { People = centres[most].People - called };
            write = true;
        }
        for (int left = called; left > 0 && centres.Count > 0; )
        {
            int most = centres.IndexOf(centres.MaxBy(c => c.People)!), go = Math.Min(left, (int)Math.Max(0, centres[most].People));
            if (go == 0)
                break;
            centres[most] = centres[most] with { People = centres[most].People - go };
            left -= go;
            write = true;
        }
        if (write)
            _written = now;
        WorldState.Set(centres.ToArray(), write);

        var before = _draws;
        _draws = draws;
        foreach (var block in before.Keys.Union(draws.Keys).ToList())
            if (before.GetValueOrDefault(block) != draws.GetValueOrDefault(block) && GridScanner.Alive(block.Entity))
                block.UpdateConsumedResource();
    }

    /// <summary>What there is on each net goes to its centres, each gets the same part of what it wants.</summary>
    private static void Portion(List<(List<CubeGridComponent> Net, PowerableBlockComponent Block, double Wants, Keep Keep)> hungry, Dictionary<PowerableBlockComponent, double> draws)
    {
        var left = hungry.ToList();
        while (left.Count > 0)
        {
            var first = left[0];
            var same = left.Where(h => ReferenceEquals(h.Block, first.Block) || first.Net.Any(g => ReferenceEquals(g, h.Net[0]))).ToList();
            left.RemoveAll(same.Contains);
            var (could, used) = Economy.Net(first.Net);
            double drawn = same.Sum(h => h.Block.Supplied ? _draws.GetValueOrDefault(h.Block) : 0), wants = same.Sum(h => h.Wants);
            foreach (var h in same)
                draws[h.Block] = h.Wants * PopulationRules.Share(could, Math.Max(0, used - drawn), wants, h.Keep.Cut);
        }
    }

    private static Keep KeepOf(Vector3D at)
    {
        foreach (var (where, known) in Keeps)
            if (Cable.Near(where, at))
                return known;
        var made = new Keep();
        Keeps.Add((at, made));
        return made;
    }

    /// <summary>Uses up what the centre needs for this time. Gives how much of it there was, for every resource.</summary>
    private static double[] Feed(Counted grid, Keep keep, int stage, double seconds, RuleSettings rules, int off)
    {
        var supplied = new double[PopulationRules.Resources.Count];
        for (int r = 0; r < supplied.Length; r++)
        {
            if (r == PopulationRules.Electricity || PopulationRules.Off(off, r) || !Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(Items[r], out var item))
                continue;
            double wants = PopulationRules.Wanted(stage, r, rules), use = wants * seconds / 60;
            if (keep.Store[r] < Math.Max(use, 1e-6))
                // Whole pieces: there is no half steel plate.
                keep.Store[r] += Take(grid, item, Math.Ceiling(Math.Max(wants / 6, use)));
            double used = Math.Min(use, keep.Store[r]);
            supplied[r] = use <= 0 ? keep.Store[r] > 0 ? 1 : 0 : used / use;
            keep.Store[r] -= used;
        }
        return supplied;
    }

    private static double Take(Counted grid, ItemDefinition item, double amount)
    {
        if (grid.Entity.TryGet<ConveyorSystemComponent>() is not { } system)
            return 0;
        var sources = new HashSet<InventoryComponent>();
        foreach (var own in system.IterateAllInventories())
            sources.Add(own);
        var led = new List<InventoryComponent>();
        grid.Grid.VisitAllBlocksWithComponent<ConnectorComponent>(c =>
        {
            if (!c.IsConnected || !system.HasNodeWithSubgraphId(c.Entity.DEntity, 0))
                return;
            // Going through it to the end already gives it back; a second time is an error.
            var reached = ConveyorSystemComponent.IterateReachableInventories(system.GetNodeBySubgraphId(c.Entity.DEntity, 0), system, item, followEdgeDirection: false, mustContainTheItem: true);
            foreach (var inventory in reached)
                led.Add(inventory);
        }, includeSubgrids: false);
        sources.UnionWith(SteamPower.Led(system, item, led));
        double got = 0;
        foreach (var source in sources)
        {
            // Steam generators, reactors and boilers keep what they are going to burn.
            if (BlockCopies.Inventories.TryGetValue(source.Definition.Guid, out var role) && (role is BlockRole.Engine or BlockRole.Reactor || role == BlockRole.Boiler && item.Guid != BlockCopies.Steam))
                continue;
            double take = Math.Min(amount - got, Math.Floor((double)source.CountItem(item)));
            if (take < 1)
                continue;
            got += (double)source.RemoveItemByDef(item, (FixedPoint)take).Amount;
            if (got >= amount)
                break;
        }
        return got;
    }

    /// <summary>The bigger building stands: cables, goods and development move over, and the old one goes.</summary>
    private static void Finish(Session server, List<Counted> grids, Swap swap)
    {
        _swap = null;
        // Both can have their origin in the same place, so the number of blocks tells them apart.
        static int Size(Counted g) => g.Blocks.Sum(b => b.Count);
        var bigger = grids.Where(g => Cable.Near(g.At, swap.To)).MinBy(g => Math.Abs(Size(g) - swap.ToBlocks));
        var old = grids.Where(g => Cable.Near(g.At, swap.From) && !ReferenceEquals(g, bigger)).MinBy(g => Math.Abs(Size(g) - swap.FromBlocks));
        if (bigger == null || old == null)
        {
            Log.Write("Growing: the old or the new building was not found, both stay.");
            return;
        }
        if (bigger.Tips.Count > 0)
        {
            var tips = old.Tips.Select(t => t.At).ToList();
            Vector3D Moved(Vector3D end) => tips.Any(t => Cable.Near(t, end)) ? bigger.Tips.MinBy(t => (t.At - end).LengthSquared()).At : end;
            WorldState.Change(cables => cables.Select(c => new Cable(Moved(c.A), Moved(c.B))).Distinct().ToArray());
        }
        double left = 0;
        if (old.Entity.TryGet<ConveyorSystemComponent>() is { } from && bigger.Entity.TryGet<ConveyorSystemComponent>() is { } to)
        {
            var into = to.IterateAllInventories().ToList();
            foreach (var inventory in from.IterateAllInventories().ToList())
                foreach (var kind in inventory.Items.ToArray().Select(i => i.Definition).Distinct().ToList())
                {
                    foreach (var target in into)
                        if (inventory.CountItem(kind) is var amount && amount > 0)
                            inventory.TransferByDef(target, kind, null, amount, allowPartial: true);
                    left += (double)inventory.CountItem(kind);
                }
        }
        WorldState.Set(WorldState.Centres.Select(c => Cable.Near(c.At, swap.From) ? c with { At = bigger.At } : c).ToArray(), true);
        WorldState.Moved(swap.From, bigger.At);
        Keeps.RemoveAll(k => Cable.Near(k.At, swap.From));
        foreach (var part in Docking.Parts(old.Grid.Entity))
            server.MarkEntityForClose(part);
        grids.Remove(old);
        Docking.OnPlaced(bigger.At); // the conveyors are free only now
        Log.Write($"Growing: the building was replaced.{(left > 0 ? $" {left:0} items did not fit." : "")}");
    }
}
