using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>What the player's side has, for the line at the top of the command view. Power in kW.</summary>
/// <param name="People">All of them, <paramref name="Workers"/>: those who are at work in buildings that need people.</param>
/// <param name="NewPeople">How many more there are every minute.</param>
/// <param name="Made">Electricity made right now, <paramref name="Most"/>: what could be made. Without batteries.</param>
/// <param name="Used">Electricity used by everything, <paramref name="ToPeople"/>: by the population centres.</param>
internal sealed record Totals(double People, int Workers, double NewPeople, int Centres, double Made, double Most, double Used, double ToPeople)
{
    /// <summary>Only its batteries count: those of all buildings.</summary>
    public GridPower Batteries { get; init; }
    public double Free => People - Workers;
}

/// <summary>Adds up population and electricity. Server side: only that knows what every block uses.</summary>
internal static class Economy
{
    private static readonly Guid Electricity = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    private static volatile Totals _now = new(0, 0, 0, 0, 0, 0, 0, 0);

    public static Totals Now => _now;

    private static volatile string[] _trouble = Array.Empty<string>(); // why boilers and steam engines stand still

    public static void Count(List<Counted> grids)
    {
        double made = 0, most = 0, used = 0, toPeople = 0;
        GridPower kept = default;
        foreach (var counted in grids)
        {
            var flow = Flow(counted.Grid, false);
            var (makes, could, uses) = (flow.Made, flow.Most, flow.Used);
            if (counted.AsBuilding)
                kept = kept with { Battery = kept.Battery + flow.Battery, Banks = kept.Banks + flow.Banks, Stored = kept.Stored + flow.Stored, Room = kept.Room + flow.Room };
            made += makes;
            most += could;
            used += uses;
            if (counted.Category is { Complete: true, Group: DesignGroups.Population })
                toPeople += uses;
        }
        string[] before = _trouble;
        _trouble = grids.Where(g => g.AsBuilding).SelectMany(g => SteamPower.TroubleAt(g.At).Select(t => $"\"{g.Grid.DisplayName}\": {char.ToLowerInvariant(t[0])}{t[1..]}")).Take(3).SelectMany(t => t.Split(". ")).ToArray(); // a sentence a line, the window is as wide as the longest
        static string Same(string line) => new(line.Where(c => !char.IsDigit(c)).ToArray()); // the amounts change all the time
        if (!before.Select(Same).SequenceEqual(_trouble.Select(Same)))
            Log.Write($"Power: {PopulationRules.Kilowatts(made)} of {PopulationRules.Kilowatts(most)}. {(_trouble.Length == 0 ? "Nothing stands still" : string.Join(". ", _trouble))}.");
        var centres = WorldState.Centres.Where(c => !c.Gone).ToList();
        int workers = grids.Where(g => g.Category.Complete).Sum(g => g.Category.Workers) + Construction.Workers;
        _now = new Totals(centres.Sum(c => Math.Max(0, c.People)), workers, centres.Where(c => c.Running).Sum(c => PopulationRules.PeoplePerMinute(c.Stage, c.Supplied, RtsView.Rules)) * CentreLife.Speed,
            centres.Count, made, most, used, toPeople) { Batteries = kept };
    }

    /// <summary>The numbers at the top of the command view with what is behind them.</summary>
    public static IReadOnlyList<TotalTile> Tiles()
    {
        var sum = _now;
        var centres = WorldState.Centres.Where(c => !c.Gone).ToList();
        var rules = RtsView.Rules;
        static string N(double value) => FormattableString.Invariant($"{value:0.#}");
        static string Signed(double kw) => (kw < 0 ? "-" : "+") + PopulationRules.Kilowatts(Math.Abs(kw));
        var people = new List<string> { $"{Math.Floor(Math.Max(0, sum.Free)):0} free, {sum.Workers} at work" };
        foreach (var c in centres)
            people.Add($"{char.ToUpperInvariant(GridRules.Centre(c.Stage)[0])}{GridRules.Centre(c.Stage)[1..]}: {Math.Floor(Math.Max(0, c.People)):0}, "
                + (c.Running ? $"+{N(PopulationRules.PeoplePerMinute(c.Stage, c.Supplied, rules) * CentreLife.Speed)} per minute at a prosperity of {Math.Floor(PopulationRules.Prosperity(c.Stage, c.Supplied) * 100):0} %" : "unfinished, does not grow"));
        people.Add("Soldiers and mining by hand take people");
        double spare = sum.Most - sum.Used, wanted = centres.Where(c => c.Running && !PopulationRules.Off(WorldState.OffAt(c.At), PopulationRules.Electricity)).Sum(c => PopulationRules.Wanted(c.Stage, PopulationRules.Electricity, rules)), short_ = sum.ToPeople - wanted;
        var tiles = new List<TotalTile>
        {
            new TotalTile("Population", $"{Math.Floor(sum.People):0}", $"+{N(sum.NewPeople)} / min", true, people) { Free = $"{Math.Floor(Math.Max(0, sum.Free)):0}" },
            new TotalTile("Electricity produced", $"{PopulationRules.Kilowatts(sum.Made)} / min", Signed(spare), spare >= 0, new[]
            {
                $"Produced: {Power(sum.Made)}, could be {Power(sum.Most)}", $"Used: {Power(sum.Used)}, of it {Power(sum.ToPeople)} in population centres",
                spare >= 0 ? $"To spare: {Power(spare)}" : $"Missing: {Power(-spare)}", sum.Batteries.Battery > 0.05 ? $"Batteries give {Power(sum.Batteries.Battery)} on top" : "Batteries are not counted here, they only keep it",
            }.Concat(_trouble).ToArray()),
            new TotalTile("To population centres", $"{PopulationRules.Kilowatts(sum.ToPeople)} / min", short_ < -0.5 ? Signed(short_) : null, short_ >= -0.5, new[]
            {
                $"They would take {Power(wanted)}", short_ < -0.5 ? "They take what the others leave. More power plants, connected with cables, give them more" : "They get all they can use",
            }),
        };
        // Always there, or the others would jump about when the first battery is built or the last one is lost.
        var banks = sum.Batteries;
        tiles.Insert(2, new TotalTile("Battery banks", $"{(banks.Room > 0 ? Math.Floor(banks.Stored / banks.Room * 100 + 1e-6) : 0):0} %", Math.Abs(banks.Battery) < 0.5 ? null : Signed(-banks.Battery), banks.Battery < 0.5, banks.BankLines()));
        if (Treasury.Tile() is { } goods)
            tiles.Add(goods);
        return tiles;
    }

    /// <summary>Server thread. Whether something on a grid could make electricity now.</summary>
    public static bool CanMake(CubeGridComponent grid)
    {
        if (Of(grid).Most > 5) // a boiler makes 1 kW
            return true;
        // At night, or without wind: it makes some again, and until then there are batteries.
        bool waits = false;
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => waits |= GridRules.SunOrWind((string)b.Definition.UIData.Name ?? ""), includeSubgrids: false);
        return waits;
    }

    /// <summary>Server thread. What grids that share their electricity can give now, batteries with it, and what they use.</summary>
    public static (double Could, double Used) Net(IEnumerable<CubeGridComponent> grids)
    {
        double could = 0, used = 0;
        foreach (var grid in grids)
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
            {
                bool keeps = (string)b.Definition.UIData.Name == GridRules.BatteryBlock;
                foreach (var (current, most, consumer) in Flows(b.Entity))
                    if (!consumer)
                        could += Math.Max(current, most);
                    else if (!keeps) // what loads a battery is left over
                        used += current;
            }, includeSubgrids: false);
        return (could, used);
    }

    private static (double Made, double Most, double Used) Of(CubeGridComponent grid)
    {
        var flow = Flow(grid, false);
        return (flow.Made, flow.Most, flow.Used);
    }

    /// <summary>Server thread. Everything about the electricity of one grid, also of what hangs on its pistons and hinges.</summary>
    public static GridPower Flow(CubeGridComponent grid, bool whole = true)
    {
        double made = 0, most = 0, used = 0, wanted = 0, battery = 0;
        bool stores = false;
        int banks = 0;
        double stored = 0, room = 0;
        void Add(CubeBlockComponent b)
        {
            // A battery only passes on what others make.
            bool keeps = (string)b.Definition.UIData.Name == GridRules.BatteryBlock;
            stores |= keeps;
            if (keeps && b.Entity.TryGet<ResourceContainerComponent>() is { } bank)
            {
                banks++;
                stored += (double)bank.CurrentChargeValue;
                room += (double)bank.MaxChargeValue;
            }
            foreach (var (current, could, consumer) in Flows(b.Entity))
                if (keeps)
                    battery += consumer ? -current : current;
                else if (consumer)
                {
                    used += current;
                    wanted += Math.Max(current, could);
                }
                else
                {
                    made += current;
                    most += Math.Max(current, could);
                }
        }
        if (whole)
            foreach (var part in Parts(grid))
                part.VisitAllBlocksWithComponent<CubeBlockComponent>(Add, includeSubgrids: false);
        else
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(Add, includeSubgrids: false);
        return new GridPower(made, most, used, wanted, battery, stores) { Banks = banks, Stored = stored, Room = room };
    }

    /// <summary>
    /// Server thread. The grid and what hangs on its pistons and hinges: one building. Not what is docked by connectors,
    /// that is another building, with its own electricity and goods, in our world.
    /// </summary>
    public static List<CubeGridComponent> Parts(CubeGridComponent grid)
    {
        var joined = FactoryWorld.LoadingOurs ? CableGrid.Joined(grid.Entity) : null;
        var parts = new List<CubeGridComponent>();
        foreach (var part in grid.GetAllGridsInShip().ToArray())
            if ((ReferenceEquals(part, grid.Entity) || joined == null || (part.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors.ConveyorSystemComponent>() is { } s && joined.Contains(s)))
                && part.TryGet<CubeGridComponent>() is { } one)
                parts.Add(one);
        return parts;
    }

    /// <summary>Server thread. The electricity one block makes or uses, in kW.</summary>
    public static List<(double Current, double Could, bool Consumer)> Flows(Entity block)
    {
        var found = new List<(double, double, bool)>();
        foreach (var node in block.All<IResourceNode>())
        {
            // Asked the way the game does it. Some blocks name no resource.
            using var buffer = Keen.VRage.Library.Memory.Buffer.Inline4<ResourceNodeData>("CombatEngineersFlows");
            node.GetResources(buffer);
            foreach (var flow in buffer)
                if (flow.Resource?.Guid == Electricity)
                    found.Add((Math.Abs((double)flow.Current), Math.Abs((double)flow.CurrentMax), flow.IsConsumer));
        }
        return found;
    }

    private static string Power(double kw) => PopulationRules.Power(kw);
}
