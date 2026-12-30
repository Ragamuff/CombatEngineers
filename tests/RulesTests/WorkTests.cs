using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>Digging, inventories, the power of a grid, the workers, and hanging in the air to shoot.</summary>
public static class WorkTests
{
    private static readonly Vector3D Up = new(0, 1, 0);

    public static void Run(Action<string, bool> check, RuleSettings rules)
    {
        Inside(check);
        Power(check);
        Digging(check);
        People(check, rules);
        Making(check, rules);
        Paying(check);
        Rival(check, rules);
        Turning(check);
        Pasting(check);
    }

    private static void Paying(Action<string, bool> check)
    {
        Guid plate = Guid.NewGuid(), motor = Guid.NewGuid(), wire = Guid.NewGuid();
        string Name(Guid id) => id == plate ? "Steel plate" : id == motor ? "Motor" : "Wire";
        double Weigh(Guid id) => id == plate ? 35 : id == motor ? 25 : 20;
        var cost = new Dictionary<Guid, int> { [plate] = 10, [motor] = 3 };
        var have = new Dictionary<Guid, int> { [plate] = 12, [wire] = 5 };
        check("costs: a share is rounded up", Costs.Times(cost, 0.5) is var half && half[plate] == 5 && half[motor] == 2 && Costs.Times(cost, 0).Count == 0 && Costs.Times(cost, 1)[motor] == 3);
        check("costs: what is missing", Costs.Missing(cost, have) is { Count: 1 } missing && missing[motor] == 3);
        check("costs: a debt is no more than nothing", Costs.Missing(cost, new Dictionary<Guid, int> { [plate] = -4, [motor] = 3 })[plate] == 10);
        var left = Costs.Less(have, cost);
        check("costs: paid, also on credit", left[plate] == 2 && left[motor] == -3 && left[wire] == 5);
        check("costs: given back", Costs.Missing(have, Costs.Sum(new[] { left, cost })).Count == 0 && Costs.Sum(new[] { left, cost })[motor] == 0);
        check("costs: used up is gone", !Costs.Less(cost, cost).ContainsKey(plate));
        check("costs: weight in words", Costs.Weight(850) == "850 kg" && Costs.Weight(3340) == "3.3 t" && Costs.Weight(33_400) == "33 t" && Costs.Weight(1_234_000) == "1 234 t");
        check("costs: the most of it first", Costs.Parts(cost, Name) is ["10 Steel plate", "3 Motor"] && Costs.Parts(new Dictionary<Guid, int> { [plate] = 3, [motor] = 2, [wire] = 1 }, Name, 2) is ["3 Steel plate", "2 more kinds"]);
        check("costs: lines", Costs.Lines("Costs ", new[] { "a", "b", "c" }, 2).ToArray() is ["Costs a, b,", "c"] && !Costs.Lines("Costs ", Array.Empty<string>()).Any());
        var dear = new Dictionary<Guid, int> { [plate] = 100 };
        var start = Costs.Start(new (string, IReadOnlyDictionary<Guid, int>)[] { ("Light smelter", dear), ("Medium smelter", cost), ("Light power pole", new Dictionary<Guid, int> { [wire] = 1 }), ("Outpost", dear) }, Weigh);
        check("costs: the start pays for the cheapest of each kind", start[plate] == 10 && start[motor] == 3 && start[wire] == 4);
    }

    private static void Rival(Action<string, bool> check, RuleSettings rules)
    {
        var back = Steering.BackOff(default, new Vector3D(100, 0, 0), new Vector3D(0, 1, 0), 0).ToArray();
        check("stuck: straight back first, never forwards", (back[0] - new Vector3D(-6, 0, 0)).Length() < 0.01 && back.All(b => b.X < 0.01 && Math.Abs(b.Y) < 0.01));
        check("stuck: further the next time", Steering.BackOff(default, new Vector3D(100, 0, 0), new Vector3D(0, 1, 0), 2).First().Length() > 15);
        check("stuck: waits longer each time, a minute at most", Steering.Patience(0) == 0 && Steering.Patience(1) == 10 && Steering.Patience(2) == 20 && Steering.Patience(50) == 60);
        string[] none = Array.Empty<string>();
        check("opponent: an outpost first", OpponentRules.Next(none, none, false) is { Kind: OpponentRules.Outpost });
        check("opponent: a lost outpost stays lost", OpponentRules.Next(none, new[] { "Iron" }, true) is { Kind: OpponentRules.Barracks });
        check("opponent: then iron, then soldiers", OpponentRules.Next(new[] { "Outpost" }, none, true) is { Ore: "Iron" } && OpponentRules.Next(new[] { "Outpost" }, new[] { "Iron" }, true) is { Kind: OpponentRules.Barracks });
        var all = new[] { "Armoured outpost", "Light barracks", "Light barracks", "Medium barracks", "Light smelter", "Light boiler house", "Light steam power plant", "Light assembler", "Light research" };
        var ores = OreFields.Start.Select(o => o.Name).ToArray();
        check("opponent: content in the end", OpponentRules.Next(all, ores, true) == null && OpponentRules.Next(all.Skip(2).ToArray(), ores, true) is { Kind: OpponentRules.Barracks });
        check("opponent: goes on without a design for research", OpponentRules.Next(all.Where(t => t != "Light research").ToArray(), ores, true) is { Kind: OpponentRules.Research } && OpponentRules.Next(all.Where(t => t != "Light research").ToArray(), ores, true, _ => false) == null);
        check("opponent: rifles and rockets only once researched", OpponentRules.Wave(7, rifles: false) is { Rifles: 0, Rockets: 0, Militia: 20 } && OpponentRules.Wave(7, launchers: false) is { Rockets: 0, Rifles: > 0 });
        check("opponent: all its ore is there at the start", OpponentRules.Base.Where(w => w.Ore != null).All(w => ores.Contains(w.Ore)));
        check("opponent: the start pays for its base, all but two barracks", OpponentRules.Base.Where(w => w.Kind != OpponentRules.Outpost).GroupBy(w => w.Kind).All(g => Costs.StartSet.Any(s => OpponentRules.Is(g.Key, s.Kind) && s.Count >= g.Count() - (g.Key == OpponentRules.Barracks ? 2 : 0))));
        check("opponent: supplied by what it has", PopulationRules.Prosperity(0, OpponentRules.Supplied(none, false)) == 0 && PopulationRules.Prosperity(0, OpponentRules.Supplied(ores, true)) == 1);
        var waves = Enumerable.Range(0, 60).Select(w => OpponentRules.Wave(w)).ToArray();
        check("opponent: three attacks of militia only", waves[..3].All(w => w.Militia == w.Count) && waves[0].Count == 6);
        check("opponent: three with rifles and militia", waves[3..6].All(w => w is { Militia: > 0, Rifles: > 0, Rockets: 0 }));
        check("opponent: three of all kinds", waves[6..9].All(w => w is { Militia: > 0, Rifles: > 0, Rockets: > 0 }));
        check("opponent: then without militia", waves[9..].All(w => w is { Militia: 0, Rifles: > 0, Rockets: > 0 }));
        check("opponent: all of an attack are of some kind", waves.Select((w, i) => w.Count == OpponentRules.WaveSize(i)).All(x => x));
        check("opponent: who can't be trained is replaced", OpponentRules.Wave(7, barracks: false) is { Rifles: 0, Rockets: 0, Militia: 20 } && OpponentRules.Wave(1, outpost: false) is { Militia: 0, Rifles: 8 } && OpponentRules.Wave(5, false, false).Count == 0);
        check("opponent: trains what is missing most, and guards", OpponentRules.Lacks(new(3, 0, 0), new(3, 0, 0), true) == 0 && OpponentRules.Lacks(new(3, 0, 0), new(7, 0, 0), true) == null && OpponentRules.Lacks(new(3, 3, 0), new(6, 0, 0), true) == 1 && OpponentRules.Lacks(new(3, 0, 0), new(3, 0, 0), false) == null);
        check("opponent: the biggest attack and the guards are not more than it may have", waves.Max(w => w.Count) + OpponentRules.Guards <= OpponentRules.MostSoldiers);
        check("opponent: attacks grow, but not without end", OpponentRules.WaveSize(0) == 6 && OpponentRules.WaveSize(3) > OpponentRules.WaveSize(2) && OpponentRules.WaveSize(99) == OpponentRules.MostSoldiers - 10);
        check("opponent: those who are left count for the next attack", OpponentRules.Rest(new(0, 12, 5), new(2, 9, 6)) == new Troop(0, 3, 0) && OpponentRules.Rest(new(3, 0, 0), default).Count == 3);
        var seen = new (string, double)[] { ("Station", 900), ("Smelter", 1200), ("Station", 800), ("Barracks", 1000) };
        check("opponent: attacks different buildings, the nearest of a kind", Enumerable.Range(0, 10).Select(i => OpponentRules.Target(seen, null, i / 10.0)).Distinct().Order().SequenceEqual(new[] { 1, 2, 3 }));
        check("opponent: not the same kind twice in a row", Enumerable.Range(0, 11).All(i => OpponentRules.Target(seen, "Station", i / 10.0) is 1 or 3) && OpponentRules.Target(seen[..1], "Station", 0.5) == 0 && OpponentRules.Target(seen[..0], null, 0) == -1);
        double planet = 325_000;
        var home = new Vector3D(80812, -27978, -310100);
        var spots = OreFields.Opposite(home, planet, rules.OpponentMetres).ToArray();
        check("opponent: 5 km away on every side", spots.All(s => Math.Abs(OreFields.Distance(home, s, planet) - 5000) < 1) && spots.Distinct().Count() == spots.Length);
        // Hills everywhere but around the sixth place; the third one is flat too, but under water.
        double? Height(Vector3D d) => OreFields.Distance(d, spots[5], planet) < 300 ? planet + 10 : OreFields.Distance(d, spots[2], planet) < 300 ? planet - 20 : planet + 40 + 30 * Math.Sin(d.X * planet / 20);
        check("opponent: on flat and dry ground", OreFields.Flattest(spots, planet, Height, planet) == spots[5]);
    }

    private static void Making(Action<string, bool> check, RuleSettings rules)
    {
        Guid plates = Guid.NewGuid(), glass = Guid.NewGuid();
        IReadOnlyList<MakeOrder> none = Array.Empty<MakeOrder>();
        var some = ProductionRules.More(ProductionRules.More(none, plates, 10, 4), plates, 10, 4);
        check("make: pieces become whole batches, and add up", some is [{ Left: 6 }]);
        check("make: 1, 10, 100 or 1000 a click", (ProductionRules.Pieces(false, false), ProductionRules.Pieces(true, false), ProductionRules.Pieces(false, true), ProductionRules.Pieces(true, true)) == (1, 10, 100, 1000)
            && ProductionRules.More(none, plates, 1, 1) is [{ Left: 1 }]);
        check("make: ten seconds of steel at once", ProductionRules.Next(new(plates, 1000), 0.2, 500) == 50);
        check("make: all the time, and not any more", ProductionRules.Switch(none, glass) is [{ Left: ProductionRules.Endless }] && ProductionRules.Switch(some, plates).Count == 0);
        check("make: more of what is made all the time", ProductionRules.More(ProductionRules.Switch(none, glass), glass, 100, 1) is [{ Left: ProductionRules.Endless }]);
        var both = ProductionRules.Switch(some, glass);
        check("make: they take turns", ProductionRules.Started(both, plates, 2) is [{ Left: ProductionRules.Endless }, { Left: 4 }] && ProductionRules.Started(both, glass, 5) is [{ Left: 6 }, { Left: ProductionRules.Endless }]);
        check("make: done", ProductionRules.Started(some, plates, 6).Count == 0 && ProductionRules.Started(some, glass, 1) == some);
        check("make: as many as there is material for", ProductionRules.Possible(new[] { (2.0, 9.0), (1.0, 100.0) }) == 4 && ProductionRules.Possible(new[] { (2.0, 1.0) }) == 0);
        check("make: some seconds of work at once", ProductionRules.Next(new(glass, ProductionRules.Endless), 4, 50) == 3 && ProductionRules.Next(new(glass, 2), 1, 50) == 2 && ProductionRules.Next(new(glass, 20), 60, 50) == 1 && ProductionRules.Next(new(glass, 20), 1, 0) == 0);
        check("make: what stands below the name", ProductionRules.Title(null, 1, 2.5) == "2.5 s" && ProductionRules.Title(new(glass, 3), 4, 2) == "12 to go" && ProductionRules.Title(new(glass, ProductionRules.Endless), 1, 2) == "All the time");
        check("buttons: of a building", UnitButtons.OfBuilding(true, true, false, true) is [(UnitAction.Production, _, true), (UnitAction.Rally, _, false)] && UnitButtons.OfBuilding(false, false, false, false).Count == 0);
        check("buttons: Build says whether they go alone", UnitButtons.Of(false, false, false, welds: true, alone: false)[2].Text.Contains("off") && UnitButtons.Of(false, false, false, welds: true, alone: true)[2].Text.Contains("on"));
        check("health: the commander takes more", Health.OfCommander(50, 100, rules.CommanderHealth) is { Text: "100 / 200", Fraction: 0.5f });
        var spots = Enumerable.Range(0, 16).Select(i => Steering.Around(new Vector3D(5, 1, 5), Up, i, 2)).ToArray();
        check("rally: everybody has a place of their own", spots[0] == new Vector3D(5, 1, 5) && spots.All(s => Math.Abs(s.Y - 1) < 1e-9 && spots.Count(o => (o - s).Length() < 1.5) == 1));
    }

    private static void Pasting(Action<string, bool> check)
    {
        // A box 4 x 2 x 1 cells, turned a quarter about the up axis: 1 x 2 x 4, and back over the same middle.
        var home = new BoundingBoxI(new Vector3I(10, 0, 0), new Vector3I(13, 1, 0));
        var turned = new BoundingBoxI(new Vector3I(0, 0, -13), new Vector3I(0, 1, -10));
        var by = PasteMove.Keep(home, turned);
        check("paste: a turned copy keeps its middle", Math.Abs(turned.Min.X + turned.Max.X + 2 * by.X - home.Min.X - home.Max.X) <= 1
            && Math.Abs(turned.Min.Z + turned.Max.Z + 2 * by.Z - home.Min.Z - home.Max.Z) <= 1 && by.Y == 0);
        check("paste: not turned, not moved", PasteMove.Keep(home, home) == Vector3I.Zero);
        var arrows = PasteMove.Arrows(home, 0.25);
        check("paste: an arrow out of every side", arrows.Length == 6 && arrows.Select(a => a.Dir).Distinct().Count() == 6
            && arrows.All(a => Vector3D.Dot(a.To - a.From, new Vector3D(a.Dir.X, a.Dir.Y, a.Dir.Z)) > 0.4));
        var right = arrows.Single(a => a.Dir.X == 1);
        check("paste: the arrows stand outside the box", right.From.X > 13 * 0.25 + 0.125);
        check("paste: a ray through an arrow finds it, one beside it not",
            PasteMove.RayToSegment(new Vector3D(right.To.X, 10, right.To.Z), new Vector3D(0, -1, 0), right.From, right.To) < 0.01
            && PasteMove.RayToSegment(new Vector3D(right.To.X + 3, 10, right.To.Z), new Vector3D(0, -1, 0), right.From, right.To) > 2.9);
    }

    private static void Turning(Action<string, bool> check)
    {
        // However it stood before: every press shows, and four of them go all the way round.
        bool all = true;
        foreach (float start in new[] { 0f, 0.3f, 0.7f, -0.6f })
        {
            var faces = Enumerable.Range(0, 5).Select(i => GridSnap.Square(Quaternion.CreateFromAxisAngle(new Vector3(0, 1, 0), start + i * GridSnap.Turn(true)), Quaternion.Identity) * new Vector3(0, 0, -1)).ToArray();
            all &= Enumerable.Range(0, 4).All(i => Math.Abs(Vector3.Dot(faces[i], faces[i + 1])) < 0.01f) && Vector3.Dot(faces[0], faces[4]) > 0.99f;
        }
        check("snap: one press is a quarter turn", all);
        // Far from other buildings: the same cells and directions for two places close to each other.
        Vector3 up = Vector3.Normalize(new Vector3(0.3f, 1, 0.2f));
        Vector3D a = GridSnap.OnLattice(new Vector3D(101.3, 7, -55.9), up), b = GridSnap.OnLattice(new Vector3D(117.8, 7.4, -41.2), up);
        Vector3D across = a - b - (Vector3D)up * Vector3D.Dot(a - b, (Vector3D)up);
        var frame = GridSnap.Frame(up);
        double x = Vector3D.Dot(across, (Vector3D)(frame * new Vector3(1, 0, 0))), z = Vector3D.Dot(across, (Vector3D)(frame * new Vector3(0, 0, 1)));
        check("snap: on the same cells without a neighbour", Math.Abs(x / GridSnap.Step - Math.Round(x / GridSnap.Step)) < 1e-3 && Math.Abs(z / GridSnap.Step - Math.Round(z / GridSnap.Step)) < 1e-3
            && ((a - new Vector3D(101.3, 7, -55.9)).Length() < GridSnap.Step * 0.75));
        var turned = GridSnap.Level(Quaternion.CreateFromAxisAngle(up, 0.4f), up);
        check("snap: stands upright and squarely without a neighbour", Vector3.Dot(turned * new Vector3(0, 1, 0), up) > 0.999f && Math.Abs(Vector3.Dot(Quaternion.Inverse(frame) * (turned * new Vector3(0, 0, -1)), new Vector3(1, 0, 0))) is < 0.001f or > 0.999f);
    }

    private static void Inside(Action<string, bool> check)
    {
        var goods = Goods.Of(new Good[] { new("Iron", 10), new("Coal", 500), new("Iron", 2500), new("Dust", 0) }, 30, 100);
        check("goods: the same thing once, most first", goods.Items.SequenceEqual(new Good[] { new("Iron", 2510), new("Coal", 500) }));
        check("goods: heading and numbers", goods.Heading == "Inventory, 30 % full" && goods.Lines()[0] == ("Iron", "2 510"));
        check("goods: empty, and nothing that can hold anything", Goods.Of(Array.Empty<Good>(), 0, 5).Lines()[0].Name == "Empty" && Goods.Of(Array.Empty<Good>(), 0, 0) is { Heading: "Inventory", Full: null });
        check("goods: nearly empty is not 0", Goods.Of(new[] { new Good("Iron", 1) }, 0.1, 100).Heading.Contains("under 1 %"));
        var apart = Goods.Apart(Goods.Of(new Good[] { new("Iron", 10) }, 10, 100, "Cargo"), Goods.Of(new Good[] { new("Water", 5) }, 50, 50, "Liquids"), Goods.Of(Array.Empty<Good>(), 0, 0, "Gases"));
        check("goods: cargo and liquid apart, and no gases without a tank", apart.Select(g => g.Heading).SequenceEqual(new[] { "Cargo, 10 % full", "Liquids, 100 % full" }) && Goods.Apart() is [{ Heading: "Inventory" }]);
        check("one at a time: only the first has a time", Yard.Waiting(7.2, 10, 3) == "Ready in 8 s, 2 waiting" && Yard.Waiting(18, 10, 1) == "Waits for its turn" && Yard.Waiting(28, 10, 2) == "2 wait for their turn" && Yard.Waiting(-1, 10, 1) == "Ready in 0 s");
        var many = Goods.Of(Enumerable.Range(1, 30).Select(i => new Good($"Thing {i}", i)), 1, 1).Lines();
        check("goods: every single one is shown", many.Count == 30 && many[29].Name == "Thing 1");
        check("goods: more columns only when they are needed", Goods.Columns(new[] { 5, 3 }, 20) == 1 && Goods.Columns(new[] { 30 }, 20) == 2 && Goods.Columns(new[] { 30, 1 }, 15) == 3 && Goods.Columns(new[] { 500 }, 20) == Goods.MostColumns && Goods.Columns(new[] { 5 }, -3) == Goods.MostColumns);
        Vector3D level = Steering.Level(new(0, 50, 0), new(100, 0, 0), new(0, 1, 0), 90), near = Steering.Level(new(0, 50, 0), new(100, 0, 0), new(0, 1, 0), 12);
        check("flying: level off a rock, not past the place", Math.Abs(level.X - 40) < 1e-6 && level.Y == 0 && Math.Abs(near.X - 12) < 1e-6 && Steering.Level(default, new(0, 5, 0), new(0, 1, 0), 9) == Vector3D.Zero);
    }

    private static void Power(Action<string, bool> check)
    {
        check("power: makes less than it could", new GridPower(100, 400, 0, 0, 0, false).Lines(true) is [var made] && made.StartsWith("Produces 100 kW") && made.Contains("could be 400"));
        check("power: gets less than it needs", new GridPower(0, 0, 50, 200, 0, false).Lines(true) is [var draws] && draws.StartsWith("Draws 50 kW") && draws.Contains("needs 200"));
        check("power: content", new GridPower(0, 0, 200, 200, 0, false).Lines(true) is [var fine] && !fine.Contains("needs"));
        check("power: batteries either way", new GridPower(0, 0, 0, 0, 30, true).Lines(false)[0].StartsWith("Batteries give") && new GridPower(0, 0, 0, 0, -30, true).Lines(false)[0].StartsWith("Batteries charge"));
        var bank = new GridPower(0, 0, 0, 0, 800, true) { Banks = 3, Stored = 480_000, Room = 960_000 };
        check("batteries: how full and for how long", bank.BankLines() is ["3 batteries, 50 % full", var gives] && gives.EndsWith("empty in about 10 min") && (bank with { Battery = -80 }).BankLines()[1].EndsWith("full in about 1.7 h") && new GridPower().BankLines()[0].StartsWith("You have no battery"));
        var stores = new Store[]
        {
            new("Stock", StoreKind.Stock, new[] { ("Plate", GoodSort.Material, 10.0) }), new("Base", StoreKind.Base, new[] { ("Iron", GoodSort.Ore, 500.0), ("Plate", GoodSort.Material, 2.0) }),
            new("Mine", StoreKind.Apart, new[] { ("Iron", GoodSort.Ore, 70.0) }), new("Old mine", StoreKind.Apart, Array.Empty<(string, GoodSort, double)>()), new("Truck", StoreKind.Units, new[] { ("Coal", GoodSort.Ore, 5.0) }),
        };
        var table = Stores.Table(stores);
        check("stores: a column for each sort of place", table.Columns.SequenceEqual(new[] { "Start stock", "Main base", "Not connected", "Units", "Total" }));
        check("stores: materials first, then ores, with sums", table.Rows.Select(r => r.Name).SequenceEqual(new[] { "BUILDING MATERIALS", "Plate", "ORES AND LIQUIDS", "Iron", "Coal" }) && table.Rows[3].Cells.SequenceEqual(new[] { "-", "500", "70", "-", "570" }));
        check("stores: places apart by name", Stores.Places(stores).SequenceEqual(new[] { "Mine (not connected): 70 Iron", "Old mine (not connected): empty", "Truck (unit): 5 Coal" }) && Stores.Places(stores, 2) is [_, "and 2 more places"]);
        check("stores: too many are counted", Stores.Table(stores, 2).Rows[^1].Name == "and 2 more kinds");
        check("power: none at all", new GridPower().Lines(true).Count == 1 && new GridPower().Lines(false).Count == 0);
    }

    private static void Digging(Action<string, bool> check)
    {
        // A block of ore, 12 m wide and 8 m high, its top 4 m below the ground.
        var samples = new List<Vector3D>();
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 2; y++)
                for (int z = 0; z < 3; z++)
                    samples.Add(new Vector3D((x - 1) * 4, -6 - y * 4, (z - 1) * 4));
        var body = new OreBody("Iron", new(0, -8, 0), 8, samples.ToArray(), 4, 4, 1800, 10, 1);
        var foot = Vector3D.Zero;
        var dig = Dig.Of(body);
        check("dig: all of it within reach", Mining.Rest(dig, new[] { body }, foot, Up, 100) is { Samples.Length: 18, Amount: 1800 });
        check("dig: only as deep as it reaches", Mining.Rest(dig, new[] { body }, foot, Up, 7) is { Samples.Length: 9, Amount: 900 } && Mining.Rest(dig, new[] { body }, foot, Up, 3) == null);
        check("dig: another ore is another deposit", Mining.Rest(dig, new[] { body with { Name = "Coal" } }, foot, Up, 100) == null);
        check("dig: what fell apart still counts", Mining.Rest(dig, new[] { body with { Samples = samples.Take(6).ToArray(), Amount = 600 }, body with { Samples = samples.Skip(6).ToArray(), Amount = 1200 } }, foot, Up, 100) is { Samples.Length: 18, Amount: 1800 });
        check("dig: the closest first", Mining.Next(body, foot, Up, 3) == new Vector3D(0, -6, 0));
        var shallow = body with { Samples = new Vector3D[] { new(0, -1, 0), new(9, -1, 0) } };
        check("dig: what carries them goes last", Mining.Next(shallow, foot, Up, 3) == new Vector3D(9, -1, 0) && Mining.Next(shallow with { Samples = new Vector3D[] { new(0, -1, 0) } }, foot, Up, 3) == new Vector3D(0, -1, 0));
        check("dig: what is heavy leaves the ground it stands on", Mining.Spare(shallow with { Amount = 200 }, foot, Up, 3) is { Samples.Length: 1, Amount: 100 } && Mining.Spare(shallow with { Samples = new Vector3D[] { new(0, -1, 0) } }, foot, Up, 3) == null && Mining.Spare(body, foot, Up, 3) is { Samples.Length: 18 });

        var bites = Mining.Split(samples[0], 4, foot);
        bool covered = true;
        for (double x = -1.9; x <= 1.9; x += 0.38)
            for (double y = -1.9; y <= 1.9; y += 0.38)
                for (double z = -1.9; z <= 1.9; z += 0.38)
                    covered &= bites.Any(b => (b - samples[0] - new Vector3D(x, y, z)).Length() <= Mining.BiteRadius);
        check("dig: the bites leave nothing between them", covered && bites.Count is > 1 and <= 27);

        // Dug up to the end, everything comes out once.
        OreBody? rest = body;
        int pieces = 0;
        while (rest != null && Mining.Next(rest, foot, Up, 3) is { } piece && pieces++ < 100)
            rest = Mining.Without(rest, piece);
        check("dig: gets used up", rest == null && pieces == 18);
        check("dig: gets less", Math.Abs(Mining.Without(body, samples[0])!.Amount - 1700) < 1e-6);

        dig.Wait(60, 30);
        check("dig: an even rate", Math.Abs(dig.Owed - 30) < 1e-9);
        dig.Wait(60, 3600);
        check("dig: no rush after a long stop", dig.Owed == 60);

        var drill = new DrillHead(new(0, 1, 0), 2, 8, 1, 20);
        var assigned = Mining.Assign(new[] { drill, drill with { At = new(1, 1, 0) } }, new List<Dig>(), new[] { body }, foot, Up, 1);
        check("dig: two drills share a deposit", assigned is [{ Drills: 2 } one] && Math.Abs(one.PerMinute - 2 * 8 * 10 * 60) < 1e-6);
        // The hole below them is empty by now, the rest lies at the side.
        var side = body with { Samples = samples.Where(s => s.X > 1).ToArray(), Amount = 600 };
        var again = Mining.Assign(new[] { drill }, assigned, new[] { side }, foot, Up, 1);
        check("dig: goes on beside the hole", again is [{ Drills: 1, Rest.Samples.Length: 6 }]);
        check("dig: the rate falls with the depth", Mining.RateOf(again[0], 50) is { } rate && Mining.RateOf(again[0], 5)!.Value.PerMinute < rate.PerMinute);
        check("dig: nothing left, nothing to tell", Mining.RateOf(Mining.Assign(new[] { drill }, assigned, Array.Empty<OreBody>(), foot, Up, 1)[0], 50) == null);
    }

    private static void People(Action<string, bool> check, RuleSettings rules)
    {
        check("workers: at the centre, not in barracks", Shown(DesignGroups.FromCentre, DesignGroups.Workers) && Shown(DesignGroups.FromCentre, "Militia") && !Shown("Infantry", DesignGroups.Workers));
        check("no vehicles at the centre", !DesignGroups.Shows(DesignGroups.FromCentre, new Classification("Light mining vehicle", false, true, Array.Empty<ReasonLine>(), "Vehicles")));
        check("riflemen: in barracks, not at the centre", Shown("Infantry", "Infantry") && !Shown(DesignGroups.FromCentre, "Infantry"));
        check("sites: heavier takes longer, up to a limit", Yard.BuildingSeconds(0, rules) == rules.BuildingSeconds && Yard.BuildingSeconds(100_000, rules) > Yard.BuildingSeconds(10_000, rules) && Yard.BuildingSeconds(1e9, rules) == rules.BuildingSecondsMost);

        foreach (var from in new Vector3D[] { new(100, 0, 0), new(0, 0, -300), new(10, 0, 10), new(0, 0, 0) })
        {
            Vector3D aim = new(0, 120, 0), perch = Steering.Perch(from, aim, Up, 60);
            double away = (perch - aim).Length();
            check($"perch from {from.X:0},{from.Z:0}: just within reach, below it", away is > 36 and < 60 && perch.Y < aim.Y && perch.Y > 60);
        }
        check("perch: on the side one comes from", Steering.Perch(new(100, 0, 0), new(0, 120, 0), Up, 60).X > 0);
        var stands = new Place(new(10, 0, 0), Quaternion.Identity);
        var crate = new BoundingBox(new(-1, -1, -1), new(1, 1, 1));
        check("sight: meets a box, or passes by", SitePlanner.Enters(Vector3D.Zero, new(1, 0, 0), stands, crate) == 9 && SitePlanner.Enters(Vector3D.Zero, new(0, 1, 0), stands, crate) == null
            && SitePlanner.Enters(Vector3D.Zero, new(-1, 0, 0), stands, crate) == null && SitePlanner.Enters(new(10, 0, 0), new(1, 0, 0), stands, crate) == 0);
        // A wall 5 m from the middle in every direction.
        double Away(Vector3D p) => Math.Max(0, Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) - 5);
        var outside = SitePlanner.Beside(new(2, 0, 0), Vector3D.Zero, Up, Away, 10, 8);
        check("beside: out of a building site, the short way", outside == new Vector3D(15, 0, 0));
        check("beside: from its very middle too", Away(SitePlanner.Beside(Vector3D.Zero, Vector3D.Zero, Up, Away, 10, 8)) >= 10);
        check("ore: what is left is exact and does not grow", OreMap.Exact(73_412.9) == "73 412" && OreMap.Settle(1000, 1040) == 1000 && OreMap.Settle(1000, 900) == 900 && OreMap.Settle(1000, 5000) == 5000);
        check("ore: the number goes down piece by piece, not hole by hole", new OreBody("Iron", default, 5, new Vector3D[1], 1, 0, 73_000, 1, 1).LabelWith(944.5) == "Iron, at the surface, 73 944");
        check("switched on: what makes it move", GridRules.Drives("ThrusterAtmo") && GridRules.Drives("PowerBattery") && !GridRules.Drives("ToolGrinder"));
        check("buttons: Repair says whether they go alone, and is lit", UnitButtons.Of(false, false, false, welds: true, mends: true, cares: true)[3] is (UnitAction.Repair, "Repair (auto: on)", true));
        check("buttons: right click switches the automatic ones", UnitButtons.RightClick(UnitAction.Repair) == UnitAction.AutoRepair && UnitButtons.RightClick(UnitAction.Build) == UnitAction.AutoBuild && UnitButtons.RightClick(UnitAction.Haul) == UnitAction.AutoHaul && UnitButtons.RightClick(UnitAction.Stop) == null);
        check("buttons: build and grind only with the tools", UnitButtons.Of(false, false, false, welds: true) is [_, _, (UnitAction.Build, "Build", false), (UnitAction.Repair, "Repair (auto: off)", false)] && UnitButtons.Of(false, false, false, grinds: true, picks: true) is [_, _, (UnitAction.Haul, "Unload (auto: off)", false), (UnitAction.Take, "Load", false), (UnitAction.Grind, "Grind down", true), (UnitAction.HaulPatrol, "Haul patrol", false)]);
        int[] Places(IReadOnlyList<(UnitAction Action, string Text, bool On)> all) => new[] { UnitAction.Haul, UnitAction.Take, UnitAction.HaulPatrol }.Select(a => all.ToList().FindIndex(b => b.Action == a)).ToArray();
        check("buttons: Unload and Load in the same place for everybody", new[]
        {
            UnitButtons.Of(false, false, false, grinds: true, bags: true), UnitButtons.Of(false, false, false, digs: true, bags: true), UnitButtons.Of(false, false, false, welds: true, bags: true), UnitButtons.Of(false, false, false, bags: true),
            UnitButtons.Of(false, false, false, welds: true, grinds: true, digs: true, bags: true), UnitButtons.Of(true, true, false, bags: true), UnitButtons.Of(true, true, false, digs: true, bags: true),
        }.Select(Places).All(p => p[0] == 2 && p[1] == 3));
        check("buttons: a welder unloads alone too, and nothing gets lost", UnitButtons.Of(false, false, false, welds: true, bags: true, hauls: true) is [(UnitAction.Stop, _, _), (UnitAction.Patrol, _, _), (UnitAction.Haul, "Unload (auto: on)", _), (UnitAction.Take, _, _), (UnitAction.Build, _, _), (UnitAction.Repair, _, _), (UnitAction.HaulPatrol, _, _)]
            && UnitButtons.Of(true, true, false, welds: true, bags: true).Select(b => b.Action).Distinct().Count() == 12);
        check("buttons: a miner digs, and unloads alone or not", UnitButtons.Of(false, false, false, bags: true, digs: true, mines: true, hauls: true) is [_, _, (UnitAction.Haul, "Unload (auto: on)", false), (UnitAction.Take, _, _), (UnitAction.Dig, "Dig", true), (UnitAction.HaulPatrol, _, _)]
            && !UnitButtons.Of(false, false, false, welds: true, bags: true).Any(b => b.Action == UnitAction.Dig));
        check("buttons: soldiers embark, those aboard get out, transports both", UnitButtons.Of(false, false, false, walks: true) is [_, _, (UnitAction.Embark, _, false)] && UnitButtons.Of(false, false, false, rides: true) is [_, _, (UnitAction.Disembark, _, _)] && UnitButtons.Of(false, true, false).Count == 4);

        // Somebody to train is a design of their group.
        bool Shown(string tab, string group) => DesignGroups.Shows(tab, new Classification("", false, true, Array.Empty<ReasonLine>(), group));
    }
}

/// <summary>The tools people are given have to be the server's prefabs: each tool also has a definition of another kind, with another id, that breaks the training.</summary>
public static class ToolTests
{
    public static void Run(Action<string, bool> check, string project, string content)
    {
        string code = File.ReadAllText(Path.Combine(project, "Game", "Army.cs"));
        var prefabs = Directory.EnumerateFiles(Path.Combine(content, "CharacterTools"), "*_Server.def", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        foreach (string tool in new[] { "Rifle", "Drill", "Pistol", "RocketLauncher", "HandWelder", "HandGrinder" })
        {
            string id = System.Text.RegularExpressions.Regex.Match(code, $@"\b{tool} = new\(""([0-9a-f-]+)""\)").Groups[1].Value;
            check($"tools: {tool} is a prefab of the server", id != "" && prefabs.Any(p => p.Contains($"\"Guid\": \"{id}\"") && p.Contains("PrefabDefinitionObjectBuilder")));
        }
    }
}
