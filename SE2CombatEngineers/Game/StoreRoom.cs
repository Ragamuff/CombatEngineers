using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Goes through everything the player's buildings and crafts hold, for the window below the top line.</summary>
internal static class StoreRoom
{
    private static volatile Store[] _all = Array.Empty<Store>();
    private static bool _skip, _failed; // server thread
    private static double _ore, _weighed;

    /// <summary>Any thread. Kilos of ore and liquids in all of it.</summary>
    public static double OreKilos => Volatile.Read(ref _ore);

    /// <summary>Any thread. Without the stock, that is only written down.</summary>
    public static IReadOnlyList<Store> All => _all;

    public static void Forget() => _all = Array.Empty<Store>();

    /// <summary>Server thread, with every second census while the command view is open.</summary>
    public static void Update(Session server, List<Counted> grids)
    {
        if (_failed || (_skip = !_skip))
            return;
        try { Read(server, grids); }
        catch (Exception ex)
        {
            // The rest of the top line goes on without it.
            _failed = true;
            Forget();
            Log.Write($"The list of goods is switched off: {ex}");
        }
    }

    private static void Read(Session server, List<Counted> grids)
    {
        _weighed = 0;
        // One building or craft with everything on its pistons and hinges.
        var left = grids.Where(g => Sides.Of(server, g.Entity) == Side.Yours).ToDictionary(g => (object)g.Entity);
        var bodies = new List<(List<Counted> Parts, Counted Main, bool Moves)>();
        foreach (var grid in left.Values.ToList())
        {
            if (!left.ContainsKey(grid.Entity))
                continue;
            var parts = Economy.Parts(grid.Grid).Select(p => left.GetValueOrDefault(p.Entity)).OfType<Counted>().Append(grid).Distinct().ToList();
            foreach (var part in parts)
                left.Remove(part.Entity);
            bodies.Add((parts, parts.MaxBy(p => p.MassKg)!, parts.Any(p => !p.AsBuilding)));
        }
        // The main base is the heaviest of all buildings that conveyors join.
        var buildings = bodies.Where(b => !b.Moves).ToList();
        var home = new HashSet<object>();
        double heaviest = -1;
        var seen = new HashSet<object>();
        foreach (var body in buildings)
        {
            if (seen.Contains(body.Main.Entity))
                continue;
            var net = body.Parts.SelectMany(p => p.Grid.GetAllGridsInShip().ToArray()).Cast<object>().Concat(body.Parts.Select(p => (object)p.Entity)).ToHashSet();
            seen.UnionWith(net);
            double mass = buildings.Where(b => net.Contains(b.Main.Entity)).Sum(b => b.Parts.Sum(p => (double)p.MassKg));
            if (mass > heaviest)
                (home, heaviest) = (net, mass);
        }
        var all = new List<Store>();
        foreach (var (parts, main, moves) in bodies)
        {
            List<InventoryComponent> of(Func<string, bool> which) => parts.SelectMany(p => Fleet.Inventories(p.Grid, which, own: true)).Distinct().ToList();
            var held = Read(of(moves ? _ => true : GridRules.IsContainer));
            string name = main.Grid.DisplayName.ToString() is { Length: > 0 } named ? named : main.Category.Title;
            var kind = moves ? StoreKind.Units : home.Contains(main.Entity) ? StoreKind.Base : StoreKind.Apart;
            // What can hold nothing and holds nothing is no place for goods.
            if (held.Count > 0 || kind == StoreKind.Apart && main.Blocks.Any(b => GridRules.IsContainer(b.Name)))
                all.Add(new Store(name, kind, held));
            if (!moves && Read(of(n => !GridRules.IsContainer(n))) is { Count: > 0 } worked)
                all.Add(new Store(name, StoreKind.Machines, worked));
        }
        _all = all.ToArray();
        Volatile.Write(ref _ore, _weighed);
    }

    private static List<(string, GoodSort, double)> Read(List<InventoryComponent> inventories)
    {
        var found = new List<(string, GoodSort, double)>();
        foreach (var some in inventories.SelectMany(i => i.Items.ToArray()).Where(s => s.Definition != null).GroupBy(s => s.Definition))
        {
            double amount = some.Sum(s => (double)s.Amount);
            var sort = SortOf(some.Key);
            if (sort == GoodSort.Ore)
                _weighed += amount * (double)some.Key.MassPerUnit;
            found.Add((BlockCatalog.Text(some.Key.DisplayName), sort, amount));
        }
        return found;
    }

    /// <summary>Steam is made after the steel plate, so the game takes it for a material.</summary>
    private static GoodSort SortOf(ItemDefinition item) => BlockCopies.Liquids.Contains(item.Guid) ? GoodSort.Ore : (item.Type & (ItemTypes.Component | ItemTypes.Material)) != 0 ? GoodSort.Material : (item.Type & ItemTypes.Ore) != 0 ? GoodSort.Ore : GoodSort.Other;
}
