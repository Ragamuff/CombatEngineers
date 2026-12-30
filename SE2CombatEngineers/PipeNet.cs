using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>A conveyor opening of a block, seen from its grid.</summary>
/// <param name="Block">Number of the block it is in.</param>
/// <param name="Width">In metres. Liquid openings are a little wider, so they never fit solid ones.</param>
public readonly record struct Opening(int Block, Vector3D At, Vector3D Out, double Width);

/// <summary>Follows conveyors from opening to opening, to see whether containers are joined to connectors.</summary>
public static class PipeNet
{
    // The points in the models lie a few millimetres off the face of their block.
    private const double Along = 0.2, Beside = 0.1, SameWidth = 0.002, Cell = 0.5;

    /// <param name="names">Name key of every block, by its number.</param>
    public static Links Of(IReadOnlyList<string> names, IReadOnlyList<Opening> openings)
    {
        var group = new int[names.Count];
        for (int i = 0; i < group.Length; i++)
            group[i] = i;
        int Root(int i)
        {
            while (group[i] != i)
                i = group[i] = group[group[i]];
            return i;
        }

        // Which blocks meet, for solids and for liquids.
        var met = new List<(int A, int B, bool Liquid)>();
        var near = new Dictionary<Vector3I, List<int>>();
        for (int i = 0; i < openings.Count; i++)
        {
            var cell = CellOf(openings[i].At);
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (near.TryGetValue(cell + new Vector3I(x, y, z), out var others))
                            foreach (int other in others)
                                if (openings[i].Block != openings[other].Block && Meet(openings[i], openings[other]))
                                {
                                    group[Root(openings[i].Block)] = Root(openings[other].Block);
                                    met.Add((openings[i].Block, openings[other].Block, PipeNet.Liquid(openings[i].Width)));
                                }
            if (!near.TryGetValue(cell, out var here))
                near[cell] = here = new();
            here.Add(i);
        }

        bool Joined(string container, string connector)
        {
            var from = Enumerable.Range(0, names.Count).Where(i => names[i] == container).Select(Root).ToHashSet();
            return Enumerable.Range(0, names.Count).Any(i => names[i] == connector && from.Contains(Root(i)));
        }
        // Whether every block of a kind has all of these in its own net, one of each set.
        bool Each(Func<string, bool> block, params string[][] needs)
        {
            foreach (int i in Enumerable.Range(0, names.Count).Where(i => block(names[i])))
            {
                int root = Root(i);
                if (!needs.All(any => Enumerable.Range(0, names.Count).Any(j => any.Contains(names[j]) && Root(j) == root)))
                    return false;
            }
            return true;
        }
        string[] Containers = { GridRules.ContainerBlock, GridRules.LiquidContainer }, Solid = { GridRules.ContainerBlock }, SolidPort = { GridRules.ConnectorBlock },
            Liquid = { GridRules.LiquidContainer }, LiquidPort = { GridRules.LiquidConnector };
        return new Links(Joined(GridRules.ContainerBlock, GridRules.ConnectorBlock), Joined(GridRules.LiquidContainer, GridRules.LiquidConnector),
            Each(n => n == GridRules.DrillBlock, Containers, SolidPort) && Each(n => n == GridRules.Pump, Liquid, LiquidPort),
            Each(n => n == GridRules.Boiler, Solid, SolidPort, Liquid, LiquidPort), Leads(names, met, false), Leads(names, met, true),
            Each(n => n == GridRules.WelderBlock, Solid, SolidPort),
            Each(n => n is GridRules.OxygenTank or GridRules.HydrogenTank, LiquidPort),
            string.Join("|", GridRules.Fed.Where(f => !(f.Liquid ? Each(n => n == f.Key, Liquid, LiquidPort) : Each(n => n == f.Key, Solid, SolidPort))).Select(f => f.Key)));
    }

    private static bool HasSides(string name) => name is GridRules.CloningMachine or GridRules.BigCloningMachine or GridRules.StorageManager or GridRules.ResearchModule or GridRules.GasGenerator or GridRules.ContainerReactor or GridRules.BigReactor
        or GridRules.GarageModule or GridRules.HangarModule or GridRules.SpacecraftModule or GridRules.SpaceDockModule;

    /// <summary>Whether every cloning machine, storage manager, research module, module of a garage, hangar, spaceport or space dock, O2/H2 generator and reactor is joined to a container and a connector for solids, or for liquids, by openings of that kind all the way.</summary>
    private static bool Leads(IReadOnlyList<string> names, List<(int A, int B, bool Liquid)> met, bool liquid)
    {
        var starts = Enumerable.Range(0, names.Count).Where(i => HasSides(names[i])).ToList();
        if (starts.Count == 0)
            return true;
        var next = Enumerable.Range(0, names.Count).Select(_ => new List<int>()).ToArray();
        foreach (var (one, other, _) in met.Where(m => m.Liquid == liquid))
        {
            next[one].Add(other);
            next[other].Add(one);
        }
        return starts.All(start =>
        {
            var seen = new HashSet<int> { start };
            var todo = new Queue<int>(seen);
            while (todo.TryDequeue(out int at))
                foreach (int other in next[at])
                    if (seen.Add(other))
                        todo.Enqueue(other);
            return seen.Any(b => names[b] == (liquid ? GridRules.LiquidContainer : GridRules.ContainerBlock)) && seen.Any(b => names[b] == (liquid ? GridRules.LiquidConnector : GridRules.ConnectorBlock));
        });
    }

    /// <summary>For the log: what every drill, pump, boiler, cloning machine and whatever else works with goods is joined to, and how close the nearest opening comes to each of its own.</summary>
    public static IEnumerable<string> Explain(IReadOnlyList<string> names, IReadOnlyList<Opening> openings)
    {
        var group = new int[names.Count];
        for (int i = 0; i < group.Length; i++)
            group[i] = i;
        int Root(int i)
        {
            while (group[i] != i)
                i = group[i] = group[group[i]];
            return i;
        }
        for (int i = 0; i < openings.Count; i++)
            for (int j = i + 1; j < openings.Count; j++)
                if (openings[i].Block != openings[j].Block && Meet(openings[i], openings[j]))
                    group[Root(openings[i].Block)] = Root(openings[j].Block);
        for (int b = 0; b < names.Count; b++)
        {
            if (names[b] is not (GridRules.DrillBlock or GridRules.Pump or GridRules.Boiler or GridRules.AssemblerBlock or GridRules.WelderBlock or GridRules.OxygenTank or GridRules.HydrogenTank) && !HasSides(names[b]) && GridRules.Fed.All(f => f.Key != names[b]))
                continue;
            int root = Root(b);
            var with = Enumerable.Range(0, names.Count).Where(j => j != b && Root(j) == root).Select(j => names[j]).GroupBy(n => n).Select(g => $"{g.Count()} {g.Key}");
            var own = openings.Where(o => o.Block == b).Select(o =>
            {
                var near = openings.Where(x => x.Block != b).OrderBy(x => (x.At - o.At).LengthSquared()).FirstOrDefault();
                return near.Width == 0 ? $"w{o.Width:0.###}: nothing" : FormattableString.Invariant($"w{o.Width:0.###}: nearest {names[near.Block]} w{near.Width:0.###} {(near.At - o.At).Length():0.##} m away, facing {Vector3D.Dot(o.Out, near.Out):0.##}{(Meet(o, near) ? ", joined" : "")}");
            });
            yield return $"{names[b]} with {string.Join(", ", with.DefaultIfEmpty("nothing"))}; openings: {string.Join(" | ", own)}";
        }
    }

    /// <summary>The openings for liquids that nothing is joined to yet, also not by an opening for solids in the same place. Those where two blocks meet need no frame.</summary>
    /// <param name="all">The openings of every block, each numbered by its block.</param>
    public static Opening[] FreeLiquid(IReadOnlyList<Opening> all)
    {
        var near = all.ToLookup(o => CellOf(o.At));
        IEnumerable<Opening> Around(Vector3D at)
        {
            var cell = CellOf(at);
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        foreach (var o in near[cell + new Vector3I(x, y, z)])
                            yield return o;
        }
        return all.Where(o => Liquid(o.Width) && !Around(o.At).Any(other => other.Block != o.Block
            && Around(o.At).Any(mine => mine.Block == o.Block && (mine.At - o.At).LengthSquared() < 1e-6 && Meet(mine, other)))).ToArray();
    }

    private static bool Meet(Opening a, Opening b)
    {
        var apart = b.At - a.At;
        double along = Vector3D.Dot(apart, a.Out);
        // A small opening also joins a large one of the same kind, as a drill's does a container's.
        return Vector3D.Dot(a.Out, b.Out) < -0.99 && (Math.Abs(a.Width - b.Width) < SameWidth || Liquid(a.Width) == Liquid(b.Width)) && Math.Abs(along) < Along
            && (apart - a.Out * along).Length() < Math.Max(Beside, Math.Abs(a.Width - b.Width) / 2 + 0.01);
    }

    /// <summary>Liquid openings are a little wider than the game's own, which are whole half metres.</summary>
    public static bool Liquid(double width)
    {
        // Whole half metres widened by LiquidPort; the game has a few odd widths of its own, like the docking face of a connector.
        double game = width * 2, ours = width / BlockCopies.LiquidPort * 2;
        return Math.Abs(game - Math.Round(game)) > SameWidth && Math.Abs(ours - Math.Round(ours)) < SameWidth;
    }

    private static Vector3I CellOf(Vector3D at) => new((int)Math.Floor(at.X / Cell), (int)Math.Floor(at.Y / Cell), (int)Math.Floor(at.Z / Cell));
}
