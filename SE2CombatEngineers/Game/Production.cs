using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>A building with machines that make things, as last seen. Never changed, only replaced.</summary>
/// <param name="Lines">What it is doing, for the window on the right.</param>
internal sealed record Plant(Vector3D At, IReadOnlyList<ItemRecipeDefinition> Recipes, IReadOnlyList<string> Lines);

/// <summary>
/// Lets smelters, refineries, assemblers and fabricators make what the player orders. The machines are the game's own,
/// with its recipes, times and electricity; here they get their work and the material out of the containers of the
/// building and of what is connected to it, and what they made goes back there.
/// </summary>
internal static class Production
{
    public const string Tab = "Production";

    private static volatile Plant[] _plants = Array.Empty<Plant>(); // replaced as a whole

    /// <summary>Any thread. Null for what can't make anything.</summary>
    public static Plant? At(Vector3D at) => Array.Find(_plants, p => Cable.Near(p.At, at));

    public static Plant? Of(ScannedGrid? grid) => grid is { Category.IsBuilding: true } && grid.Side is Side.Yours or Side.Unknown && GridScanner.Alive(grid.Entity) ? At(grid.Entity.Data.GetWorldTransform().Position) : null;

    // ------------------------------------------------------------------ the bar

    private static readonly Dictionary<Guid, Design> TileOf = new(); // input step

    /// <summary>Input step.</summary>
    public static IReadOnlyList<Design> Tiles(Plant plant) => plant.Recipes.Select(r =>
    {
        if (TileOf.TryGetValue(r.Guid, out var known))
            return known;
        return TileOf[r.Guid] = new Design($"recipe:{r.Guid}", NameOf(r), Array.Empty<BlockTally>(), 0, false, new Classification(NameOf(r), true, true, Array.Empty<ReasonLine>(), Tab), default, r.Icon,
            () => System.Threading.Tasks.Task.FromResult<EntityBundle?>(null)) { Recipe = r };
    }).ToArray();

    private static string NameOf(ItemRecipeDefinition recipe) =>
        BlockCatalog.Text(recipe.DisplayNameOverride ?? (recipe.Outputs.Length > 0 ? recipe.Outputs[0].Item.DisplayName : default)) is { Length: > 0 } name ? name : recipe.DebugNameShort;

    private static int Each(ItemRecipeDefinition recipe) => recipe.Outputs.Length == 0 ? 1 : Math.Max(1, (int)recipe.Outputs.Where(o => ReferenceEquals(o.Item, recipe.Outputs[0].Item)).Sum(o => (double)o.Amount));

    public static string Title(Plant plant, ItemRecipeDefinition recipe) =>
        ProductionRules.Title(WorldState.WorksAt(plant.At).FirstOrDefault(o => o.Recipe == recipe.Guid), Each(recipe), recipe.TimeToConvert.TotalSeconds);

    public static BarTip Tip(int tile, ItemRecipeDefinition recipe) => new(tile, NameOf(recipe),
        FormattableString.Invariant($"{Made(recipe)} in {recipe.TimeToConvert.TotalSeconds:0.#} s"), $"Takes {string.Join(", ", recipe.Inputs.Select(Text))}");

    /// <summary>What comes out, each thing once. One of a single thing is not named again below its own name.</summary>
    private static string Made(ItemRecipeDefinition recipe)
    {
        var goods = recipe.Outputs.GroupBy(o => o.Item).Select(g => (Item: g.Key, Amount: g.Sum(o => (double)o.Amount))).Where(g => g.Amount > 0).ToArray();
        return goods.Length == 1 ? $"Makes {Goods.Number(goods[0].Amount)}" : string.Join(", ", goods.Select(g => $"{Goods.Number(g.Amount)} {BlockCatalog.Text(g.Item.DisplayName)}"));
    }

    private static string Text(ItemAmount some) => $"{Goods.Number((double)some.Amount)} {BlockCatalog.Text(some.Item.DisplayName)}";

    /// <summary>Input step: the tile was clicked.</summary>
    public static void Make(Plant plant, ItemRecipeDefinition recipe, int pieces) =>
        Change(plant, recipe, orders => ProductionRules.More(orders, recipe.Guid, pieces, Each(recipe)));

    /// <summary>Input step: right click. All the time, or not any more.</summary>
    public static void Switch(Plant plant, ItemRecipeDefinition recipe) => Change(plant, recipe, orders => ProductionRules.Switch(orders, recipe.Guid));

    private static void Change(Plant plant, ItemRecipeDefinition recipe, Func<IReadOnlyList<MakeOrder>, IReadOnlyList<MakeOrder>> change)
    {
        WorldState.ChangeWorks(plant.At, change);
        var now = WorldState.WorksAt(plant.At).FirstOrDefault(o => o.Recipe == recipe.Guid);
        BuildTool.Say(now == null ? $"{NameOf(recipe)} is not made any more." : $"{NameOf(recipe)}: {char.ToLowerInvariant(Title(plant, recipe)[0])}{Title(plant, recipe)[1..]}.", 3);
        Census.Soon();
    }

    // ------------------------------------------------------------------ server thread

    private static readonly Dictionary<Vector3D, string> Stopped = new(); // why each building stood still when it was last written to the log

    /// <summary>Every two seconds, with all grids of the player.</summary>
    public static void Update(IReadOnlyList<Counted> grids)
    {
        var plants = new List<Plant>();
        foreach (var grid in grids)
        {
            // A steam power plant takes its steam by conveyor; it makes nothing to order.
            if (!grid.AsBuilding || grid.Category.Title.Contains(GridRules.SteamPlantName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Research.Work(grid) is { } study)
            {
                plants.Add(study);
                continue;
            }
            var machines = new List<ItemConverterComponent>();
            // Only its own machines, and those on its pistons and hinges: not the boiler of a boiler house docked to it by connectors.
            foreach (var part in Economy.Parts(grid.Grid))
                part.VisitAllBlocksWithComponent<ItemConverterComponent>(m =>
                {
                    // Our boiler and high furnace make what they are told to, like the game's machines.
                    if (m.Definition.SpeedMultiplier > 0 && m.InputInventory is { } input && (!BlockCopies.Inventories.TryGetValue(input.Definition.Guid, out var role) || role is BlockRole.Boiler or BlockRole.Furnace))
                        machines.Add(m);
                }, includeSubgrids: false);
            if (machines.Count == 0)
                continue;
            var recipes = machines.SelectMany(RecipesOf).DistinctBy(r => r.Guid).ToArray();
            var lines = Work(grid, machines, recipes);
            plants.Add(new Plant(grid.At, recipes, lines));
            string stops = string.Join(", ", lines.Where(l => l.StartsWith("Stands still", StringComparison.Ordinal) || l.StartsWith("Waits for", StringComparison.Ordinal)));
            if (stops != Stopped.GetValueOrDefault(grid.At, ""))
                Log.Write($"\"{grid.Grid.DisplayName}\": {((Stopped[grid.At] = stops) == "" ? "works again" : stops)}.");
        }
        _plants = plants.ToArray();
    }

    private static IEnumerable<ItemRecipeDefinition> RecipesOf(ItemConverterComponent machine)
    {
        foreach (var (_, lists) in machine.Definition.RecipeDefinitions)
            foreach (var list in lists)
                foreach (var recipe in list.Recipes)
                    yield return recipe;
    }

    private static List<string> Work(Counted grid, List<ItemConverterComponent> machines, ItemRecipeDefinition[] recipes)
    {
        var stock = Fleet.StockOf(grid.Grid);
        var containers = stock.All;
        var lines = new List<string>();
        var making = new List<(string Name, double Left)>();
        var missing = new List<string>();
        var stops = ItemConverterComponent.FailureReasons.None;
        foreach (var machine in machines)
        {
            bool boils = IsOurs(machine); // what it makes goes on by its own conveyors, see SteamPower
            if (machine.OutputInventory is { } made && !boils)
                Empty(made, containers);
            var orders = WorldState.WorksAt(grid.At);
            var data = machine.Entity.Data;
            bool runs = data.TryGet<ItemConverterComponent.ConversionQueueItem>(out var current), waits = data.TryGet<ItemConverterComponent.ConversionQueueData>(out var queue) && queue.ConversionQueue.Count > 0;
            // Switched off in its design: then it would never make anything.
            if ((orders.Count > 0 || runs || waits) && machine.Entity.TryGet<PowerableBlockComponent>() is { Enabled: false } block)
                block.Enabled = true;
            double speed = machine.Definition.SpeedMultiplier, left = runs && current.Recipe.Value is { } now ? current.Times * now.TimeToConvert.TotalSeconds / speed : 0;
            if (!waits && left < ProductionRules.Short)
            {
                if (!runs && !boils)
                    Empty(machine.InputInventory, containers); // what is left of something else
                missing.Clear();
                foreach (var order in orders)
                    if (RecipesOf(machine).FirstOrDefault(r => r.Guid == order.Recipe) is { } recipe)
                    {
                        int begun = Feed(machine, recipe, order, boils ? new Fleet.Stock(new(), new()) : stock, missing);
                        if (begun == 0)
                            continue;
                        WorldState.ChangeWorks(grid.At, all => ProductionRules.Started(all, recipe.Guid, begun));
                        missing.Clear();
                        (runs, waits) = (data.TryGet(out current), true);
                        break;
                    }
            }
            if (runs && current.Recipe.Value is { } makes)
                making.Add((NameOf(makes), data.TryGet<ItemConverterComponent.CurrentRecipeData>(out var time) ? time.TimeLeft.TotalSeconds : 0));
            if ((waits || runs) && data.TryGet<ItemConverterComponent.RecipeFailureReasonData>(out var failure))
                stops |= failure.FailureReason;
        }
        foreach (var some in making.GroupBy(m => m.Name))
            lines.Add($"Makes {some.Key}{(some.Count() > 1 ? $" in {some.Count()} machines" : "")}");
        if (stops.HasFlag(ItemConverterComponent.FailureReasons.MissingResource))
            lines.Add("Stands still: no electricity");
        if (stops.HasFlag(ItemConverterComponent.FailureReasons.Unfunctional))
            lines.Add("A machine is damaged");
        if (stops.HasFlag(ItemConverterComponent.FailureReasons.InventoryFull))
            lines.Add("Stands still: its containers are full");
        if (making.Count == 0 && missing.Count > 0)
            lines.Add("Waits for " + string.Join(", ", missing.Distinct().Take(4)));
        var next = WorldState.WorksAt(grid.At).Where(o => recipes.Any(r => r.Guid == o.Recipe)).ToList(); // a smelter may still have steel ordered from before
        if (next.Count > 0)
            lines.Add("To do: " + string.Join(", ", next.Take(4).Select(o => recipes.FirstOrDefault(r => r.Guid == o.Recipe) is not { } r ? "?" : o.Left == ProductionRules.Endless ? $"{NameOf(r)} all the time" : $"{Goods.Number((double)o.Left * Each(r))} {NameOf(r)}")) + (next.Count > 4 ? $" and {next.Count - 4} more" : ""));
        else if (making.Count == 0)
            lines.Add("Makes nothing: press Production");
        return lines;
    }

    /// <summary>Gives a machine material for the next batches, and tells it to make them.</summary>
    /// <returns>How many.</returns>
    private static int Feed(ItemConverterComponent machine, ItemRecipeDefinition recipe, MakeOrder order, Fleet.Stock stock, List<string> missing)
    {
        // Boiler and high furnace only get what conveyors bring, and may have some of it in already.
        bool boils = IsOurs(machine);
        var material = recipe.Inputs.Select(i =>
        {
            var from = Sources(machine.InputInventory, i.Item, stock.For(i.Item));
            double inside = boils ? (double)machine.InputInventory.CountItem(i.Item) : 0;
            return (i.Item, Need: (double)i.Amount, From: from, Have: from.Sum(s => (double)s.CountItem(i.Item)) + inside, Inside: inside);
        }).ToList();
        int batches = ProductionRules.Next(order, recipe.TimeToConvert.TotalSeconds / machine.Definition.SpeedMultiplier, ProductionRules.Possible(material.Select(m => (m.Need, m.Have))));
        if (batches <= 0)
        {
            missing.AddRange(material.Where(m => m.Have < m.Need).Select(m => BlockCatalog.Text(m.Item.DisplayName)));
            return 0;
        }
        foreach (var (item, need, from, _, inside) in material)
        {
            double wanted = need * batches, got = inside;
            foreach (var source in from)
            {
                if (wanted - got < 0.001)
                    break;
                var before = source.CountItem(item);
                source.TransferByDef(machine.InputInventory, item, null, (FixedPoint)Math.Min(wanted - got, (double)before), allowPartial: true);
                got += (double)(before - source.CountItem(item));
            }
            if (need > 0)
                batches = Math.Min(batches, (int)Math.Floor(got / need + 1e-6)); // its own little store was full
        }
        return batches > 0 && machine.TryEnqueueRecipe(recipe, batches) ? batches : 0;
    }

    /// <summary>Boilers and high furnaces: SteamPower brings them their material.</summary>
    private static bool IsOurs(ItemConverterComponent machine) =>
        BlockCopies.Inventories.TryGetValue(machine.InputInventory.Definition.Guid, out var role) && role is BlockRole.Boiler or BlockRole.Furnace;

    /// <summary>The containers of the building first, then those that conveyors, docked connectors and the like lead to.</summary>
    private static List<InventoryComponent> Sources(InventoryComponent to, ItemDefinition item, List<InventoryComponent> containers)
    {
        var found = containers.Where(c => c.CountItem(item) > 0).ToList();
        if (to.ConveyorSystem == null)
            return found;
        foreach (var source in SteamPower.Reachable(to, item, back: true))
            if (!found.Contains(source) && source.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsContainer((string)block.Definition.UIData.Name ?? ""))
                found.Add(source);
        return found;
    }

    private static void Empty(InventoryComponent from, List<InventoryComponent> into)
    {
        foreach (var item in from.Items.ToArray().Select(i => i.Definition).Distinct().ToList())
            foreach (var container in into)
            {
                if (from.CountItem(item) is var there && there <= 0)
                    break;
                from.TransferByDef(container, item, null, there, allowPartial: true);
            }
    }
}
