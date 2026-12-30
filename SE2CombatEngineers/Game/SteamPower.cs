using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Runs boilers, steam generators, reactors, high furnaces, O2/H2 generators and liquid containers. The engine itself burns steam with the game's own
/// machinery, like a reactor does uranium; everything else about steam and water happens here, once a second
/// on the server side. The goods move along the game's conveyors, also through docked connectors.
/// </summary>
internal static class SteamPower
{
    private const int TicksBetween = 60;
    private const double Seconds = 1;
    private const int Batches = 10; // a boiler keeps material for this many
    private const int SteelBatches = 60; // and a furnace, which makes five in a second and begins fifty at a time

    private sealed class Machine(InventoryComponent inventory, BlockRole role)
    {
        public readonly InventoryComponent Inventory = inventory;
        public readonly BlockRole Role = role;
        public double Steam = -1; // in store after the last step, -1 before the first
    }

    private static readonly object Gate = new();
    private static readonly List<Machine> Born = new(); // under Gate
    private static readonly List<Machine> Machines = new(); // server scene only
    private static Scene? _scene;
    private static int _ticks;
    private static bool _told;

    /// <summary>Any thread, for every inventory the game makes.</summary>
    public static void OnInventory(InventoryComponent inventory)
    {
        if (inventory.Definition is { } definition && BlockCopies.Inventories.TryGetValue(definition.Guid, out var role))
            lock (Gate)
                Born.Add(new Machine(inventory, role));
    }

    /// <summary>In a creative world the game lets such blocks run on nothing. Ours always need what they burn.</summary>
    public static void OnFuelRule(ItemToResourceConverterComponent converter, ref bool isCreative, ref bool isNPC)
    {
        if (converter.Definition is { } made && BlockCopies.Burners.Contains(made.Guid))
            isCreative = isNPC = false;
    }

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            Machines.Clear();
        }
        if (++_ticks % TicksBetween != 0)
            return;
        lock (Gate)
        {
            // The player's side of the game has copies of these blocks, and so do holograms: those stay out.
            Machines.AddRange(Born.Where(m => ReferenceEquals(m.Inventory.Entity?.Scene, scene)));
            Born.RemoveAll(m => m.Inventory.Entity is not { Scene: { } of } || ReferenceEquals(of, scene) || !ReferenceEquals(of, Sessions.Client?.Scene));
        }
        Machines.RemoveAll(m => !GridScanner.Alive(m.Inventory.Entity) || !ReferenceEquals(m.Inventory.Entity.Scene, scene));
        if (Machines.Count == 0 || Item(BlockCopies.Steam) is not { } steam || Item(BlockCopies.Water) is not { } water || Item(BlockCopies.Coal) is not { } coal || Item(BlockCopies.Oil) is not { } oil)
            return;
        if (!_told)
        {
            _told = true;
            Log.Write($"Steam: {string.Join(", ", Machines.GroupBy(m => m.Role).Select(g => $"{g.Count()} x {g.Key}"))}.");
        }
        foreach (var machine in Machines)
            if (machine.Inventory.ConveyorSystem != null)
                Step(machine, coal, water, steam, oil);
    }

    /// <summary>
    /// Brings ore and coal and keeps a furnace busy: it only makes what is ordered with Production, and gets nothing until then. The batches themselves run on the game's own machinery,
    /// like those of a refinery, which also uses the electricity and stops without it.
    /// </summary>
    private static void Melt(InventoryComponent inventory, ItemDefinition coal)
    {
        if (Item(BlockCopies.IronOre) is not { } iron || !Ordered(inventory, BlockCopies.SteelRecipe, BlockCopies.TubeRecipe))
            return;
        Fetch(inventory, iron, BlockCopies.SteelIron * SteelBatches, r => r == null);
        Fetch(inventory, coal, BlockCopies.SteelCoal * SteelBatches, r => r == null);
    }

    /// <summary>One of these recipes is ordered in the building the machine stands in.</summary>
    private static bool Ordered(InventoryComponent inventory, params Guid[] recipes) =>
        inventory.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity is { } building && WorldState.WorksAt(building.Data.GetWorldTransform().Position).Any(o => recipes.Contains(o.Recipe));

    /// <summary>
    /// Brings coal and water through the conveyors. What it boils is ordered with Production like any machine's work
    /// (see Production); here it only says how it goes.
    /// </summary>
    private static void Boil(InventoryComponent inventory, ItemDefinition coal, ItemDefinition water)
    {
        if (inventory.Entity.TryGet<ItemConverterComponent>() is not { } boiler)
            return;
        Fetch(inventory, coal, BlockCopies.SteamCoal * Batches, r => r is null or BlockRole.Container);
        Fetch(inventory, water, BlockCopies.SteamWater * Batches, r => r is null or BlockRole.Container or BlockRole.Engine);
        var data = inventory.Entity.Data;
        bool busy = data.Has<ItemConverterComponent.ConversionQueueItem>() || data.TryGet<ItemConverterComponent.ConversionQueueData>(out var queue) && queue.ConversionQueue.Count > 0;
        double hasCoal = Amount(inventory, coal), hasWater = Amount(inventory, water);
        bool ordered = Ordered(inventory, BlockCopies.SteamRecipe);
        Report(inventory, busy ? FormattableString.Invariant($"Boiler: {(double)BlockCopies.SteamWater / BlockCopies.SteamSeconds:0.#} steam per second from as much water and {(double)BlockCopies.SteamCoal / BlockCopies.SteamSeconds:0.##} coal")
            : !ordered ? "Boiler makes no steam: press Production and order some"
            : hasCoal < BlockCopies.SteamCoal ? "Boiler stands still: no coal. " + Source(inventory, coal, "a coal mine or a storage")
            : hasWater < BlockCopies.SteamWater ? $"Boiler stands still: too little water ({hasWater:0} of {BlockCopies.SteamWater}). " + Source(inventory, water, "a mining station for water")
            : "Boiler stands still: it does not start. Is it switched on and finished?", !busy);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PowerableBlockComponent, object> Dried = new(); // reactors switched off here

    /// <summary>
    /// Brings uranium and water to a reactor. The game burns the uranium; the water goes up as vapour, the more the
    /// more electricity it makes, and without any it is switched off. One that somebody switched off by hand stays off.
    /// </summary>
    private static void Cool(InventoryComponent inventory, ItemDefinition water)
    {
        if (inventory.Entity.TryGet<ItemToResourceConverterComponent>() is not { } reactor || inventory.Entity.TryGet<PowerableBlockComponent>() is not { } block)
            return;
        bool big = (string)block.Definition.UIData.Name == GridRules.BigReactor;
        var fuel = reactor.Definition.ItemConsumed;
        double most = big ? SteamRules.BigReactorPower : SteamRules.ReactorPower;
        double made = Economy.Flows(inventory.Entity).Where(f => !f.Consumer).Sum(f => f.Current), uses = SteamRules.CoolingWater(made);
        if (Math.Min(uses * Seconds, Amount(inventory, water)) is > 0 and var gone)
            inventory.RemoveItemByDef(water, (FixedPoint)gone);
        // Off and dry is taken for our doing, also after loading a world.
        if (!block.Enabled && Amount(inventory, water) <= 0.01)
            Dried.TryAdd(block, block);
        double store = SteamRules.CoolingWater(most) * SteamRules.ReactorSeconds;
        Fetch(inventory, water, store, r => r is BlockRole.Container);
        Fetch(inventory, fuel, big ? SteamRules.EnrichedStore : SteamRules.UraniumStore, r => r == null);
        double hasWater = Amount(inventory, water);
        bool cooled = hasWater > (block.Enabled ? 0.01 : store / 100); // not on and off with every drop
        if (block.Enabled && !cooled)
        {
            Dried.TryAdd(block, block);
            block.Enabled = false;
        }
        else if (!block.Enabled && cooled && Dried.Remove(block))
            block.Enabled = true;
        string burns = BlockCatalog.Text(fuel.DisplayName).ToLowerInvariant();
        Report(inventory, !cooled ? "Reactor stands still: no water. It comes through liquid conveyors from a liquid container"
            : !block.Enabled ? "Reactor is switched off"
            : Amount(inventory, fuel) <= 0 && made <= 0 ? $"Reactor stands still: no {burns}. It comes through solid conveyors from a cargo container"
            : made <= 0 ? "Reactor is ready, but nothing asks for its electricity"
            : FormattableString.Invariant($"Reactor: {PopulationRules.Power(made)}, uses {uses:0.##} water per second"));
    }

    private static void Step(Machine machine, ItemDefinition coal, ItemDefinition water, ItemDefinition steam, ItemDefinition oil)
    {
        var inventory = machine.Inventory;
        switch (machine.Role)
        {
            case BlockRole.Engine:
                double now = Amount(inventory, steam), back = machine.Steam < 0 ? 0 : SteamRules.Returned(machine.Steam, now);
                if (back > 0)
                    inventory.AddItemByDef(water, null, (FixedPoint)back);
                Give(inventory, water, r => r is BlockRole.Container or BlockRole.Boiler);
                Fetch(inventory, steam, SteamRules.SteamStore, r => r != null);
                machine.Steam = Amount(inventory, steam);
                double makes = Economy.Flows(inventory.Entity).Where(f => !f.Consumer).Sum(f => f.Current);
                if (machine.Steam > 0.01 || makes > 0)
                    Report(inventory, makes > 0 ? FormattableString.Invariant($"Steam engine: uses {makes / BlockCopies.EnergyOfSteam:0.##} steam per second") : "Steam engine is ready, but nothing asks for its electricity");
                else
                    Report(inventory, "Steam engine stands still: no steam. " + Source(inventory, steam, "a boiler"), true);
                break;
            case BlockRole.Reactor:
                Cool(inventory, water);
                break;
            case BlockRole.Boiler:
                Boil(inventory, coal, water);
                break;
            case BlockRole.BoilerOutput:
                Give(inventory, steam, r => r is BlockRole.Container or BlockRole.Engine);
                break;
            case BlockRole.Furnace:
                Melt(inventory, coal);
                break;
            case BlockRole.FurnaceOutput:
                // Into containers only: what an assembler or a gearforge keeps can't be used to build with.
                if (Item(BlockCopies.PlateItem) is { } plates)
                    Give(inventory, plates, r => r == null, containers: true);
                if (Item(BlockCopies.TubeItem) is { } tubes)
                    Give(inventory, tubes, r => r == null, containers: true);
                break;
            case BlockRole.Gas:
                // It runs on ice, which the game brings. Water does as well: it becomes ice in there.
                Fetch(inventory, water, BlockCopies.WaterPerSecond * Batches, r => r is BlockRole.Container);
                if (Item(OreDefinitions.IceItem) is { } ice && Amount(inventory, water) is > 0 and var wet && Amount(inventory, ice) < BlockCopies.WaterPerSecond * Batches)
                {
                    inventory.RemoveItemByDef(water, (FixedPoint)wet);
                    inventory.AddItemByDef(ice, null, (FixedPoint)wet);
                }
                break;
            case BlockRole.Container:
                // What a drill brought up and left in a container for solid things.
                Fetch(inventory, water, double.MaxValue, r => r == null);
                Fetch(inventory, oil, double.MaxValue, r => r == null);
                break;
        }
    }

    /// <summary>Why something doesn't come: whether conveyors lead to another building at all.</summary>
    private static string Source(InventoryComponent to, ItemDefinition item, string where)
    {
        string kind = BlockCopies.Liquids.Contains(item.Guid) ? "liquid" : "cargo";
        return Reachable(to, item, back: true, empty: true).Any(i => !ReferenceEquals(i.ConveyorSystem, to.ConveyorSystem))
            ? $"What its {kind} conveyors lead to has none" : $"Its {kind} connector leads to no other building: join it to {where}";
    }

    private static readonly Dictionary<(Vector3D At, BlockRole Role), (string Text, bool Stuck)> Said = new(); // server thread
    private static volatile (Vector3D At, string Text, bool Stuck)[] _said = Array.Empty<(Vector3D, string, bool)>();

    /// <summary>Any thread. What keeps the boilers and steam engines of a building from working.</summary>
    public static IEnumerable<string> TroubleAt(Vector3D at) => _said.Where(s => s.Stuck && Cable.Near(s.At, at)).Select(s => s.Text).Distinct();

    /// <summary>Any thread. What the boilers of a building do.</summary>
    public static IEnumerable<string> LinesOf(ScannedGrid grid)
    {
        Vector3D at = grid.Entity.Data.GetWorldTransform().Position;
        return _said.Where(s => Cable.Near(s.At, at)).Select(s => s.Text).Distinct();
    }

    private static void Report(InventoryComponent inventory, string text, bool stuck = false)
    {
        if (inventory.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity is not { } grid)
            return;
        if (Said.Count > 200)
            Said.Clear();
        Said[(grid.Data.GetWorldTransform().Position, RoleOf(inventory) ?? BlockRole.Container)] = (text, stuck);
        _said = Said.Select(s => (s.Key.At, s.Value.Text, s.Value.Stuck)).ToArray();
    }


    /// <summary>Gets an item from whatever is connected until there is enough of it here.</summary>
    /// <param name="from">What it may be taken from: the kind of our own machines, null for any other block.</param>
    private static void Fetch(InventoryComponent to, ItemDefinition item, double enough, Func<BlockRole?, bool> from)
    {
        var mine = RoleOf(to);
        var sources = Reachable(to, item, back: true);
        var found = new List<InventoryComponent>();
        foreach (var source in sources)
            if (RoleOf(source) is var role && (role == null || role != mine) && from(role))
                found.Add(source);
        foreach (var source in found)
        {
            double missing = enough - Amount(to, item), there = Amount(source, item);
            if (missing <= 0.01)
                return;
            source.TransferByDef(to, item, null, (FixedPoint)Math.Min(missing, there), allowPartial: true);
        }
    }

    /// <summary>The inventories that conveyors lead to, or with <paramref name="back"/> those with the item that lead here, with <paramref name="empty"/> also those without it. None while the block was only just built or shot off and the conveyors don't know it.</summary>
    /// <remarks>Containers join their openings for solids and for liquids, so the game would also take steam over a docked cargo connector. Here each connector only passes on its own kind.</remarks>
    public static List<InventoryComponent> Reachable(InventoryComponent from, ItemDefinition item, bool back = false, bool empty = false)
    {
        var found = new List<InventoryComponent>();
        if (from.ConveyorSystem is not { } own)
            return found;
        try
        {
            foreach (var other in ConveyorSystemComponent.IterateReachableInventories(from, item, followEdgeDirection: !back, mustContainTheItem: back && !empty))
                found.Add(other);
        }
        catch (KeyNotFoundException) { }
        return Led(own, item, found);
    }

    /// <summary>Of these inventories, those in this grid or in one that connectors of the right kind lead to: liquid ones for liquids, cargo ones for the rest.</summary>
    public static List<InventoryComponent> Led(ConveyorSystemComponent own, ItemDefinition item, List<InventoryComponent> found)
    {
        if (found.All(i => ReferenceEquals(i.ConveyorSystem, own)))
            return found;
        bool liquid = BlockCopies.Liquids.Contains(item.Guid);
        var led = new HashSet<ConveyorSystemComponent> { own };
        var open = new Queue<ConveyorSystemComponent>(led);
        while (open.TryDequeue(out var system))
            foreach (var (local, _, foreign) in system.ConveyorGraph.Links)
                if (!led.Contains(foreign) && CableGrid.ConnectorAt(system, local) is var name && (name == null || name == GridRules.LiquidConnector == liquid))
                {
                    led.Add(foreign);
                    open.Enqueue(foreign);
                }
        found.RemoveAll(i => i.ConveyorSystem is not { } its || !led.Contains(its));
        return found;
    }

    /// <summary>Hands on all there is of an item to whatever is connected and takes it.</summary>
    private static void Give(InventoryComponent from, ItemDefinition item, Func<BlockRole?, bool> into, bool containers = false)
    {
        if (Amount(from, item) <= 0)
            return;
        var takers = Reachable(from, item);
        var found = new List<InventoryComponent>();
        foreach (var taker in takers)
            if (into(RoleOf(taker)) && (!containers || taker.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsContainer((string)block.Definition.UIData.Name ?? "")))
                found.Add(taker);
        foreach (var taker in found)
        {
            if (Amount(from, item) is not (> 0 and var left))
                return;
            from.TransferByDef(taker, item, null, (FixedPoint)left, allowPartial: true);
        }
    }

    private static BlockRole? RoleOf(InventoryComponent inventory) => BlockCopies.Inventories.TryGetValue(inventory.Definition.Guid, out var role) ? role : null;

    private static double Amount(InventoryComponent inventory, ItemDefinition item) => (double)inventory.CountItem(item);

    private static ItemDefinition? Item(Guid id) => Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(id, out var found) ? found : null;
}
