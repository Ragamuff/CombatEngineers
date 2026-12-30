using System.Text.Json.Nodes;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Snapping, conveyor lines, the copied blocks and steam.</summary>
public static class ConveyorTests
{
    public static void Run(Action<string, bool> check, string content)
    {
        Lines(check);
        Snapping(check);
        Steam(check);
        if (Directory.Exists(content))
            Files(check, content);
    }

    /// <summary>Openings of the game's blocks, from its files, rounded to cells: where they are and where they face.</summary>
    private static (Vector3D At, Vector3D Out)[] Openings(LinePart part, bool large) => (part, large) switch
    {
        (LinePart.Straight, true) => Pair(-1.125, 1.375),
        (LinePart.Straight, false) => Pair(-0.125, 0.375),
        (LinePart.Short, true) => Pair(-0.125, 0.375),
        (LinePart.Slice, _) => Pair(-0.125, 0.125),
        (LinePart.Connector, true) => Pair(-0.375, 0.625),
        (LinePart.Connector, false) => Pair(-0.125, 0.375),
        (LinePart.Curve, true) => new[] { (new Vector3D(0.125, -0.125, -0.875), new Vector3D(0, 0, -1)), (new Vector3D(0.125, 1.125, 0.375), new Vector3D(0, 1, 0)) },
        _ => new[] { (new Vector3D(0.125, 0.125, -0.125), new Vector3D(0, 0, -1)), (new Vector3D(0.125, 0.375, 0.125), new Vector3D(0, 1, 0)) },
    };

    private static (Vector3D, Vector3D)[] Pair(double front, double back) =>
        new[] { (new Vector3D(0.125, 0.125, front), new Vector3D(0, 0, -1)), (new Vector3D(0.125, 0.125, back), new Vector3D(0, 0, 1)) };

    /// <summary>Follows the line from opening to opening.</summary>
    private static bool Holds(IReadOnlyList<LineBlock>? blocks, bool large, Vector3D start, Vector3D along, Vector3D end, Vector3D into)
    {
        if (blocks == null)
            return false;
        foreach (var block in blocks)
        {
            if ((block.At.At - new Vector3D(GridSnap.Lattice(block.At.At.X), GridSnap.Lattice(block.At.At.Y), GridSnap.Lattice(block.At.At.Z))).Length() > 1e-9)
                return false;
            var both = Openings(block.Part, large).Select(o => (At: block.At.Point(o.At), Out: block.At.Direction(o.Out))).ToArray();
            int entry = Array.FindIndex(both, o => (o.At - start).Length() < 1e-4 && Vector3D.Dot(o.Out, along) < -0.999);
            if (entry < 0)
                return false;
            (start, along) = both[1 - entry];
        }
        return (start - end).Length() < 1e-4 && Vector3D.Dot(along, into) < -0.999;
    }

    private static void Lines(Action<string, bool> check)
    {
        Vector3D x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1), from = new(5.125, 2.125, -3.125);
        foreach (bool large in new[] { true, false })
        {
            void Line(string what, Vector3D by, Vector3D start, Vector3D end, bool fits = true)
            {
                var legs = ConveyorLine.Route(by, start, end, large);
                var blocks = legs == null ? null : ConveyorLine.Build(from, legs, large);
                check($"line: {what}, {(large ? "large" : "small")}", fits ? Holds(blocks, large, from, start, from + by, end) : blocks == null);
            }
            Line("straight", x * 17.5, x, -x);
            Line("any whole number of cells", x * 13.25, x, -x);
            Line("backwards along z", z * -20, -z, z);
            Line("two connectors and nothing between", x * (large ? 2 : 1), x, -x);
            Line("too close", x * (large ? 1.5 : 0.75), x, -x, false);
            Line("aside", x * 20 + z * 7.25, x, -x);
            Line("aside and up", x * 30 + z * 5 + y * 4, x, -x);
            Line("half a metre aside", x * 15 + z * 0.5, x, -x);
            Line("around a corner", x * 12 + z * -9.5, x, z);
            Line("around a corner and up", x * 15 + z * -9.5 + y * 3.5, x, z);
            Line("the other one is behind", x * -10, x, -x, false);
            Line("both face the same way, side by side", z * 5, x, x);
            Line("both face the same way, one further ahead and up", x * 7.5 + z * -10 + y * 5, x, x);
            Line("both face the same way, the other one behind", x * -6 + z * 7.5, x, x);
            Line("both face the same way, one in front of the other", x * 10, x, x, false);
            Line("straight up", y * 12, y, -y);
            Line("from a roof to a wall", y * 8 + x * 10, y, -x);
            if (large)
                Line("a little aside: out and back again", x * 20 + z * 2, x, -x);
                if (large)
                    Line("too little room ahead to step aside", x * 6 + z * 2, x, -x, false);
        }
        var parts = ConveyorLine.Build(from, new[] { new Leg(x, 20) }, true)!;
        check("line: few long pieces", parts.Count(p => p.Part == LinePart.Straight) == 7 && parts.Count == 10);
    }

    private static void Snapping(Action<string, bool> check)
    {
        var size = Guid.NewGuid();
        var box = new BoundingBox(new Vector3(-0.125f, -0.125f, -0.125f), new Vector3(9.875f, 4.875f, 7.375f));
        Vector3 up = Vector3.Normalize(new Vector3(0.2f, 1, -0.1f));
        var there = new Place(new Vector3D(1000, -50, 320), SitePlanner.Upright(new Vector3(1, 0, 2), up, 0.3f));
        Vector3D Level(double x, double z) => there.Point(new Vector3D(x, -0.125, z));
        // A connector in each end wall, one metre and a bit up.
        Port east = new(new Vector3D(9.875, 1.375, 3.625), new Vector3D(1, 0, 0), size), west = new(new Vector3D(-0.125, 1.375, 3.625), new Vector3D(-1, 0, 0), size);
        var turned = there.Turn * Quaternion.CreateFromAxisAngle(new Vector3(0, 1, 0), 0.3f);

        var plain = GridSnap.Fit(Level(31, 4), turned, box, Array.Empty<Port>(), up, there, box, Array.Empty<Port>(), false);
        var seen = there.Inverse * plain.At;
        check("snap: turned like the other", seen.IsNear(seen with { Turn = Quaternion.Identity }));
        check("snap: same level", Math.Abs(seen.At.Y) < 1e-6);
        check("snap: whole steps apart", Math.Abs(seen.At.X / 2.5 - Math.Round(seen.At.X / 2.5)) < 1e-3 && Math.Abs(seen.At.Z / 2.5 - Math.Round(seen.At.Z / 2.5)) < 1e-3);
        check("snap: near where it was put", (seen.At - new Vector3D(26, 0, 0.5)).Length() < 2.5);
        check("snap: a step up on higher ground", Math.Abs((there.Inverse * GridSnap.Fit(there.Point(new Vector3D(31, 2.4, 4)), turned, box, Array.Empty<Port>(), up, there, box, Array.Empty<Port>(), false).At).At.Y - 2.5) < 1e-6);

        var docked = GridSnap.Fit(Level(16, 4), turned, box, new[] { east, west }, up, there, box, new[] { east, west }, false);
        check("snap: docks to the connector near it", docked.Docked && (west.On(docked.At).At - east.On(there).At).Length() < 1e-4);
        var low = west with { At = new Vector3D(-0.125, 2.125, 2.625) };
        var far = GridSnap.Fit(Level(40, 4.5), turned, box, new[] { low }, up, there, box, new[] { east, west }, false);
        var between = there.Inverse.Direction(low.On(far.At).At - east.On(there).At);
        check("snap: connectors opposite each other", !far.Docked && far.Opposite && Math.Abs(between.Y) < 1e-4 && Math.Abs(between.Z) < 1e-4);
        check("snap: not to a connector that is in use", !GridSnap.Fit(Level(16, 4), turned, box, new[] { west }, up, there, box, new[] { east with { Free = false } }, false).Docked);
        check("snap: not to another kind of connector", !GridSnap.Fit(Level(16, 4), turned, box, new[] { west }, up, there, box, new[] { east with { Size = Guid.NewGuid() } }, false).Docked);

        var line = new BoundingBox(new Vector3(-0.625f, -0.625f, -0.125f), new Vector3(0.875f, 0.875f, 9.875f));
        var end = new Port(new Vector3D(0.125, 0.125, -0.125), new Vector3D(0, 0, -1), size);
        var piece = GridSnap.Fit(Level(18, 5), there.Turn * Quaternion.CreateFromAxisAngle(new Vector3(0, 1, 0), MathF.PI / 2), line, new[] { end }, up, there, box, new[] { east }, true);
        check("snap: a piece of conveyor jumps to a connector up the wall", piece.Docked && (end.On(piece.At).At - east.On(there).At).Length() < 1e-4);

        // A bigger building over an old one that has two of its three connectors docked.
        {
            Guid big = Guid.NewGuid();
            Port P(double x, double y, double z, double way, Guid of, bool free) => new(new Vector3D(x, y, z), new Vector3D(way, 0, 0), of, free);
            var stood = new Place(new Vector3D(500, 60, -20), Quaternion.CreateFromAxisAngle(new Vector3(0, 1, 0), 0.7f));
            var old = new[] { P(5, 1, 2, 1, size, false), P(5, 1, 4.5, 1, big, false), P(-5, 1, 0, -1, size, true) }.Select(p => p.On(stood)).ToArray();
            var wider = new[] { P(9, 3, 7, 1, size, true), P(9, 3, 9.5, 1, big, true), P(-9, 3, 0, -1, size, true) };
            var over = GridSnap.Over(stood.At, stood.Turn, wider, old);
            check("grow: docked connectors come to the same places", over is { Fit: 2, Docked: 2 } && (stood.Inverse.Point(over.At) - new Vector3D(-4, -2, -5)).Length() < 0.01);
            check("grow: nothing docked, stays where it is", GridSnap.Over(stood.At, stood.Turn, wider, old.Select(p => p with { Free = true }).ToArray()) is { Fit: 0, Docked: 0 } same && same.At == stood.At);
            check("grow: other connectors, stays where it is", GridSnap.Over(stood.At, stood.Turn, wider[2..], old) is { Fit: 0, Docked: 2 } none && none.At == stood.At);
        }
        check("snap: a pivot that sticks out", Math.Abs(GridSnap.Face(new Vector3D(0.125, 0.125, -0.39414), new Vector3D(0, 0, -1)).Z + 0.375) < 1e-9 && Math.Abs(GridSnap.Face(new Vector3D(0.125, 0.125, -0.14694), new Vector3D(0, 0, -1)).Z + 0.125) < 1e-9);
    }

    private static void Steam(Action<string, bool> check)
    {
        var full = SteamRules.Boil(100, 400, 0, 1);
        check("steam: 20 in a second, by the game's clock of ten millionths", new TimeSpan(JsonNode.Parse(BlockCopies.SteamRecipeText("""{"$Value":{}}"""))!["$Value"]!["TimeToConvert"]!.GetValue<int>()).TotalSeconds is var takes
            && Math.Abs(BlockCopies.SteamWater / takes - SteamRules.BoilerSteam) < 1e-9);
        check("steam: a boiler at full fire", full.Water == SteamRules.BoilerSteam && full.Coal == SteamRules.BoilerSteam / SteamRules.SteamPerCoal);
        check("steam: nothing without coal, water or room", SteamRules.Boil(0, 400, 0, 1) == (0, 0) && SteamRules.Boil(5, 0, 0, 1) == (0, 0) && SteamRules.Boil(5, 400, SteamRules.SteamStore, 1) == (0, 0));
        check("steam: the last bit of water", SteamRules.Boil(5, 3, 0, 1).Water == 3);
        check("steam: one boiler for five engines of 2 MW", BlockCopies.EnginePower == 2000 && Math.Abs(SteamRules.BoilerSteam - 5.0 * BlockCopies.EnginePower / BlockCopies.EnergyOfSteam) < 1e-9);
        check("steam: a tenth of the water comes back", Math.Abs(SteamRules.Returned(20, 12) - 0.8) < 1e-9 && SteamRules.Returned(12, 20) == 0);
    }

    private static void Files(Action<string, bool> check, string content)
    {
        var byFolder = new Dictionary<string, Dictionary<Guid, string>>();
        var folderOf = new Dictionary<Guid, string>();
        var kinds = new Dictionary<Guid, string>();
        var wanted = BlockCopies.All.Select(b => b.Kind).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(path);
            if (System.Text.RegularExpressions.Regex.Match(text, "\"Guid\": \"([^\"]*)\"") is not { Success: true } m || !Guid.TryParse(m.Groups[1].Value, out var id))
                continue;
            string folder = Path.GetDirectoryName(path)!;
            if (!byFolder.TryGetValue(folder, out var files))
                byFolder[folder] = files = new();
            files[id] = text;
            folderOf[id] = folder;
            if (wanted.Contains(id))
                kinds[id] = text;
        }
        string plates = File.ReadAllText(Path.Combine(content, "Components", "Simple", "SteelPlate", "ItemRecipeSmelterSteelPlate.def")), steel = BlockCopies.SteelRecipeText(plates), tubes = BlockCopies.TubeRecipeText(plates);
        check("steel: from iron and coal", steel.Contains(BlockCopies.SteelRecipe.ToString()) && steel.Contains(BlockCopies.IronOre.ToString()) && steel.Contains(BlockCopies.Coal.ToString()) && steel.Contains(BlockCopies.PlateItem.ToString())
            && !steel.Contains(BlockCopies.PlateRecipe.ToString()) && BlockCopies.TypeOf(steel) == BlockCopies.TypeOf(plates));
        // ItemRecipePostprocessor of the game: of all recipes with a single output, no two may make the same item.
        var single = Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories).Select(File.ReadAllText).Where(t => t.Contains("ItemRecipeDefinitionObjectBuilder")).Append(steel).Append(tubes).Append(BlockCopies.SteamRecipeText(plates))
            .Select(t => JsonNode.Parse(t)!["$Value"]!["Outputs"] as JsonArray).Where(o => o?.Count == 1).Select(o => o![0]!["Value"]!["Item"]!.GetValue<string>()).ToList();
        check($"steel: no second recipe with a single output ({single.Count} recipes)", single.Count > 30 && single.Distinct().Count() == single.Count);
        bool Makes(string recipe, Guid item, params (Guid Item, int Amount)[] of)
        {
            var value = JsonNode.Parse(recipe)!["$Value"]!;
            (Guid, int)[] Side(string side) => value[side]!.AsArray().Select(e => (new Guid(e!["Value"]!["Item"]!.GetValue<string>()), e["Value"]!["Amount"]!.GetValue<int>())).ToArray();
            return Side("Inputs").SequenceEqual(of) && Side("Outputs").SequenceEqual(new[] { (item, 1), (item, 0) }) && value["TimeToConvert"]!.GetValue<int>() == 2_000_000 // 0.2 s
                && value["Outputs"]!.AsArray().Select(o => o!["Key"]!.GetValue<string>()).Distinct().Count() == 2;
        }
        check("steel: one plate out of 35 iron and 10 coal in 0.2 s", Makes(steel, BlockCopies.PlateItem, (BlockCopies.IronOre, 35), (BlockCopies.Coal, 10)));
        check("tubes: one out of 4 iron and 2 coal in 0.2 s", Makes(tubes, BlockCopies.TubeItem, (BlockCopies.IronOre, 4), (BlockCopies.Coal, 2)) && tubes.Contains(BlockCopies.TubeRecipe.ToString()));
        string smelts = File.ReadAllText(Path.Combine(content, "Blocks", "Smelter", "250", "Smelter_ItemRecipesDefinition.def")), less = BlockCopies.SmelterWithoutSteel(smelts);
        int Recipes(string text) => JsonNode.Parse(text)!["$Value"]!["Recipes"]!.AsArray().Count;
        check($"smelter: neither plates nor tubes ({Recipes(less)} recipes left)", Recipes(less) == Recipes(smelts) - 2 && Recipes(less) > 0 && !less.Contains(BlockCopies.PlateRecipe.ToString()) && !less.Contains(BlockCopies.SmelterTubeRecipe.ToString()));
        var made = new HashSet<Guid>();
        foreach (var block in BlockCopies.All)
        {
            try
            {
                var copies = BlockCopies.Copy(block, byFolder[folderOf[block.Binding]]);
                check($"new blocks: {block.Name}: ids are new", copies.All(c => made.Add(c.To) && !folderOf.ContainsKey(c.To)));
                check($"new blocks: {block.Name}: nothing points back to the original", copies.All(c => !copies.Any(o => c.Text.Contains(o.From.ToString(), StringComparison.OrdinalIgnoreCase))));
                check($"new blocks: {block.Name}: the block itself is there", copies.Any(c => c.To == block.NewBinding));
                foreach (string text in block.Role == BlockRole.Furnace ? new[] { steel, tubes } : block.Role == BlockRole.Boiler ? new[] { BlockCopies.SteamRecipeText(plates) } : Array.Empty<string>())
                {
                    // What the game itself checks before it loads a world (ItemConverterRecipeValidator), from the game's own item files.
                    bool furnace = block.Role == BlockRole.Furnace;
                    string name = text == tubes ? "high furnace, tubes" : furnace ? "high furnace" : "boiler";
                    var recipe = JsonNode.Parse(text)!["$Value"]!;
                    (Guid Item, double Amount)[] Side(string side) => recipe[side]!.AsArray().Select(e => (new Guid(e!["Value"]!["Item"]!.GetValue<string>()), e["Value"]!["Amount"]!.GetValue<double>())).ToArray();
                    JsonNode Item(Guid id)
                    {
                        var known = OreDefinitions.Ores.Any(o => o.Item == id) ? OreDefinitions.IceItem : id == BlockCopies.Steam ? BlockCopies.PlateItem : id; // new ores are copies of ice, steam of plates
                        return Directory.EnumerateFiles(content, "*Item*.def", SearchOption.AllDirectories).Select(File.ReadAllText).Where(t => BlockCopies.TypeOf(t) == "ItemDefinition")
                            .Select(t => JsonNode.Parse(t)!["$Value"]!).First(v => v["Guid"]!.GetValue<string>() == known.ToString());
                    }
                    bool Fits(BlockRole role, string side)
                    {
                        var box = copies.Where(c => BlockCopies.Inventories.TryGetValue(c.To, out var r) && r == role).Select(c => JsonNode.Parse(c.Text)!["$Value"]!).Single();
                        return Side(side).All(i => box["WhitelistedTypes"]!.GetValue<string>() == Item(i.Item)["Type"]!.GetValue<string>() && box["WhitelistedItems"]!["Added"]!.AsArray().Any(a => a!.GetValue<string>() == i.Item.ToString()));
                    }
                    double Mass(string side) => Side(side).Sum(i => i.Amount * Item(i.Item)["MassPerUnit"]!.GetValue<double>());
                    check($"{name}: its containers take what the recipe needs and makes", furnace ? Fits(BlockRole.Furnace, "Inputs") && Fits(BlockRole.FurnaceOutput, "Outputs") : Fits(BlockRole.Boiler, "Inputs") && Fits(BlockRole.BoilerOutput, "Outputs"));
                    if (furnace)
                        check($"{name}: makes nothing out of nowhere ({Mass("Inputs")} kg in, {Mass("Outputs")} kg out)", Mass("Inputs") >= Mass("Outputs"));
                    else
                        check("boiler: as much steam as water, no electricity", recipe["Outputs"]![0]!["Value"]!["Amount"]!.GetValue<int>() == BlockCopies.SteamWater
                            && copies.Any(c => BlockCopies.TypeOf(c.Text) == "ItemConverterDefinition" && JsonNode.Parse(c.Text)!["$Value"]!["ConsumedResource"]!.GetValue<int>() == 0));
                }
                JsonNode Of(string type) => JsonNode.Parse(copies.First(c => BlockCopies.TypeOf(c.Text) == type).Text)!["$Value"]!;
                if (block.Role == BlockRole.Module)
                {
                    var openings = (Of("BlockModelComponentDefinition")["Dummies"] is JsonArray whole ? whole : Of("BlockModelComponentDefinition")["Dummies"]!["Changed"]!.AsArray()).Select(d => d!["Value"] as JsonObject).Where(v => v?["Type"]?.GetValue<string>() == "29d45e5b-2ddf-4ba5-9031-885260550947").ToArray();
                    var wet = openings.Select(o => o!["Scale"]!["X"]!.GetValue<double>()).Where(PipeNet.Liquid).OrderBy(w => w).ToArray();
                    check($"{block.Name}: one small and one large opening for liquids, {openings.Length - wet.Length} for solids", wet.SequenceEqual(new[] { 0.505, 1.515 }) && openings.Length - wet.Length >= 3 && openings.Select(o => o!["Name"]!.GetValue<string>()).Distinct().Count() == openings.Length);
                    var below = openings.Where(o => PipeNet.Liquid(o!["Scale"]!["X"]!.GetValue<double>())).Select(o => o!["Transform"]!["Transform"]!["Position"]!).ToArray();
                    check($"{block.Name}: they are apart", (below[0]["X"]!.GetValue<double>(), below[0]["Z"]!.GetValue<double>()) != (below[1]["X"]!.GetValue<double>(), below[1]["Z"]!.GetValue<double>()));
                    check($"{block.Name}: makes nothing", Of("ItemRecipesDefinition")["Recipes"]!.AsArray().Count == 0);
                }
                if (block.Role == BlockRole.Furnace)
                    check("high furnace: runs on electricity, not on hydrogen", copies.All(c => !c.Text.Contains("a0e12811-7f81-4735-aef4-b74ef0c2d395", StringComparison.OrdinalIgnoreCase)) && Of("ItemConverterDefinition")["ConsumedResource"]!.GetValue<int>() == BlockCopies.FurnacePower);
                if (block.Role is BlockRole.Container or BlockRole.Pump or BlockRole.Reactor)
                {
                    var dummies = Of("BlockModelComponentDefinition")["Dummies"]!;
                    var openings = (dummies as JsonArray ?? dummies["Changed"]!.AsArray()).Select(d => d!["Value"] as JsonObject).Where(v => v?["Type"]?.GetValue<string>() is "29d45e5b-2ddf-4ba5-9031-885260550947" or "e4203734-4c68-4490-a77e-7e299ad6839d")
                        .Select(v => (Name: v!["Name"]!.GetValue<string>(), Width: v["Scale"]!["X"]!.GetValue<double>(), At: v["Transform"]!["Transform"]!["Position"]!.ToJsonString())).ToArray();
                    var solid = openings.Where(o => !PipeNet.Liquid(o.Width)).ToArray();
                    if (block.Role == BlockRole.Reactor)
                        check($"{block.Name}: one opening for uranium, two for water", solid.Length == 1 && openings.Length == 3);
                    else if (block.Role == BlockRole.Pump)
                        check($"{block.Name}: only openings for liquids", solid.Length == 0 && openings.Length == 3);
                    else
                        check($"{block.Name}: blue conveyors fit every opening ({solid.Length} take yellow ones too)", solid.Length >= 2 && solid.All(s => openings.Any(o => PipeNet.Liquid(o.Width) && o.At == s.At && o.Name == s.Name + BlockCopies.LiquidTwin)));
                    check($"{block.Name}: every opening has a name and a key of its own", openings.Select(o => o.Name).Distinct().Count() == openings.Length
                        && (dummies is JsonArray || dummies["Keys"]!.AsArray().Select(k => k!.GetValue<string>()) is var keys && keys.Distinct().Count() == keys.Count()
                            && dummies["Changed"]!.AsArray().Where(c => c!["Kind"]!.GetValue<string>() == "Insert").Select(c => c!["Index"]!.GetValue<int>()).Distinct().Count() == dummies["Changed"]!.AsArray().Count(c => c!["Kind"]!.GetValue<string>() == "Insert")));
                }
                if (block.Role == BlockRole.Reactor)
                {
                    var box = Of("InventoryDefinition")["WhitelistedItems"]!["Added"]!.AsArray().Select(a => new Guid(a!.GetValue<string>())).ToArray();
                    var burner = Of("ItemToResourceConverterDefinition");
                    check($"{block.Name}: holds water, always needs fuel, makes what the rules say", box.Contains(BlockCopies.Water) && BlockCopies.Burners.Contains(burner["Guid"]!.GetValue<Guid>())
                        && burner["MaxResourceProduction"]!.GetValue<int>() == (block.Name == GridRules.BigReactor ? SteamRules.BigReactorPower : SteamRules.ReactorPower));
                }
                if (block.Role == BlockRole.Tank)
                    check($"{block.Name}: is not endless", copies.Where(c => BlockCopies.TypeOf(c.Text) == "ResourceContainerDefinition").All(c => !JsonNode.Parse(c.Text)!["$Value"]!["InfiniteSourceInCreative"]!.GetValue<bool>()));
                if (block.Role == BlockRole.Gas)
                {
                    var gas = Of("ItemToResourceConverterDefinition");
                    var rates = gas["ResourcesProduced"]!["Changed"]!.AsArray().Select(g => (g!["Key"]?.GetValue<string>() ?? "", Rate: g["Value"]!["ConversionRate"]!.GetValue<int>())).ToArray();
                    check($"O2/H2 generator: twice as much hydrogen as oxygen, burns ice ({string.Join(", ", rates)})", rates.Select(r => r.Rate).OrderBy(r => r).SequenceEqual(new[] { BlockCopies.HydrogenOfWater / 2, BlockCopies.HydrogenOfWater })
                        && gas["ItemConsumed"]!.GetValue<string>() == OreDefinitions.IceItem.ToString() && BlockCopies.Burners.Contains(gas["Guid"]!.GetValue<Guid>()));
                }
                var entry = JsonNode.Parse(BlockCopies.Kind(kinds[block.Kind], block))!["$Value"]!;
                check($"new blocks: {block.Name}: entry in the build menu", entry["Guid"]!.GetValue<string>() == block.NewKind.ToString() && entry["Name"]!.GetValue<string>() == block.Name);
            }
            catch (Exception ex) { check($"new blocks: {block.Name}: {ex.Message}", false); }
        }
        // The hand pump: the hand drill's folder and all below it.
        try
        {
            string drill = folderOf[ToolCopies.DrillBinding];
            var files = byFolder.Where(f => f.Key == drill || f.Key.StartsWith(drill + Path.DirectorySeparatorChar)).SelectMany(f => f.Value).ToDictionary(f => f.Key, f => f.Value);
            var pump = ToolCopies.Copy(files);
            check($"pump: ids are new ({pump.Count} files)", pump.Count > 10 && pump.All(c => made.Add(c.To) && !folderOf.ContainsKey(c.To)));
            check("pump: nothing points back to the drill", pump.All(c => !pump.Any(o => c.Text.Contains(o.From.ToString(), StringComparison.OrdinalIgnoreCase))));
            check("pump: tool, item and what lies on the ground are there", new[] { ToolCopies.PumpTool, ToolCopies.PumpItem, ToolCopies.Pumped(ToolCopies.DrillDropped), ToolCopies.Pumped(ToolCopies.DrillBinding) }.All(id => pump.Any(c => c.To == id)));
            check("pump: its item is called so", JsonNode.Parse(pump.Single(c => c.To == ToolCopies.PumpItem).Text)!["$Value"]!["DisplayName"]!.GetValue<string>() == ToolCopies.PumpName);
            check("pump: recipes and materials stay the drill's", pump.All(c => ToolCopies.Copied(c.Text)) && files.Values.Any(t => !ToolCopies.Copied(t)));
            string tools = ToolCopies.ExtendTools(File.ReadAllText(Path.Combine(content, "System", "Configurations", "ToolsConfiguration.def")));
            check("pump: the game knows which item it comes from", tools.Contains($"\"{ToolCopies.PumpTool}\":\"{ToolCopies.PumpItem}\""));
            string Vanilla(Guid id) => File.ReadAllText(Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories).First(f => File.ReadAllText(f).Contains($"\"Guid\": \"{id}\"")));
            check("pump: called Pump above the hotbar", pump.Where(c => BlockCopies.TypeOf(c.Text) == "ToolComponentDefinition").Select(c => JsonNode.Parse(c.Text)!["$Value"]!["DisplayName"]!.GetValue<string>()).SequenceEqual(new[] { "Pump" }));
            var (tileId, tileText) = ToolCopies.PumpTile(Vanilla(ToolCopies.DrillTile));
            check("pump: a hotbar tile of its own", tileId != ToolCopies.DrillTile && tileText.Contains(ToolCopies.PumpTool.ToString()) && !tileText.Contains(ToolCopies.DrillTool.ToString()) && tileText.Contains(ToolCopies.PumpName));
            string bag = ToolCopies.ExtendStartingBag(Vanilla(ToolCopies.StartingBody));
            check("start: rifle and pump in the bag with the welder", bag.Contains(ToolCopies.RifleItem.ToString()) && bag.Contains(ToolCopies.PumpItem.ToString()) && bag.Contains(ToolCopies.WelderItem.ToString()));
            string essential = ToolCopies.ExtendEssentials(Vanilla(ToolCopies.Essentials));
            check("start: rifle and pump are never lost", essential.Contains(ToolCopies.RifleItem.ToString()) && essential.Contains(ToolCopies.PumpItem.ToString()));
            check("pump: called Hand pump Mk1, its ids as ever", ToolCopies.PumpName == "Hand pump Mk1" && ToolCopies.PumpItem == BlockCopies.NewId(ToolCopies.DrillItem, "Pump"));
            var drops = JsonNode.Parse(BlockCopies.ExtendDrops(File.ReadAllText(Path.Combine(content, "System", "Configurations", "FloatingObjectPrefabsConfiguration.def"))))!;
            check("pump: it can lie on the ground", drops["$Value"]!["ItemPrefabs"]![ToolCopies.PumpItem.ToString()]!.GetValue<string>() == ToolCopies.Pumped(ToolCopies.DrillDropped).ToString());
        }
        catch (Exception ex) { check($"pump: {ex.Message}", false); }
        // The measures conveyor lines are laid with.
        foreach (var (file, places) in new[]
        {
            ("ConveyorStraight/250", new[] { -1.125, 1.375 }), ("ConveyorStraight/50", new[] { -0.125, 0.375 }), ("ConveyorShort/150", new[] { -0.125, 0.375 }), ("ConveyorSlice/150", new[] { -0.125, 0.125 }),
            ("ConveyorSlice/50", new[] { -0.125, 0.125 }), ("ConveyorCurve/200", new[] { -0.875, 0.375 }), ("ConveyorCurve/50", new[] { -0.125, 0.125 }),
        })
        {
            string model = Directory.GetFiles(Path.Combine(content, "Blocks", "Conveyors", file), "*BlockModel*.def").Select(File.ReadAllText).First();
            var found = System.Text.RegularExpressions.Regex.Matches(model, "\"Name\": \"Conveyor[^\"]*\"[\\s\\S]*?\"Z\": ([-0-9.]+)").Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            check($"line: measures of {file}", found.Length == 2 && places.All(p => found.Any(f => Math.Abs(f - p) < 0.03)));
        }
    }
}
