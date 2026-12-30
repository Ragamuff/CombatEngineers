using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using Bill = System.Collections.Generic.IReadOnlyDictionary<System.Guid, int>;
using Crumbs = System.Collections.Generic.IReadOnlyDictionary<System.Guid, double>;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Pays for buildings with the parts the game itself wants for their blocks. Each side has a stock: what it was given
/// at the start and what came back from sites that were given up. What the stock lacks comes out of the
/// containers of the side's buildings, and oxygen and hydrogen for units out of their tanks. A click only writes the price down, so the stock can be below 0 for a moment;
/// the server then fetches as much from the containers.
/// </summary>
internal static class Treasury
{
    private static readonly object Gate = new();
    private static readonly Crumbs NoCrumbs = new Dictionary<Guid, double>();
    private static readonly Dictionary<Guid, int>[] Stored = { new(), new(), new() }; // under Gate, in containers, of every side
    private static readonly bool[] Counted = new bool[Team.Count];                      // under Gate
    private static readonly Crumbs[] Owed = { NoCrumbs, NoCrumbs, NoCrumbs };             // under Gate, less than a piece of each, from repairs

    /// <summary>Building costs something here.</summary>
    public static bool On => Hooks.Costs.On && FactoryWorld.LoadingOurs && !DebugMenu.Free;

    /// <summary>The parts of all these blocks.</summary>
    public static Bill Of(IEnumerable<CubeBlockDefinition> cubes)
    {
        var parts = new Dictionary<Guid, double>();
        foreach (var cube in cubes)
            if (!cube.Items.IsDefaultOrEmpty)
                foreach (var some in cube.Items)
                    if (some.Item is { } item)
                        parts[item.Guid] = parts.GetValueOrDefault(item.Guid) + (double)some.Amount;
        return parts.ToDictionary(p => p.Key, p => (int)Math.Ceiling(p.Value - 1e-6));
    }

    private static Bill Price(Design design) =>
        design.AsBuilding || design.Gas.Count == 0 ? Costs.Times(design.Cost, RtsView.Rules.BuildingCostShare) : Costs.Sum(new[] { Costs.Times(design.Cost, RtsView.Rules.BuildingCostShare), design.Gas });

    /// <summary>What a side has to pay for a building or a unit now. Of the tools only conveyors have a price, when it is known how long they are.</summary>
    public static Bill PriceOf(Design design, Team hostile) =>
        !On || design.IsTool && design.Line == null || First(design, hostile) ? Costs.Nothing : Price(design);

    /// <summary>Who has no outpost gets one for nothing, or there would be no beginning.</summary>
    private static bool First(Design design, Team hostile) => !hostile && design.Group == DesignGroups.Population && CentreLife.Stages().Count == 0;

    /// <summary>Everything a side can build with, or null while that is not known yet.</summary>
    public static Bill? Have(Team hostile)
    {
        lock (Gate)
            return Counted[hostile.Index] && WorldState.StockOf(hostile) is { } stock ? Costs.Sum(new[] { stock, Stored[hostile.Index] }) : null;
    }

    /// <summary>What a side lacks for a building, or null while that is not known yet.</summary>
    public static Bill? MissingFor(Design design, Team hostile) =>
        PriceOf(design, hostile) is { Count: > 0 } price ? Have(hostile) is { } have ? Costs.Missing(price, have) : null : Costs.Nothing;

    public static double KilosOf(Design design) => Costs.Kilos(design.Cost, KilosOf);

    private static readonly Dictionary<string, (string? Why, double Until)> Locks = new(); // under its own lock

    /// <summary>Why the player can't pay for this now, or null. Asked for every tile in every frame, so the answer is kept for a moment.</summary>
    public static string? Lock(Design design)
    {
        lock (Locks)
            if (Locks.TryGetValue(design.Key, out var known) && RtsView.Now < known.Until)
                return known.Why;
        string? why = LockNow(design);
        lock (Locks)
            Locks[design.Key] = (why, RtsView.Now + 0.4);
        return why;
    }

    private static string? LockNow(Design design)
    {
        // What is placed for the renegades from the debug menu costs nothing.
        if (DebugMenu.Renegades || PriceOf(design, false) is not { Count: > 0 } price)
            return null;
        if (Have(false) is not { } have)
            return "The building materials are still being counted.";
        return Costs.Missing(price, have) is { Count: > 0 } missing ? string.Join("\n", Costs.Lines("Too little material, still missing: ", Costs.Parts(missing, NameOf))) : null;
    }

    /// <summary>What it costs, for the window and above its tile. Nothing where it is free.</summary>
    public static IReadOnlyList<string> Lines(Design design)
    {
        if (!On || DebugMenu.Renegades || design.IsTool || design.Cost.Count == 0)
            return Array.Empty<string>();
        var price = PriceOf(design, false);
        return price.Count == 0 ? new[] { "Costs nothing, as your first one" }
            : Costs.Lines($"Costs {Costs.Weight(Costs.Kilos(price, KilosOf))}: ", Costs.Parts(price, NameOf)).ToArray();
    }

    /// <summary>Takes the price, or nothing and gives null when there is not enough.</summary>
    /// <returns>What was paid.</returns>
    public static Bill? Pay(Design design, Team hostile) => Pay(PriceOf(design, hostile), hostile);

    public static Bill? Pay(Bill price, Team hostile)
    {
        lock (Gate)
        {
            if (price.Count == 0)
                return price;
            if (Have(hostile) is not { } have || Costs.Missing(price, have).Count > 0)
                return null;
            WorldState.ChangeStock(hostile, stock => Costs.Less(stock, price));
        }
        Census.Soon();
        return price;
    }

    /// <summary>Takes the parts a repair needs, or nothing when there is not enough.</summary>
    /// <returns>Null when they are paid, else why not.</returns>
    public static string? PayRepair(IEnumerable<(Guid Id, double Amount)> parts, Team hostile)
    {
        if (!On)
            return null;
        lock (Gate)
        {
            int side = hostile.Index;
            var (due, rest) = Costs.Due(Owed[side], parts, RtsView.Rules.BuildingCostShare);
            if (due.Count > 0)
            {
                if (Have(hostile) is not { } have)
                    return "the building materials are still being counted";
                if (Costs.Missing(due, have) is { Count: > 0 } missing)
                    return $"too little material: {string.Join(", ", missing.Keys.Take(3).Select(NameOf))}";
                WorldState.ChangeStock(hostile, stock => Costs.Less(stock, due));
            }
            Owed[side] = rest;
            return null;
        }
    }

    /// <summary>Server, any thread. Takes parts for a block the commander builds by hand from the player's stock and containers.</summary>
    /// <returns>How many there were.</returns>
    public static int Take(Guid part, int amount)
    {
        if (amount <= 0 || !FactoryWorld.LoadingOurs || !Hooks.Costs.On)
            return 0;
        if (DebugMenu.Free)
            return amount;
        lock (Gate)
        {
            amount = Math.Min(amount, InStock(part));
            if (amount > 0)
                WorldState.ChangeStock(false, stock => Costs.Less(stock, new Dictionary<Guid, int> { [part] = amount }));
            return Math.Max(amount, 0);
        }
    }

    /// <summary>How many of a part the player can build with.</summary>
    public static int InStock(Guid part)
    {
        lock (Gate)
            return Counted[0] && WorldState.StockOf(false) is { } stock ? stock.GetValueOrDefault(part) + Stored[0].GetValueOrDefault(part) : 0;
    }

    /// <summary>A site was given up.</summary>
    public static void GiveBack(Bill paid, Team hostile)
    {
        if (paid.Count > 0)
            lock (Gate)
                WorldState.ChangeStock(hostile, stock => Costs.Sum(new[] { stock, paid }));
    }

    public static void Forget()
    {
        lock (Gate)
        {
            for (int side = 0; side < Team.Count; side++)
                (Stored[side], Counted[side]) = (new(), false);
            Array.Fill(Owed, NoCrumbs);
        }
    }

    /// <summary>Server thread, every two seconds: gives out what everybody starts with, fetches what is owed and counts the rest.</summary>
    public static void Update()
    {
        if (!FactoryWorld.LoadingOurs)
            return;
        foreach (var hostile in Team.All)
        {
            if (WorldState.StockOf(hostile) == null && !Start(hostile))
                continue;
            var containers = Fleet.Storages(hostile);
            if (hostile)
                Smelt(containers, hostile);
            // What still lies in a furnace or an assembler, because the containers are full or no conveyor leads there, counts as well.
            containers = containers.Union(Fleet.Products(hostile)).ToList();
            var stored = new Dictionary<Guid, int>();
            foreach (var container in containers)
                foreach (var stack in container.Items.ToArray())
                    if (stack.Definition is { } item && !BlockCopies.Liquids.Contains(item.Guid) && (item.Type & (ItemTypes.Component | ItemTypes.Material)) != 0)
                        stored[item.Guid] = stored.GetValueOrDefault(item.Guid) + (int)Math.Floor((double)stack.Amount);
            var tanks = Fleet.Tanks(hostile);
            foreach (var kind in tanks.GroupBy(t => t.ResourceType.Guid))
                stored[kind.Key] = (int)Math.Min(int.MaxValue, Math.Floor(kind.Sum(t => (double)t.CurrentChargeValue)));
            lock (Gate)
            {
                foreach (var (id, amount) in WorldState.StockOf(hostile)!.Where(s => s.Value < 0).ToList())
                    if (stored.GetValueOrDefault(id) > 0 && (Costs.IsGas(id) ? Drain(tanks, id, -amount) : Item(id) is { } item ? Fetch(containers, item, -amount) : 0) is > 0 and var fetched)
                    {
                        WorldState.ChangeStock(hostile, stock => Costs.Sum(new[] { stock, new Dictionary<Guid, int> { [id] = fetched } }));
                        stored[id] -= fetched;
                    }
                Stored[hostile.Index] = stored;
                Counted[hostile.Index] = true;
            }
        }
    }

    /// <summary>The opponent's smelter: makes what it lacks out of the ore in its containers, a kilo out of a kilo as in the game. Water, coal and oil are no use.</summary>
    private static void Smelt(List<InventoryComponent> containers, Team team)
    {
        if (Opponent.SavesFor(team) is not { Count: > 0 } wanted || Have(team) is not { } have)
            return;
        var ores = containers.SelectMany(c => c.Items.ToArray().Select(s => s.Definition)).OfType<ItemDefinition>().Distinct()
            .Where(i => (i.Type & ItemTypes.Ore) != 0 && (double)i.MassPerUnit > 0 && i.Guid != BlockCopies.Water && i.Guid != BlockCopies.Coal && i.Guid != BlockCopies.Oil).ToList();
        double left = containers.Sum(c => ores.Sum(o => Math.Floor((double)c.CountItem(o)) * (double)o.MassPerUnit)), used = 0;
        var made = new Dictionary<Guid, int>();
        foreach (var (id, amount) in Costs.Missing(wanted, have))
            if (KilosOf(id) is > 0 and var each && (int)Math.Min(amount, (left - used) / each) is > 0 and var pieces)
            {
                made[id] = pieces;
                used += pieces * each;
            }
        if (made.Count == 0)
            return;
        double owed = used;
        foreach (var ore in ores)
            if (owed > 1e-6)
                owed -= Fetch(containers, ore, (int)Math.Ceiling(owed / (double)ore.MassPerUnit)) * (double)ore.MassPerUnit;
        lock (Gate)
            WorldState.ChangeStock(team, stock => Costs.Sum(new[] { stock, made }));
    }

    private static int Fetch(List<InventoryComponent> containers, ItemDefinition item, int amount)
    {
        double got = 0;
        foreach (var container in containers)
        {
            double take = Math.Min(amount - got, Math.Floor((double)container.CountItem(item)));
            if (take >= 1)
                got += (double)container.RemoveItemByDef(item, (FixedPoint)take).Amount;
        }
        return (int)Math.Round(got);
    }

    /// <summary>Lets gas out of the tanks. Server thread, like the game's own work on them.</summary>
    private static int Drain(List<ResourceContainerComponent> tanks, Guid gas, int litres)
    {
        double got = 0;
        foreach (var tank in tanks.Where(t => t.ResourceType.Guid == gas))
        {
            double take = Math.Min(litres - got, Math.Floor((double)tank.CurrentChargeValue));
            if (take < 1)
                continue;
            tank.ResourceEntity.GetWritePtr<ResourceContainerComponent.ResourceContainerData>().CurrentChargeValue -= (FixedPoint)take;
            got += take;
        }
        return (int)Math.Round(got);
    }

    /// <summary>False while the designs are not all read yet.</summary>
    private static bool Start(Team hostile)
    {
        if (!Designs.Complete || !hostile && BlueShip.Awaited)
            return false;
        var designs = Designs.All.Where(d => !d.Renegade && d.AsBuilding && !d.IsTool && d.Category.Complete).Select(d => (d.Category.Title, Price(d))).ToList();
        var stock = Costs.Times(Costs.Sum(new[] { Costs.Start(designs, KilosOf), new Dictionary<Guid, int> { [Costs.Wire] = Costs.StartWire } }), RtsView.Rules.StartingMaterials);
        var inStock = hostile ? stock : BlueShip.Fill(stock);
        WorldState.ChangeStock(hostile, _ => inStock);
        if (!hostile)
        {
            Log.Write($"Starting materials, {Costs.Weight(Costs.Kilos(stock, KilosOf))}: {string.Join(", ", Costs.Parts(stock, NameOf))}.");
            foreach (var design in Designs.All.Where(d => d.AsBuilding && !d.Renegade && d.Category.Complete))
                Log.Write($"\"{design.Name}\" ({design.Category.Title}) costs {Costs.Weight(Costs.Kilos(design.Cost, KilosOf))}: {string.Join(", ", Costs.Parts(design.Cost, NameOf))}.");
        }
        return true;
    }

    private sealed record Listed(IReadOnlyList<Store> Stored, Bill Start, InfoTable Table, IReadOnlyList<string> Places);
    private static volatile Listed? _listed;

    /// <summary>For the line at the top of the command view, or null where nothing costs anything.</summary>
    public static TotalTile? Tile()
    {
        if (!Hooks.Costs.On || !FactoryWorld.LoadingOurs)
            return null;
        bool free = DebugMenu.Free;
        if (Have(false) is not { } have)
            return new TotalTile("Building materials", "...", null, true, new[] { "Being counted" });
        double all = Costs.Kilos(have, KilosOf);
        // Asked for in every frame, but it only changes now and then.
        var (stored, start) = (StoreRoom.All, WorldState.StockOf(false) ?? Costs.Nothing);
        if (_listed is not { } listed || !ReferenceEquals(listed.Stored, stored) || !ReferenceEquals(listed.Start, start))
        {
            var stock = new Store("Stock", StoreKind.Stock, start.Where(s => s.Value > 0).Select(s => (NameOf(s.Key), GoodSort.Material, (double)s.Value)).ToArray());
            var stores = stored.Prepend(stock).ToArray();
            var places = Stores.Places(stores);
            // As much as fits on the screen, with room for three headings and the edges.
            int most = Math.Clamp((int)((Overlay.Size.Height - TotalsLayout.Top - TotalsLayout.High - 40) / 20) - places.Count - 6, 8, 40);
            _listed = listed = new Listed(stored, start, Stores.Table(stores, most), places.Append("You pay from the stock and the containers of all your buildings, also of those that are not connected").ToArray());
        }
        IReadOnlyList<string> lines = listed.Places;
        // It stays, or it looks as if they were gone.
        if (free)
            lines = lines.Prepend("Not used: \"Buildings cost nothing\" is on in the debug menu").ToArray();
        return new TotalTile("Building materials (ores)", Costs.Weight(Math.Max(0, all)), free ? "not used" : Costs.Weight(StoreRoom.OreKilos), !free, lines) { Table = listed.Table };
    }

    /// <summary>Null for gases too: the game throws when it is asked for one of those as an item.</summary>
    private static ItemDefinition? Item(Guid id) => !Costs.IsGas(id) && Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;

    public static string NameOf(Guid id) => id == Costs.Oxygen ? "l of oxygen" : id == Costs.Hydrogen ? "l of hydrogen" : Item(id) is { } item ? BlockCatalog.Text(item.DisplayName) : "unknown parts";

    private static double KilosOf(Guid id) => Item(id) is { } item ? (double)item.MassPerUnit : 0;
}
