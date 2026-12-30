using Keen.VRage.Library.Mathematics;
// Checks the category rules without the game: dotnet run --project tests\RulesTests
using SE2CombatEngineers;

var rules = new RuleSettings();
int failed = 0, run = 0;

BlockTally B(string name, int n = 1, float size = 2.5f) => new(name, size, n);
BlockTally[] Base(params BlockTally[] more) => [B("Bed"), B("Toilet"), B("Shower"), B("CargoContainer"), B("Connector"), .. more];
BlockTally[] Home(params BlockTally[] more) => Base([B("Power connector"), .. more]);
BlockTally[] Wet(params BlockTally[] more) => Home([B("Liquid connector"), B("Liquid container"), .. more]);
BlockTally[] Tower(params BlockTally[] more) => [B("CargoContainer"), B("Connector"), B("Liquid container"), B("Liquid connector"), B("Power connector"), .. more];

void Check(string expected, bool building, float kg, params BlockTally[] blocks) => Linked(expected, building, kg, null, blocks);
void Linked(string expected, bool building, float kg, Links? links, params BlockTally[] blocks)
{
    run++;
    string got = GridRules.Classify(blocks, kg, building, rules, 0, links).Title;
    if (got == expected) return;
    failed++;
    Console.WriteLine($"FAIL expected '{expected}' got '{got}'");
}

// Buildings
BlockTally[] Center(int beds, params BlockTally[] more) => Wet([B("Bed", beds - 1), B("Cloning machine"), B("Big cloning machine", beds >= 25 ? 1 : 0), .. more]);
Check("Outpost", true, 0, Center(2));
Check("Unfinished: outpost", true, 0, Center(1));
Check("Unfinished: outpost", true, 200_000, Center(2));
Check("Armoured defensive outpost", true, 90_000, Center(2, B("ArmorSlopeHeavy"), B("WeaponInteriorTurret")));
Check("Unfinished: outpost", true, 0, Home());
Check("Unfinished: outpost", true, 0, Wet(B("Bed")));
Check("Unfinished: outpost", true, 0, Center(2, B("Refinery")));
Check("Light boiler house", true, 0, Wet(B("Boiler"), B("Liquid connector")));
Check("Light battery bank", true, 0, Home(B("PowerBattery", 4)));
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("PowerBattery")));
True("power: barracks need a power connector", !GridRules.Classify(Base([B("Locker"), B("Kitchen"), B("CoffeeMaker")]), 0, true, rules).Complete && GridRules.Classify(Base([B("Locker"), B("Kitchen"), B("CoffeeMaker"), B("Power connector")]), 0, true, rules).Complete);
Check("Unfinished: light boiler house", true, 0, Wet(B("Boiler")));
Check("Unfinished: light boiler house", true, 0, Home(B("Boiler")));
Check("Light steam power plant", true, 0, Base(B("Steam engine"), B("Liquid connector"), B("Liquid container"), B("Power connector")));
Check("Unfinished: light steam power plant", true, 0, Base(B("Steam engine"), B("Liquid connector"), B("Liquid container")));
Check("Light steam power plant", true, 0, B("Bed"), B("Toilet"), B("Shower"), B("Steam engine"), B("Liquid connector"), B("Liquid container"), B("Power connector"));
Check("Unfinished: light steam power plant", true, 0, B("Bed"), B("Toilet"), B("Shower"), B("Steam engine"), B("Boiler"), B("Liquid connector"), B("Liquid container"), B("Power connector"));
Check("Light power pole", true, 0, B("Power connector"), B("CableStraight250", 4), B("ArmorCubeLight", 20));
BlockTally[] Relay(params BlockTally[] more) => [B("Power connector"), B("Bed", 2), B("Toilet"), B("Shower"), .. more];
Check("Light redirecting station", true, 0, Relay(B("Liquid connector", 4)));
Check("Light redirecting station", true, 0, Relay(B("Connector", 4), B("Liquid connector", 1)));
foreach (var few in new[] { Relay(B("Connector", 3)), Relay(B("Liquid connector", 3)), Relay(B("Connector", 3), B("Liquid connector", 3)), [B("Power connector"), B("Connector", 2), B("Liquid connector", 2)] })
    True("three of a kind make no redirecting station", !GridRules.Classify(few, 0, true, rules).Complete);
Check("Unfinished: light redirecting station", true, 0, B("Power connector"), B("Connector", 2), B("Liquid connector", 2));
Check("Light redirecting station", true, 0, Relay(B("Connector", 4)));
Check("Light redirecting station", true, 0, Relay(B("Connector", 4), B("CargoContainer"))); // containers don't make it a storage
Check("Light redirecting station", true, 0, Relay(B("Liquid connector", 4), B("Liquid container")));
Check("Unfinished: light redirecting station", true, 0, B("Power connector"), B("Connector", 4), B("CargoContainer"));
Check("Unfinished: light redirecting station", true, 0, B("Power connector"), B("Connector", 4), B("Bed"), B("Toilet"), B("Shower"));
True("a redirecting station takes 2 people and tells its connectors apart", GridRules.Classify(Relay(B("Connector", 4), B("Liquid connector", 5)), 0, true, rules) is var relay && relay.Workers == 2
    && new[] { ("Cargo connector", 4), ("Liquid connector", 5) }.All(c => relay.Reasons.Any(l => l.State == LineState.Counts && l.Block == c.Item1 && l.Count == c.Item2))
    && !relay.Reasons.Any(l => l.State is LineState.Wrong or LineState.Missing));
Check("Unfinished building", true, 0, B("CableStraight250", 4), B("ArmorCubeLight", 20));
// Containers and conveyors
Linked("Light smelter", true, 0, new Links(true, true), Home(B("Smelter")));
Linked("Unfinished: light smelter", true, 0, new Links(false, true), Home(B("Smelter")));
Linked("Light smelter", true, 0, new Links(true, false), Home(B("Smelter")));
Linked("Unfinished: light boiler house", true, 0, new Links(true, false), Wet(B("Boiler")));
Check("Unfinished: light smelter", true, 0, B("Bed"), B("Toilet"), B("Shower"), B("Connector"), B("PowerBattery"), B("Power connector"), B("Smelter"));
// One purpose only
Check("Unfinished: light smelter", true, 0, Wet(B("Smelter"), B("Boiler")));
Check("Unfinished: light garage", true, 0, Wet(B("Garage module"), B("ToolWelder"), B("ToolDrill"), B("OreDetector")));
Check("Unfinished: light steam power plant", true, 0, Wet(B("Steam engine"), B("Boiler")));
Check("Light spacecraft", false, 5_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterHydro", 4), B("WheelSuspension", 4), B("Boiler"), B("Refinery"));
True("purpose: says what is wrong", GridRules.Classify(Home(B("Smelter"), B("Boiler")), 0, true, rules).Reasons.Any(r => r is { State: LineState.Wrong, Block: "Boiler" } && r.Role.Contains("smelter")));
True("stage: a centre is called what it has grown to", GridRules.Classify(Center(2), 0, true, rules, 2).Title == "Town" && GridRules.Classify(Center(60), 0, true, rules, 2).Title == "Mega-city" && GridRules.People(Center(2)) == 2);
True("satisfied lines are only the name", GridRules.Classify(Center(2), 0, true, rules).Reasons.Where(r => r.State == LineState.Counts && !r.Block.StartsWith("Weight")).All(r => r.Role == ""));
True("aim: says what is missing for a smelter", GridRules.Aim([B("Bed")], 0, rules, "Smelter", null, null) is { Complete: false } aimed && aimed.Title.Contains("smelter") && aimed.Reasons.Any(r => r is { State: LineState.Missing, Block: "Shower" }));
True("aim: every target works, also on nothing", GridRules.Targets.SelectMany(t => t.Targets).All(t => !GridRules.Aim([], 0, rules, t, null, null).Complete));
foreach (var (aimAt, its) in new[] { ("Fabricator", "Fabricator"), ("Battery bank", "Battery"), ("High furnace", "High furnace"), ("Refinery", "Refinery"), ("Assembler", "Assembler") })
    True($"aim: {aimAt} does not say its own block is wrong, nor what it has not got", GridRules.Aim([B(its is "Battery" ? "PowerBattery" : its)], 0, rules, aimAt, null, null).Reasons.All(r => r.State != LineState.Wrong));
True("aim: the weight", GridRules.Aim(Home(B("Smelter")), 30_000, rules, "Smelter", "light", null).Complete && !GridRules.Aim(Home(B("Smelter")), 50_000, rules, "Smelter", "light", null).Complete);
Check("Conveyor", true, 0, B("ConveyorStraight", 8), B("Connector", 2));
Check("Liquid conveyor", true, 0, B("Liquid conveyor straight", 8), B("Liquid connector", 2));
Check("Village", true, 0, Center(4));
Check("City", true, 0, Center(25));
Check("Unfinished: city", true, 0, Wet(B("Bed", 24), B("Cloning machine")));
Check("Mega-city", true, 0, Center(60));
Check("Unfinished building", true, 0, B("Table"), B("Toilet"));
BlockTally[] Dug(params BlockTally[] more) => Base([B("Liquid container"), B("Liquid connector"), .. more]);
BlockTally[] Pumps(params BlockTally[] more) => [B("Bed"), B("Toilet"), B("Shower"), B("Power connector"), B("Liquid container"), B("Liquid connector"), B("OreDetector"), .. more];
Check("Light manual mining station", true, 0, Dug(B("OreDetector", 1, 5)));
foreach (string without in new[] { "CargoContainer", "Connector", "Liquid container", "Liquid connector" })
    Check("Unfinished: light manual mining station", true, 0, Dug(B("OreDetector")).Where(b => b.Name != without).ToArray());
Linked("Light manual mining station", true, 0, new Links(true, true), Dug(B("OreDetector")));
Linked("Unfinished: light manual mining station", true, 0, new Links(true, false), Dug(B("OreDetector")));
Linked("Unfinished: light manual mining station", true, 0, new Links(false, true), Dug(B("OreDetector")));
True("mining by hand takes one", GridRules.Classify(Dug(B("OreDetector")), 0, true, rules).Workers == 1 && GridRules.Classify(Home(B("OreDetector"), B("ToolDrill")), 0, true, rules).Workers == rules.AutoMiningPeople);
Check("Unfinished: light auto mining station", true, 0, Home(B("ToolDrill")));
Check("Unfinished: light auto mining station", true, 0, Base(B("OreDetector"), B("ToolDrill")));
Check("Light auto mining station", true, 0, Home(B("OreDetector"), B("ToolDrill")));
Check("Light hyper mining station", true, 0, Home(B("OreDetector"), B("ToolDrill", 4)));
Check("Light auto pumping station", true, 0, Pumps(B("Pump")));
Check("Unfinished: light auto pumping station", true, 0, Home(B("OreDetector"), B("Pump")));
Linked("Unfinished: light auto pumping station", true, 0, new Links(true, true, Dig: false), Pumps(B("Pump")));
Linked("Unfinished: light boiler house", true, 0, new Links(true, true, Boil: false), Wet(B("Boiler"), B("Liquid connector")));
Check("Unfinished: light auto mining station", true, 0, B("ToolDrill"), B("Bed"));
// Storage: a storage manager with containers and connectors of both kinds. Somebody lives in every building
BlockTally[] Lived(params BlockTally[] more) => [B("Bed"), B("Toilet"), B("Shower"), .. more];
BlockTally[] Keep(params BlockTally[] more) => Lived([B("Storage manager"), .. Tower(more)]);
Check("Light storage", true, 0, Keep());
Check("Unfinished: light storage", true, 0, Tower());
Check("Unfinished: light storage", true, 0, B("CargoContainer"), B("Connector"), B("Power connector"));
Check("Unfinished: light storage", true, 0, B("Storage manager"), B("CargoContainer"), B("Connector"), B("Power connector"));
foreach (string without in new[] { "Bed", "Toilet", "Shower" })
    Check("Unfinished: light storage", true, 0, Keep().Where(b => b.Name != without).ToArray());
Check("Light defensive storage", true, 0, Keep(B("WeaponInteriorTurret")));
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("Storage manager")));
Linked("Light storage", true, 0, new Links(true, true), Keep());
Linked("Unfinished: light storage", true, 0, new Links(true, true, Dry: false), Keep());
Linked("Unfinished: light storage", true, 0, new Links(true, true, Wet: false), Keep());
Linked("Outpost", true, 0, new Links(true, true), Center(2));
Linked("Unfinished: outpost", true, 0, new Links(true, true, Dry: false), Center(2));
Linked("Unfinished: mega-city", true, 0, new Links(true, true, Wet: false), Center(60));
Check("Unfinished: light storage", true, 0, B("Liquid container"), B("Connector"), B("Power connector"));
Check("Unfinished: light storage", true, 0, B("CargoContainer"), B("Connector"));
Linked("Unfinished: light storage", true, 0, new Links(false, false), B("CargoContainer"), B("Connector"), B("Power connector"));
True("storage and pumps and conveyors are logistics", new BlockTally[][] { Keep(), Relay(B("Connector", 4)), [B("ConveyorStraight", 8)] }
    .All(b => DesignGroups.Of(GridRules.Classify(b, 0, true, rules)) == DesignGroups.Logistics));
Check("Light smelter", true, 0, Home(B("Smelter")));
Check("Light fabricator", true, 0, Home(B("Fabricator")));
Check("Light fabricator", true, 0, Home(B("Fabricator", 2)));
foreach (var (its, people) in new[] { ("Boiler", 2), ("Steam engine", 2), ("High furnace", 2), ("Assembler", 3), ("Fabricator", 4), ("Smelter", 2), ("O2/H2 generator", 2), ("Refinery", 5), ("Gearforge", 3) })
    True($"crew: {its} {people}", GridRules.Classify(Wet(B(its)), 0, true, rules) is var manned && manned.Workers == people && (people == 0 || manned.Reasons.Any(r => r.Role == $"takes {people} people")));
// Connectors: three of a kind, one in a population centre, any number in a redirecting station
Check("Light smelter", true, 0, Home(B("Smelter"), B("Connector", 2)));
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("Connector", 3)));
Check("Unfinished: light storage", true, 0, Keep(B("Liquid connector", 3)));
Check("Light redirecting station", true, 0, Relay(B("Connector", 9), B("Liquid connector", 9)));
Check("Unfinished: outpost", true, 0, Center(2, B("Connector")));
Check("Unfinished: village", true, 0, Center(4, B("Liquid connector")));
// Oxygen and hydrogen
Check("Light O2/H2 generator", true, 0, Wet(B("O2/H2 generator")));
Check("Unfinished: light O2/H2 generator", true, 0, Home(B("O2/H2 generator")));
Linked("Unfinished: light O2/H2 generator", true, 0, new Links(true, true, Wet: false), Wet(B("O2/H2 generator")));
Linked("Unfinished: light O2/H2 generator", true, 0, new Links(true, true, Dry: false), Wet(B("O2/H2 generator")));
Check("Unfinished: light smelter", true, 0, Wet(B("Smelter"), B("O2/H2 generator")));
Check("Unfinished: light smelter", true, 0, Wet(B("Smelter"), B("O2H2Generator")));
Check("Unfinished: light smelter", true, 0, Wet(B("Smelter"), B("H2 storage tank")));
BlockTally[] Gases(params BlockTally[] more) => [B("O2 storage tank"), B("H2 storage tank", 2), B("Liquid connector"), B("Power connector"), .. more];
Check("Light O2/H2 storage", true, 0, Lived(Gases()));
Check("Unfinished: light O2/H2 storage", true, 0, Gases());
foreach (string without in new[] { "O2 storage tank", "H2 storage tank", "Liquid connector", "Power connector" })
    Check("Unfinished: light O2/H2 storage", true, 0, Lived(Gases()).Where(b => b.Name != without).ToArray());
foreach (string ship in new[] { "TankOxygen", "TankHydrogen" })
    Check("Unfinished: light O2/H2 storage", true, 0, Lived(Gases(B(ship))));
Linked("Unfinished: light O2/H2 storage", true, 0, new Links(true, true, Gas: false), Lived(Gases()));
True("aim: O2/H2 storage", GridRules.Aim(Lived(Gases()), 0, rules, "O2/H2 storage", null, null).Complete);
Check("Light spacecraft", false, 5_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterHydro", 4), B("TankHydrogen"), B("O2H2Generator"));
True("cables: four at a pole, one elsewhere", GridRules.Cables("Light power pole", rules) == 4 && GridRules.Cables("Unfinished: light power pole", rules) == 4 && GridRules.Cables("Light smelter", rules) == 1);
Check("Light assembler", true, 0, Home(B("Assembler")));
Check("Light refinery", true, 0, Home(B("Refinery")));
// Machines have to be joined to the containers, also when others are
foreach (var (block, title) in new[] { ("Refinery", "refinery"), ("Smelter", "smelter"), ("High furnace", "high furnace"), ("Fabricator", "fabricator"), ("Gearforge", "armory") })
{
    Linked($"Unfinished: light {title}", true, 0, new Links(true, true, Loose: block), Home(B(block)));
    Linked($"Light {title}", true, 0, new Links(true, true), Home(B(block)));
}
// Power from the sun and the wind
Check("Light solar power plant", true, 0, Home(B("PowerSolarPanels", 2, 10)));
Check("Light wind power plant", true, 0, Home(B("WindTurbineName", 1, 7.5f)));
foreach (string without in new[] { "Bed", "Toilet", "Shower", "CargoContainer", "Connector", "Power connector" })
{
    Check("Unfinished: light solar power plant", true, 0, Home(B("PowerSolarPanels", 2, 10)).Where(b => b.Name != without).ToArray());
    Check("Unfinished: light wind power plant", true, 0, Home(B("WindTurbineName", 1, 7.5f)).Where(b => b.Name != without).ToArray());
}
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("PowerSolarPanels", 1, 5)));
// Radar: the only building with the large antenna
BlockTally[] Dish(float metres, int beds = 4) => [B("Antenna", 1, metres), B("Bed", beds), B("Toilet"), B("Shower"), B("Power connector")];
Check("Light radar", true, 0, Dish(12.5f));
Check("Unfinished: light radar", true, 0, Dish(12.5f, 3));
Check("Unfinished: light radar", true, 0, Dish(12.5f).Where(b => b.Name != "Power connector").ToArray());
Check("Light smelter", true, 0, Home(B("Smelter"), B("Antenna", 1, 1.5f)));
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("Antenna", 1, 12.5f)));
True("radar: takes 4 people and has its own tab", GridRules.Classify(Dish(12.5f), 0, true, rules) is { Workers: 4 } dish && DesignGroups.Of(dish) == DesignGroups.Radars && DesignGroups.Order.Contains(DesignGroups.Radars));
Check("Light radar spacecraft", false, 5_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterHydro", 4), B("Antenna", 1, 12.5f));
Check("Light spacecraft", false, 5_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterHydro", 4), B("Antenna", 1, 1.5f));
// Research
BlockTally[] Study(int racks = 2, int laptops = 2, int beds = 4) => [B("Research module"), B("TubeRack50", racks, 0.5f), B("Laptop50", laptops, 0.5f), B("Bed", beds), B("Toilet"), B("Shower"), B("CargoContainer"), B("Connector"), B("Liquid container"), B("Liquid connector"), B("Power connector")];
Check("Light research", true, 0, Study());
Check("Unfinished: light research", true, 0, Study(racks: 1));
Check("Unfinished: light research", true, 0, Study(laptops: 1));
Check("Unfinished: light research", true, 0, Study(beds: 3));
Linked("Unfinished: light research", true, 0, new Links(true, true, Wet: false), Study());
Linked("Unfinished: light research", true, 0, new Links(true, true, Dry: false), Study());
Check("Unfinished: light research", true, 0, Study().Where(b => b.Name != "Liquid connector").ToArray());
True("research: takes 4 people and shows topics", GridRules.Classify(Study(), 0, true, rules) is { Workers: 4 } study && DesignGroups.Of(study) == DesignGroups.Research && DesignGroups.MadeIn(study) == DesignGroups.Topics);
Check("Light armory", true, 0, Home(B("Gearforge")));
Check("Light defensive armory", true, 0, Home(B("Gearforge"), B("WeaponInteriorTurret")));
Check("Unfinished: light armory", true, 0, B("Gearforge"), B("Bed"));
Check("Unfinished: light assembler", true, 0, Home(B("Assembler"), B("Gearforge")));
// A turret: a building with nothing else. It is never called armed
BlockTally[] Guard(params BlockTally[] more) => Lived(Tower(more));
Check("Light autocannon turret", true, 0, Guard(B("WeaponInteriorTurret")));
Check("Unfinished: light autocannon turret", true, 0, Tower(B("WeaponInteriorTurret")));
Check("Light autocannon, gatling and rocket turret", true, 0, Guard(B("WeaponInteriorTurret"), B("WeaponGatlingTurret"), B("WeaponRocketTurret")));
Check("Medium autocannon and gatling turret", true, 50_000, Guard(B("WeaponGatlingTurret", 2), B("WeaponInteriorTurret")));
Check("Heavy armoured rocket turret", true, 200_000, Guard(B("WeaponRocketTurret"), B("ArmorCubeHeavy", 9)));
Check("Unfinished: light autocannon turret", true, 0, B("WeaponInteriorTurret"));
Check("Unfinished: light autocannon turret", true, 0, B("WeaponInteriorTurret"), B("CargoContainer"), B("Connector"), B("Power connector"));
Check("Unfinished: light autocannon turret", true, 0, B("WeaponInteriorTurret"), B("CargoContainer"), B("Connector"), B("Liquid container"), B("Liquid connector"));
Check("Light defensive manual mining station", true, 0, Dug(B("OreDetector"), B("WeaponInteriorTurret")));
Linked("Light autocannon turret", true, 0, new Links(true, true), Guard(B("WeaponInteriorTurret")));
Linked("Unfinished: light autocannon turret", true, 0, new Links(false, true), Guard(B("WeaponInteriorTurret")));
Linked("Unfinished: light autocannon turret", true, 0, new Links(true, false), Guard(B("WeaponInteriorTurret")));
var tower = GridRules.Classify(Guard(B("WeaponInteriorTurret")), 0, true, rules);
True("turret: takes people, is no mine and has its own tab", tower.Workers == rules.TurretPeople && tower.Workers > 0 && !GridRules.ByHand(tower) && DesignGroups.Of(tower) == DesignGroups.Turrets && DesignGroups.Order.Contains(DesignGroups.Turrets));
True("a manual mine is worked by hand, one with a drill is not", GridRules.ByHand(GridRules.Classify(Dug(B("OreDetector")), 0, true, rules)) && !GridRules.ByHand(GridRules.Classify(Home(B("OreDetector"), B("ToolDrill")), 0, true, rules)));
True("aim: a turret says a boiler is wrong", GridRules.Aim(Tower(B("WeaponInteriorTurret"), B("Boiler")), 0, rules, "Turret", null, null).Reasons.Any(r => r is { State: LineState.Wrong, Block: "Boiler" }));
{
    // Repairs are paid in whole pieces, the rest is kept for the next one
    Guid steel = Guid.NewGuid(), motor = Guid.NewGuid();
    var (due, rest) = Costs.Due(new Dictionary<Guid, double>(), [(steel, 3), (motor, 1)], 0.5);
    True("repair: whole pieces now", due.Count == 1 && due[steel] == 1 && Math.Abs(rest[steel] - 0.5) < 1e-9 && Math.Abs(rest[motor] - 0.5) < 1e-9);
    (due, rest) = Costs.Due(rest, [(steel, 1), (motor, 1)], 0.5);
    True("repair: the rest is not forgotten", due[steel] == 1 && due[motor] == 1 && rest.Values.All(r => r < 1e-6));
    True("repair: free when buildings are", Costs.Due(rest, [(steel, 100)], 0).Due.Count == 0);
}
Check("Light high furnace", true, 0, Home(B("High furnace")));
Check("Unfinished: light high furnace", true, 0, Home(B("High furnace"), B("Refinery")));
Check("Unfinished: light refinery", true, 0, Home(B("Refinery"), B("Smelter")));
Check("Unfinished: medium smelter", true, 50_000, B("Smelter"));
Check("Light barracks", true, 0, Home(B("Locker"), B("Kitchen"), B("CoffeeMaker50", 1, 0.5f)));
Check("Unfinished: light barracks", true, 0, Home(B("Locker"), B("Kitchen")));
Check("Light garage", true, 0, Wet(B("Garage module"), B("ToolWelder")));
Check("Light fabricator", true, 0, Home(B("Fabricator", 3)));
Check("Light hangar", true, 0, Wet(B("Hangar module"), B("ToolWelder")));
Check("Light spaceport", true, 0, Wet(B("Spacecraft module"), B("ToolWelder")));
foreach (var (module, its, more) in new[] { ("Garage module", "garage", new[] { B("ToolWelder") }), ("Hangar module", "hangar", new[] { B("ToolWelder") }),
    ("Spacecraft module", "spaceport", new[] { B("ToolWelder") }), ("Space dock module", "space dock", new[] { B("ToolWelder"), B("GravityGenerator") }) })
{
    Check($"Light {its}", true, 0, Wet([B(module), .. more]));
    Check($"Unfinished: light {its}", true, 0, Home([B(module), .. more]));
    Check($"Unfinished: light {its}", true, 0, Wet(B(module)));
    foreach (string machine in new[] { "Smelter", "Assembler", "Refinery", "Fabricator", "Gearforge", "High furnace" })
        True($"{its}: no {machine} in it", GridRules.Classify(Wet([B(module), B(machine), .. more]), 0, true, rules) is { Complete: false } mixed && mixed.Title == $"Unfinished: light {its}" && mixed.Reasons.Any(l => l.State == LineState.Wrong && l.Block == machine));
    Linked($"Unfinished: light {its}", true, 0, new Links(true, true, Dry: false), Wet([B(module), .. more]));
    Linked($"Unfinished: light {its}", true, 0, new Links(true, true, Wet: false), Wet([B(module), .. more]));
    True($"module: {module} says what is missing, and belongs nowhere else", GridRules.Aim(Wet(more), 0, rules, char.ToUpper(its[0]) + its[1..], null, null).Reasons.Any(l => l.State == LineState.Missing && l.Block == ModeTexts.Name(module))
        && GridRules.Classify(Home(B("Locker"), B(module)), 0, true, rules).Group == GridRules.Classify(Wet([B(module), .. more]), 0, true, rules).Group
        && GridRules.Classify(Wet(B("Garage module"), B("Hangar module")), 0, true, rules).Reasons.Any(l => l.State == LineState.Wrong && l.Block == "Garage module"));
}
// Reactors only stand in buildings of their own, and those are new blocks.
Check("Unfinished: light hangar", true, 0, Wet(B("Hangar module"), B("ToolWelder"), B("PowerReactor", 1, 2.5f)));
Check("Unfinished: light hangar", true, 0, Wet(B("Hangar module"), B("ToolWelder"), B("Container reactor", 1, 2.5f)));
Check("Unfinished: light smelter", true, 0, Home(B("Smelter"), B("Big reactor", 1, 7.5f)));
BlockTally[] Uranium(string reactor, int beds) => [B(reactor), B("Bed", beds), B("Toilet"), B("Shower"), B("CargoContainer"), B("Connector"), B("Liquid container"), B("Liquid connector"), B("Power connector")];
foreach (var (reactor, people) in new[] { ("Container reactor", 5), ("Big reactor", 10) })
{
    string called = "light " + char.ToLowerInvariant(reactor[0]) + reactor[1..];
    Check(char.ToUpperInvariant(called[0]) + called[1..], true, 0, Uranium(reactor, people));
    Check("Unfinished: " + called, true, 0, Uranium(reactor, people - 1));
    foreach (string without in new[] { "Toilet", "Shower", "CargoContainer", "Connector", "Liquid container", "Liquid connector", "Power connector" })
        Check("Unfinished: " + called, true, 0, Uranium(reactor, people).Where(b => b.Name != without).ToArray());
    Linked("Unfinished: " + called, true, 0, new Links(true, true, Dry: false), Uranium(reactor, people));
    Linked("Unfinished: " + called, true, 0, new Links(true, true, Wet: false), Uranium(reactor, people));
    var plant = GridRules.Classify(Uranium(reactor, people), 0, true, rules);
    True($"{reactor}: takes {people} people and stands with the power plants", plant.Workers == people && plant.Group == "Power" && GridRules.Aim(Uranium(reactor, people), 0, rules, reactor, null, null).Complete);
}
Check("Unfinished: light big reactor", true, 0, Uranium("Big reactor", 10).Append(B("Container reactor")).ToArray());

// Units
Check("Light vehicle", false, 5_000, B("PowerBattery"), B("WheelSuspension", 4));
Check("Medium armed vehicle", false, 50_000, B("PowerBattery"), B("WheelSuspension", 4), B("WeaponInteriorTurret"));
Check("Heavy attack aircraft", false, 200_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterAtmo", 4), B("WeaponGatlingTurret"), B("WeaponInteriorTurret"));
Check("Colossal vehicle", false, 2_000_000, B("PowerBattery"), B("WheelSuspension", 4));
Check("Light vehicle", false, 49_999, B("PowerBattery"), B("WheelSuspension", 4));
Check("Heavy vehicle", false, 499_999, B("PowerBattery"), B("WheelSuspension", 4));
Check("Light attack vehicle", false, 20_000, B("PowerBattery"), B("WheelSuspension", 4), B("WeaponGatlingCannon", 2));
Check("Light attack transport vehicle", false, 20_000, B("PowerBattery"), B("WheelSuspension", 4), B("WeaponRocketLauncherBlock"), B("Seat", 6), B("WeaponInteriorTurret"));
Check("Giant attack ion craft", false, 900_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterIon", 4), B("ThrusterAtmo", 4), B("WeaponRocketTurret"));
Check("Light mining vehicle", false, 9_000, B("PowerBattery"), B("WheelSuspension", 4), B("ToolDrill"));
Check("Light aircraft", false, 9_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterAtmo", 4), B("CargoContainer"));
Check("Light transport aircraft", false, 9_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterAtmo", 4), B("CargoContainer", 2));
Check("Light transport vehicle", false, 9_000, B("PowerBattery"), B("WheelSuspension", 4), B("CargoContainer", 1, 7.5f));
Check("Light vehicle", false, 9_000, B("PowerBattery"), B("WheelSuspension", 4), B("CargoContainer", 9, 1.5f));
Check("Light armed transport vehicle", false, 9_000, B("PowerBattery"), B("WheelSuspension", 4), B("Seat", 6, 1.5f), B("WeaponInteriorTurret"));
Check("Heavy armoured armed welding vehicle", false, 200_000, B("PowerBattery"), B("WheelSuspension", 4), B("ToolWelder"), B("ArmorSlopeHeavy"), B("WeaponInteriorTurret"));
Check("Light grinding aircraft", false, 9_000, B("PowerReactor"), B("Gyroscope"), B("ThrusterAtmo", 4), B("ToolGrinder"), B("CargoContainer", 5));
Check("Unfinished: light vehicle", false, 5_000, B("WheelSuspension", 4));
Check("Unfinished unit", false, 9_000, B("CargoContainer"));

Check("Heavy armoured attack spacecraft", false, 200_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterHydro", 4), B("ArmorCubeHeavy", 30), B("WeaponGatlingTurret"));
Check("Light aircraft", false, 5_000, B("PowerBattery"), B("Gyroscope"), B("ThrusterAtmo", 4), B("ArmorCubeLight", 30));
Check("Light armoured garage", true, 0, Wet(B("Garage module"), B("ArmorSlopeHeavy"), B("ToolWelder")));
Check("Unfinished: light aircraft", false, 5_000, B("PowerBattery"), B("ThrusterAtmo", 4));
Check("Unfinished: light armoured barracks", true, 0, B("Locker"), B("ArmorSlopeHeavy"));
Check("Medium armoured mining vehicle", false, 50_000, B("PowerBattery"), B("WheelSuspension", 4), B("ArmorSlab25Heavy", 2), B("ToolDrill"));

True("tabs: living", new[] { "Bed", "Toilet", "Shower", "Table" }.All(b => BlockTabs.Of(b, "DecorCategoryName", "Decor") == BlockTabs.Living) && BlockTabs.Of("DoorNarrow", "EntrancesCategoryName", "Entrances") == BlockTabs.Living);
True("tabs: antenna with the cockpits", BlockTabs.Of("Antenna", "CommunicationCategoryName", "Communication") == BlockTabs.Of("Cockpit", "ControlCategoryName", "Control"));
True("tabs: others stay", BlockTabs.Of("CableBend50", "DecorCategoryName", "Decor") == "Decor" && BlockTabs.Rank("Bed") < BlockTabs.Rank("DoorNarrow"));

// Reasons: the missing block is named, and the drill explains itself.
void True(string what, bool ok) { run++; if (!ok) { failed++; Console.WriteLine("FAIL " + what); } }
var half = GridRules.Classify([B("ToolDrill"), B("Bed"), B("Toilet")], 0, true, rules);
True("missing shower listed", half.Reasons.Any(r => r.State == LineState.Missing && r.Block == "Shower"));
True("drill reason", half.Reasons.Any(r => r.State == LineState.Counts && r.Block == "Drill"));
True("not complete", !half.Complete);
True("settings round trip", RuleSettings.Parse(rules.ToJson()).HeavyFromKg == rules.HeavyFromKg);
foreach (var (kg, whole) in new[] { (24_999f, false), (25_000f, true) })
    True($"a design of a building with {kg} kg", GridRules.Classify(Home(B("Smelter")), kg, true, rules, design: true) is var light && light.Complete == whole && light.Reasons.Any(r => r.Block == "Too light") != whole);
foreach (var (kg, whole) in new[] { (499f, false), (500f, true) })
    True($"a design of a power pole with {kg} kg", GridRules.Classify([B("Power connector")], kg, true, rules, design: true) is var pole && pole.Complete == whole && pole.Title.EndsWith("power pole", StringComparison.OrdinalIgnoreCase));
True("medic: a button of their own that switches", UnitButtons.Of(false, false, false, medics: true, heals: true, walks: true) is var ofMedic && ofMedic.Any(b => b is { Action: UnitAction.Heal, Text: "Heal (auto: on)" }) && ofMedic.All(b => b.Action != UnitAction.Haul) && UnitButtons.RightClick(UnitAction.Heal) == UnitAction.AutoHeal);
True("a light building that stands stays whole, and a light unit is fine", GridRules.Classify(Home(B("Smelter")), 9_000, true, rules).Complete && GridRules.Classify([B("PowerBattery"), B("WheelSuspension", 4)], 5_000, false, rules, design: true).Complete);
True("empty grid is safe", GridRules.Classify([], 0, false, rules).Title == "Unfinished unit");

CameraTests.Run(True);
CameraTests.Space(True);
CameraTests.GoTo(True);
CameraTests.Follow(True);
GridTreeTests.Run(True);

True("hint: stays, fades, goes", HintFade.Opacity(0) == 1 && HintFade.Opacity(5) == 1 && HintFade.Opacity(5.5) == 0.5 && HintFade.Opacity(60) == 0);

// Loading around the view, 60 steps a second.
{
    var plan = new LoadPlanner();
    double clock = 0;
    int Fly(double speed, double seconds, ref double x)
    {
        int moves = 0;
        for (int i = 0; i < seconds * 60; i++)
        {
            clock += 1 / 60.0;
            x += speed / 60;
            if (plan.Update(new Vector3D(x, 0, 0), clock)) moves++;
        }
        return moves;
    }
    double x = 0;
    True("load: starts at once", Fly(0, 0.1, ref x) == 1);
    True("load: stays put while looking around", Fly(10, 20, ref x) == 0);
    int slow = Fly(400, 20, ref x);
    True("load: follows a moving view, at most once a second", slow is > 10 and <= 21);
    True("load: never far behind", (plan.Place!.Value - new Vector3D(x, 0, 0)).Length() < 900);
    True("load: doesn't chase a racing view", Fly(9000, 10, ref x) == 0);
    Fly(0, 1.1, ref x);
    True("load: catches up when it stops", (plan.Place!.Value - new Vector3D(x, 0, 0)).Length() < 1);
    x += 5_000_000;
    Fly(0, 1.2, ref x);
    True("load: follows a jump", (plan.Place!.Value - new Vector3D(x, 0, 0)).Length() < 1);
}

// Blueprint bar.
{
    foreach (var (w, h) in new[] { (1920.0, 1080.0), (1280.0, 720.0), (3440.0, 1440.0) })
    {
        int page = BarLayout.PageSize(w);
        var bar = BarLayout.Of(w, h, 12, page, 2);
        var all = bar.Tabs.Concat(bar.Tiles).Append(bar.Left).Append(bar.Right).ToList();
        var last = BarLayout.Of(w, h, 12, 1, 2);
        True($"bar {w}: arrows stay put on the last page", last.Left == bar.Left && last.Right == bar.Right && last.Tiles[0] == bar.Tiles[0]
            && bar.ArrowAt(bar.Left.X + 1, bar.Left.Y + 1) == -1 && bar.ArrowAt(bar.Right.X + 1, bar.Right.Y + 1) == 1 && bar.ArrowAt(bar.Tiles[0].X + 1, bar.Tiles[0].Y + 1) == 0);
        True($"bar {w}: inside the panel and the screen", bar.Panel.X >= 0 && bar.Panel.Y >= 0 && all.All(b => b.X >= bar.Panel.X - 0.01 && b.X + b.Width <= bar.Panel.X + bar.Panel.Width + 0.01));
        True($"bar {w}: every part can be hit, none overlap", all.Select((b, i) => BarLayout.At(all, b.X + b.Width / 2, b.Y + b.Height / 2) == i).All(x => x));
    }
    True("bar: pages", BarLayout.Pages(0, 9) == 1 && BarLayout.Pages(9, 9) == 1 && BarLayout.Pages(10, 9) == 2);
    Classification U(params BlockTally[] blocks) => GridRules.Classify([B("PowerBattery"), B("Gyroscope"), .. blocks], 0, false, rules);
    Classification H(params BlockTally[] blocks) => GridRules.Classify(Home(blocks), 0, true, rules);
    Classification HW(params BlockTally[] blocks) => GridRules.Classify(Wet(blocks), 0, true, rules);
    True("bar: units come from their building", DesignGroups.MadeIn(HW(B("Garage module"), B("ToolWelder"))) == "Vehicles" && DesignGroups.MadeIn(HW(B("Hangar module"), B("ToolWelder"))) == "Aircraft"
        && DesignGroups.MadeIn(HW(B("Spacecraft module"), B("ToolWelder"))) == DesignGroups.SpaceCraft && DesignGroups.MadeIn(H(B("Refinery"))) == null
        && DesignGroups.MadeIn(GridRules.Classify([B("Fabricator")], 0, true, rules)) == null && !DesignGroups.Order.Contains("Aircraft"));
    var dock = HW(B("Space dock module"), B("ToolWelder"), B("GravityGenerator"));
    True("space dock: module, welder and gravity generator; makes spacecraft and ion craft", dock is { Complete: true, Group: "Space docks" } && GridRules.IsSpaceDock(dock) && DesignGroups.MadeIn(dock) == DesignGroups.SpaceCraft
        && DesignGroups.Order.Contains("Space docks") && DesignGroups.Shows(DesignGroups.SpaceCraft, U(B("ThrusterIon"))) && DesignGroups.Shows(DesignGroups.SpaceCraft, U(B("ThrusterHydro")))
        && !DesignGroups.Shows(DesignGroups.SpaceCraft, U(B("ThrusterAtmo"))) && !DesignGroups.Shows("Spacecraft", U(B("ThrusterIon"))));
    True("space dock: without a welder it is unfinished", HW(B("Space dock module"), B("GravityGenerator")) is { Complete: false, Group: "Space docks" } c && GridRules.IsSpaceDock(c));
    True("heights: into space only for what can fly there", UnitButtons.Step(3000, true, space: true) == UnitButtons.Space && UnitButtons.Step(3000, true) == 3000 && UnitButtons.Step(UnitButtons.Space, false) == 3000
        && UnitButtons.Step(1500, true, space: true) == 3000 && GridRules.ReachesSpace("Spacecraft") && GridRules.ReachesSpace("Ion craft") && !GridRules.ReachesSpace("Aircraft") && !GridRules.ReachesSpace(null));
    True("bar: a tab that is alone is wide enough for a long name", BarLayout.Of(1920, 1080, 1, 5, 1).Tabs is [{ Width: BarLayout.LoneTabWidth }] && BarLayout.Of(1280, 720, 1, 0, 1) is var lone && lone.Panel.Contains(lone.Tabs[0].X, lone.Tabs[0].Y) && lone.Tabs[0].X + lone.Tabs[0].Width < lone.Panel.X + lone.Panel.Width);
    True("bar: empty fits too", BarLayout.Of(1280, 720, 8, 0, 1) is { Tiles.Count: 0 } none && none.Left.X + none.Left.Width < none.Right.X);
    True("bar: tabs", DesignGroups.Of(H(B("ToolDrill"), B("OreDetector"))) == "Mining" && DesignGroups.Of(GridRules.Classify(Wet(B("Boiler"), B("Liquid connector")), 0, true, rules)) == "Power"
        && DesignGroups.Of(GridRules.Classify(Center(2), 0, true, rules)) == "Population centre" && DesignGroups.Of(U(B("ThrusterAtmo"), B("ToolDrill"))) == "Aircraft"
        && DesignGroups.Of(U(B("WheelSuspension"), B("ToolWelder"))) == "Vehicles" && DesignGroups.Of(U(B("ThrusterIon"), B("ToolGrinder"))) == "Ion craft" && DesignGroups.Of(U(B("ThrusterIon"), B("ThrusterHydro"), B("ToolGrinder"))) == "Spacecraft"
        && DesignGroups.Of(H()) == DesignGroups.Unfinished);
    // Thrusters to every side, and enough of them pointing down.
    Classification T(Thrust push, float kg, params BlockTally[] blocks) => GridRules.Classify([B("PowerBattery"), B("Gyroscope"), .. blocks], kg, false, rules, thrust: push);
    var everyWay = new Thrust(200000, 1, 1, 1, 1, 1, 200000, 0);
    True("thrust: every side or unfinished", T(everyWay, 1000, B("ThrusterAtmo")).Complete && !T(everyWay with { Left = 0 }, 1000, B("ThrusterAtmo")).Complete
        && T(everyWay with { Left = 0, Back = 0 }, 1000, B("ThrusterAtmo")).Reasons.Any(r => r.Block == "Thrusters to every side" && r.Role.Contains("back, left")));
    True("thrust: too heavy is a warning", T(everyWay, 30000, B("ThrusterAtmo")) is { Complete: true } heavy && heavy.Reasons.Any(r => r.State == LineState.Wrong && r.Block == "Too heavy to lift off")
        && T(everyWay with { CargoKg = 30000 }, 1000, B("ThrusterAtmo")).Reasons.Any(r => r.Block == "Too heavy when loaded") && !T(everyWay, 1000, B("ThrusterAtmo")).Reasons.Any(r => r.State == LineState.Wrong));
    True("thrust: ion craft between aircraft and spacecraft", GridRules.DriveOf([B("ThrusterAtmo"), B("ThrusterIon")]) == "Ion craft" && GridRules.DriveOf([B("ThrusterHydro"), B("ThrusterIon")]) == "Spacecraft"
        && !DesignGroups.Shows("Aircraft", T(everyWay, 1000, B("ThrusterIon"))) && DesignGroups.MakersOf("Ion craft") == "Spaceports or space docks" && DesignGroups.MakersOf("Spacecraft") == "Spaceports or space docks" && DesignGroups.MakersOf("Aircraft") == "Hangars" && DesignGroups.MakersOf("Vehicles") == "Garages");
    True("bar: every group has a tab", new[] { Center(2), Wet(B("Boiler")), [B("ConveyorT")], [B("Power connector")] }.All(b => DesignGroups.Order.Contains(DesignGroups.Of(GridRules.Classify(b, 0, true, rules)))));
    var known = new Dictionary<string, double>();
    True("research: rifles before rockets", ResearchRules.Why(known, ResearchRules.Of("Rocket technology")!) == "Rifles first" && ResearchRules.Next(known)!.Name == "Rifles");
    True("research: takes no more than it needs", ResearchRules.Uses(known, ResearchRules.Of("Rifles")!, 500) == 30 && ResearchRules.Uses(known, ResearchRules.Of("Rifles")!, 7) == 7 && ResearchRules.Uses(known, ResearchRules.Of("Rocket technology")!, 7) == 0);
    True("research: five kinds of notes, each with what the one before takes, all needed", Enumerable.Range(1, 5).All(m => ResearchRules.Topics.Any(t => t.Mark == m) && (m == 1 || BlockCopies.NotesTake(m).Count == BlockCopies.NotesTake(m - 1).Count + 2
        && BlockCopies.NotesTake(m - 1).All(BlockCopies.NotesTake(m).Contains))) && BlockCopies.NotesTake(1).Count == 3 && BlockCopies.Notes.Concat(BlockCopies.NotesRecipes).Distinct().Count() == 10);
    True("cable: a piece of wire for every metre begun", Costs.OfCable(12.2)[Costs.Wire] == 13 && Costs.OfCable(12)[Costs.Wire] == 12);
    known["Rifles"] = 12;
    True("research: says how far it is", ResearchRules.Title(known, ResearchRules.Of("Rifles")!, true) == "Now: 12 of 30 notes Mk1" && ResearchRules.Title(known, ResearchRules.Of("Wind power")!, false) == "30 notes Mk1");
    known["Rifles"] = 30;
    True("research: done", ResearchRules.Done(known, "Rifles") && ResearchRules.Next(known)!.Name == "Rocket technology" && ResearchRules.Title(known, ResearchRules.Of("Rifles")!, false) == "Already researched");
    True("research: what is known is no longer for later", GridRules.Later([B("WindTurbineName")], t => t == "Wind power") == null && GridRules.Later([B("Antenna", 1, 12.5f)]) == "Radar" && GridRules.Later([B("Antenna", 1, 1.5f)]) == null);
    True("research: gatling and rocket weapons, on buildings and units", GridRules.Later([B("WeaponGatlingTurret")]) == "Gatling technology" && GridRules.Later([B("WeaponGatlingCannon")]) == "Gatling technology"
        && GridRules.Later([B("WeaponRocketTurret")]) == "Rocket technology" && GridRules.Later([B("WeaponRocketLauncherBlock")], t => t == "Gatling technology") == "Rocket technology" && GridRules.Later([B("WeaponInteriorTurret")]) == null);
    True("research: transports with weapons", GridRules.Later([B("WeaponInteriorTurret")], null, "Light armed transport vehicle") == "Armed transport" && GridRules.Later([B("WeaponGatlingTurret")], t => t == "Gatling technology", "Heavy attack transport aircraft") == "Attack transport"
        && GridRules.Later([B("WeaponGatlingTurret")], t => t == "Gatling technology", "Heavy attack aircraft") == null && GridRules.Later([], null, "Light transport vehicle") == null);
    True("research: marks as ordered, and the old name still counts", ResearchRules.Of("Rocket technology")!.Mark == 3 && ResearchRules.Of("Attack transport")!.Mark == 3 && ResearchRules.Of("Armed transport")!.Mark == 2 && ResearchRules.NameNow("Rocket launchers") == "Rocket technology" && ResearchRules.NameNow("Rifles") == "Rifles" && ResearchRules.NameNow(null) == null);
    True("shield: comes back after 5 seconds", ResearchRules.ShieldNow(0, 4) == 0 && ResearchRules.ShieldNow(0, 7) == 40 && ResearchRules.ShieldNow(30, 60) == 100);
    var watch = new[] { new Lookout(default, 200, 0), new Lookout(new(100, 0, 0), 300, 0), new Lookout(new(-500, 0, 0), 200, 1500) };
    True("sight: the closest first, only in reach", Sight.Nearest(new(190, 0, 0), 0, watch, 3).SequenceEqual([1, 0]) && Sight.Nearest(new(390, 0, 0), 0, watch, 3).SequenceEqual([1]) && Sight.Nearest(new(190, 0, 0), 0, watch, 1).Count == 1);
    True("sight: big things from further away", Sight.Nearest(new(420, 0, 0), 0, watch, 3).Count == 0 && Sight.Nearest(new(420, 0, 0), 30, watch, 3).Count == 1);
    True("sight: radar", Sight.OnRadar(new(900, 0, 0), 0, watch) && !Sight.OnRadar(new(1100, 0, 0), 0, watch) && !Sight.OnRadar(default, 0, watch[..2]));
    Vector3D upIs = new(0, 1, 0), sideIs = new(1, 0, 0), frontIs = new(0, 0, 1);
    True("wreck: lies as the ground leans", (Sight.Leaning(new double[9], 10, upIs, sideIs, frontIs) - upIs).Length() < 1e-9
        && (Sight.Leaning([-10, -10, -10, 0, 0, 0, 10, 10, 10], 10, upIs, sideIs, frontIs) - Vector3D.Normalize(new(-1, 1, 0))).Length() < 1e-9);
    True("later: solar and wind", GridRules.Later([B("PowerSolarPanels")]) == "Solar power" && GridRules.Later([B("WindTurbineName")]) == "Wind power" && GridRules.Later(Center(3)) == null);
}

PopulationTests.Run(rules, True);
InterfaceTests.Run(rules, True);

// Building sites. Hills 20 m high on flat ground.
{
    double Hill(Vector3D q) => 10 + 10 * Math.Sin(q.X / 80) * Math.Cos(q.Z / 90);
    double? Above(Vector3D q) => q.Y - Hill(q);
    bool good = true;
    foreach (double dist in new[] { 60.0, 800, 8000 })
        for (int i = 0; i < 40; i++)
        {
            double a = i * 0.7, pitch = 0.15 + i % 8 * 0.17;
            var dir = new Vector3D(Math.Cos(a) * Math.Cos(pitch), -Math.Sin(pitch), Math.Sin(a) * Math.Cos(pitch));
            var from = new Vector3D(0, 20 + dist * Math.Sin(pitch), 0);
            good &= SitePlanner.GroundAlong(from, dir, Above, 200_000) is { } hit && Math.Abs(hit.Y - Hill(hit)) < 0.2;
        }
    True("site: finds the ground under the mouse", good);
    True("site: nothing when looking at the sky", SitePlanner.GroundAlong(new Vector3D(0, 100, 0), new Vector3D(0, 1, 0), Above, 10_000) == null);

    var box = new BoundingBox(new Vector3(-1, -2, -3), new Vector3(5, 4, 7));
    bool standing = true;
    foreach (var tip in SitePlanner.Tips)
        for (int k = 0; k < 5; k++)
        {
            Vector3 up = Vector3.Normalize(new Vector3(0.3f * k, 1, -0.2f * k));
            var foot = new Vector3D(1000, 2000, 3000);
            var tipped = SitePlanner.Tipped(box, tip);
            var upright = SitePlanner.Upright(new Vector3(0, 0, -1), up, k * 0.5f);
            var origin = SitePlanner.Origin(foot, upright, tipped);
            var total = upright * tip;
            double lowest = double.MaxValue;
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3((c & 1) == 0 ? box.Min.X : box.Max.X, (c & 2) == 0 ? box.Min.Y : box.Max.Y, (c & 4) == 0 ? box.Min.Z : box.Max.Z);
                lowest = Math.Min(lowest, Vector3D.Dot(origin + (Vector3D)(total * corner) - foot, (Vector3D)up));
            }
            standing &= Math.Abs(lowest) < 0.01;
        }
    True("site: stands on its underside however it is tipped and turned", standing);

    var flat = SitePlanner.Stand(new[] { 0.0, 0, 0 }, 20, true, 25);
    var slope = SitePlanner.Stand(new[] { -1.0, 0, 1 }, 20, true, 25);
    True("site: a building always touches the ground", flat.Underside < 0 && slope.Underside < 1 && !flat.TooSteep && !slope.TooSteep);
    True("site: a cliff is too steep", SitePlanner.Stand(new[] { -6.0, 0, 6 }, 20, true, 25).TooSteep);
    True("site: a hillside is fine", !SitePlanner.Stand(new[] { -4.0, 0, 4 }, 20, true, 25).TooSteep);
    True("site: a unit stands clear", SitePlanner.Stand(new[] { -1.0, 0, 1 }, 20, false, 25).Underside > 1);

    var sizes = new[] { (30, 30), (8, 4), (4, 4), (10, 10), (20, 12), (6, 18) };
    var (corners, width, depth) = SitePlanner.Pack(sizes, 4);
    bool apart = true;
    for (int i = 0; i < sizes.Length; i++)
    {
        apart &= corners[i].X >= 4 && corners[i].Z >= 4 && corners[i].X + sizes[i].Item1 + 4 <= width && corners[i].Z + sizes[i].Item2 + 4 <= depth;
        for (int j = 0; j < i; j++)
            apart &= corners[i].X >= corners[j].X + sizes[j].Item1 + 4 || corners[j].X >= corners[i].X + sizes[i].Item1 + 4
                || corners[i].Z >= corners[j].Z + sizes[j].Item2 + 4 || corners[j].Z >= corners[i].Z + sizes[i].Item2 + 4;
    }
    True("starter: blocks fit the floor with room to walk", apart);
}
True("health: undamaged grid", Health.OfGrid(500, 500, 0) is { Fraction: 1, Text: "100%" });
True("health: a scratch is not 100%", Health.OfGrid(499.9f, 500, 1)?.Text == "99%, 1 damaged block");
True("health: half", Health.OfGrid(250, 500, 3)?.Text == "50%, 3 damaged blocks");
True("health: nearly gone is not 0%", Health.OfGrid(0.1f, 500, 2)?.Text == "1%, 2 damaged blocks");
True("health: nothing to damage", Health.OfGrid(0, 0, 0) == null);
True("health: commander", Health.OfCommander(79.2f, 100) is { Text: "80 / 100" });

// Picking. 0 = big base (its box starts at 50 m), 1 = small craft standing on it (box starts at 90 m).
PickCandidate[] onBase = [new(50, 1_000_000), new(90, 200)];
const double Nothing = double.PositiveInfinity;
True("pick: craft hit directly", GridPicker.Choose(onBase, 92, 1) == 1);
True("pick: just beside the craft, floor hit behind its box", GridPicker.Choose(onBase, 95, 0) == 1);
True("pick: bare floor in front of the craft", GridPicker.Choose(onBase, 80, 0) == 0);
True("pick: craft behind a wall stays hidden", GridPicker.Choose(onBase, 60, 0) == 0);
True("pick: only the base under the mouse", GridPicker.Choose([new(50, 1_000_000)], 95, 0) == 0);
True("pick: no physics loaded, smallest wins", GridPicker.Choose(onBase, Nothing, -1) == 1);
True("pick: hill in front of everything", GridPicker.Choose(onBase, 20, -1) == -1);
True("pick: nothing there", GridPicker.Choose([], Nothing, -1) == -1);

True("health: blocks ground off count", Health.OfGrid(250, 500, 0, 3)?.Text == "50%, 3 missing");
True("health: damaged and missing", Health.OfGrid(250, 500, 2, 3)?.Text == "50%, 2 damaged blocks, 3 missing");

// Editor. Cells: cell c fills c to c+1. A cube with mounts on all sides, one box.
Piece Cube(int x, int y, int z, int size, bool onlyBottom = false)
{
    var box = new BoundingBoxI(new Vector3I(x, y, z), new Vector3I(x + size - 1, y + size - 1, z + size - 1));
    var sides = new[] { new Vector3I(0, -1, 0), new Vector3I(0, 1, 0), new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1) };
    return new Piece("cube", [box], sides.Take(onlyBottom ? 1 : 6).Select(s => new Mount(box, s)).ToArray());
}
Vector3I Cells(int x, int y, int z) => new(x, y, z);
Piece[] two = [Cube(0, 0, 0, 10), Cube(0, 10, 0, 2)];
var fromAbove = EditorBoard.Ray(two, new Vector3D(5.5, 50, 5.5), new Vector3D(0, -1, 0));
True("editor: mouse hits the top of a block", fromAbove is { Index: 0 } a1 && a1.Cell == Cells(5, 9, 5) && a1.Out == Cells(0, 1, 0) && Math.Abs(a1.Distance - 40) < 1e-6);
True("editor: the nearer block wins", EditorBoard.Ray(two, new Vector3D(0.5, 50, 0.5), new Vector3D(0, -1, 0)) is { Index: 1 });
True("editor: side facing the viewer", EditorBoard.Ray(two, new Vector3D(-20, 5.5, 5.5), new Vector3D(1, 0, 0)) is { Index: 0 } a2 && a2.Out == Cells(-1, 0, 0) && a2.Cell == Cells(0, 5, 5));
True("editor: past the blocks", EditorBoard.Ray(two, new Vector3D(50, 50, 50), new Vector3D(0, -1, 0)) == null);
True("editor: camera inside a block doesn't hit it", EditorBoard.Ray(two, new Vector3D(5.5, 5.5, 5.5), new Vector3D(1, 0, 0)) == null);
var floorHit = EditorBoard.Floor(new Vector3D(3.5, 10, -2.5), new Vector3D(0, -1, 0), 100);
True("editor: floor", floorHit is { Index: -1 } a3 && a3.Cell == Cells(3, -1, -3));
True("editor: no floor from below", EditorBoard.Floor(new Vector3D(3.5, -10, 0), new Vector3D(0, 1, 0), 100) == null);
True("editor: no floor beyond its edge", EditorBoard.Floor(new Vector3D(300, 10, 0), new Vector3D(0, -1, 0), 100) == null);

// Same size: lines up exactly, wherever on the face the mouse is. Turned pieces can have cells below 0.
foreach (var (mouse, low) in new[] { (1, 0), (8, 0), (5, -4) })
{
    var held = Cube(low, low, low, 10);
    var by = EditorBoard.Snap(held.Bounds, new BoardHit(0, Cells(mouse, 9, mouse), Cells(0, 1, 0), 1), two[0].Bounds, 0);
    True($"editor: equal block lines up ({mouse}, {low})", held.Moved(by).Bounds.Min == Cells(0, 10, 0));
}
var small = Cube(0, 0, 0, 2);
Vector3I Corner(Piece held, BoardHit hit, BoundingBoxI? on, int cells, Vector3I zero = default) => held.Moved(EditorBoard.Snap(held.Bounds, hit, on, cells, zero)).Bounds.Min;
True("editor: small on big goes in steps of the small one", Corner(small, new BoardHit(0, Cells(5, 9, 5), Cells(0, 1, 0), 1), two[0].Bounds, 0) is var c1 && c1.Y == 10 && c1.X is 4 or 6 && c1.X % 2 == 0);
True("editor: small on big stays on it at the edge", Corner(small, new BoardHit(0, Cells(9, 9, 0), Cells(0, 1, 0), 1), two[0].Bounds, 0) == Cells(8, 10, 0));
True("editor: on the far side it ends at the face", Corner(small, new BoardHit(0, Cells(0, 5, 5), Cells(-1, 0, 0), 1), two[0].Bounds, 0).X == -2);
True("editor: cell by cell", Corner(Cube(0, 0, 0, 1), new BoardHit(0, Cells(5, 9, 3), Cells(0, 1, 0), 1), two[0].Bounds, PasteMove.Fine) == Cells(5, 10, 3));
True("editor: 2.5 m steps", Corner(small, new BoardHit(0, Cells(17, 9, 3), Cells(0, 1, 0), 1), two[0].Bounds, PasteMove.Coarse) is var c2 && c2.Y == 10 && c2.X % 10 == 0 && c2.Z % 10 == 0 && Math.Abs(c2.X - 17) <= 10);
True("editor: 2.5 m steps counted from the ground", Corner(small, new BoardHit(0, Cells(17, 9, 3), Cells(0, 1, 0), 1), two[0].Bounds, PasteMove.Coarse, Cells(3, 0, 0)).X is 3 or 13 or 23);
True("workshop: the later ones move forward", Yard.Sooner(30, 20, 10, 5) == 20 && Yard.Sooner(10, 20, 10, 5) == 10 && Yard.Sooner(30, 8, 10, 5) == 27);
Linked("Light garage", true, 0, new Links(true, true), Wet(B("Garage module"), B("ToolWelder")));
Linked("Unfinished: light garage", true, 0, new Links(true, true, Weld: false), Wet(B("Garage module"), B("ToolWelder")));
Linked("Light smelter", true, 0, new Links(true, true, Weld: false), Home(B("Smelter")));
True("editor: how deep it digs", OreMap.Reach([new DrillHead(default, 2, 1, 1)], 10, 2) is var deep && deep.StartsWith("Digs 12 m down") && deep.Contains("2 pistons") && OreMap.Reach([new DrillHead(default, 2, 1, 1)], 10, 2, rules.AutoMiningMetres).StartsWith("Digs 32 m down") && OreMap.Reach([new DrillHead(default, 2, 1, 1, Pump: true)], 0, 0).StartsWith("Pumps from 2 m down"));
True("editor: first block stands on the floor", Corner(Cube(0, 0, 0, 10), new BoardHit(-1, Cells(3, -1, -3), Cells(0, 1, 0), 1), null, 0) == Cells(0, 0, -10));

True("editor: free place fits", EditorBoard.Fits(two, Cube(10, 0, 0, 10)));
True("editor: overlap doesn't fit", !EditorBoard.Fits(two, Cube(9, 0, 0, 10)));
Piece lShape = new("L", [new(Cells(0, 0, 0), Cells(9, 0, 9)), new(Cells(0, 1, 0), Cells(0, 9, 9))], []);
True("editor: fits in the hollow of an L-shaped block", EditorBoard.Fits([lShape], Cube(2, 2, 2, 4)) && !EditorBoard.Fits([lShape], Cube(0, 2, 2, 4)));

True("editor: touching blocks hold", EditorBoard.Attached(two[0], two[1]) && EditorBoard.Attached(two[1], two[0]));
True("editor: a side without mounts doesn't hold", !EditorBoard.Attached(Cube(0, 0, 0, 2), Cube(2, 0, 0, 2, onlyBottom: true)));
var board = Enumerable.Range(-20, 40).Select(i => Cube(i * 7, i, -i * 3, 1 + Math.Abs(i) % 12)).ToArray();
var mapped = new PieceMap(board);
True("mirror: the map finds the same as looking at all", Enumerable.Range(-60, 120).Select(i => Cube(i * 2, i / 3, -i, 1 + Math.Abs(i) % 5)).All(p => mapped.Fits(p) == EditorBoard.Fits(board, p)));
var leftRight = new Mirror(-1, null, null);
True("mirror: a block and its image", leftRight.Flip(Cube(0, 2, 3, 10), Cells(-1, 1, 1)).Bounds is var imaged && imaged.Min == Cells(-10, 2, 3) && imaged.Max == Cells(-1, 11, 12) && Mirror.Same(leftRight.Flip(imaged, Cells(-1, 1, 1)), Cube(0, 2, 3, 10).Bounds));
True("mirror: one, three and seven images", leftRight.Images().Count() == 1 && new Mirror(0, null, 0).Images().Count() == 3 && new Mirror(0, 0, 0).Images().Distinct().Count() == 7 && !new Mirror().Images().Any() && !new Mirror().On);
True("mirror: through the middle of a block it stays where it is", new Mirror(0, null, 5).Through(Cube(3, 4, 5, 7).Bounds) is { Y: null } through && through.Images().All(i => Mirror.Same(through.Flip(Cube(3, 4, 5, 7).Bounds, i), Cube(3, 4, 5, 7).Bounds)));
True("mirror: turning", new Mirror(0, 0, 0).Images().All(i =>
{
    var turned = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, -3)), 1.1f);
    Vector3 In(Vector3 v) => new(v.X * i.X, v.Y * i.Y, v.Z * i.Z);
    return new[] { new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0.3f, -2, 1) }.All(v => (Mirror.Flip(turned, i) * In(v) - In(turned * v)).Length() < 1e-4f);
}));
True("editor: nothing loose", EditorBoard.Loose(two).Count == 0 && EditorBoard.Loose([]).Count == 0);
True("editor: loose block found", EditorBoard.Loose([two[0], Cube(30, 0, 0, 2), two[1]]) is [1]);
True("editor: long chain across the search cells holds", EditorBoard.Loose(Enumerable.Range(-40, 80).Select(i => Cube(i * 3, 0, 0, 3)).ToArray()).Count == 0);
var top1 = EditorLayout.Of(1920, [62, 62, 62, 80, 122, 86, 62, 62]);
True("editor: buttons inside the panel, not overlapping", top1.Buttons.All(b => b.X > top1.Name.X + top1.Name.Width && b.X + b.Width <= top1.Panel.X + top1.Panel.Width)
    && top1.Buttons.Zip(top1.Buttons.Skip(1)).All(p => p.First.X + p.First.Width < p.Second.X));
True("editor: top bar leaves room on both sides", top1.Panel.X > 440 && top1.Panel.Width < 1000);
True("editor: top bar fits a small screen", EditorLayout.Of(1280, [62, 62, 62, 80, 122, 86, 62, 62]).Panel.X > 0);

// The editor's bar is not limited to the number keys.
True("bar: fills a wide screen", BarLayout.PageSize(1920) == 12 && BarLayout.PageSize(2560) == 17);
var wide = BarLayout.Of(1920, 1080, 16, 12, 3);
True("bar: the wide one stays on screen and clear of its arrows", wide.Panel.X >= 0 && wide.Panel.X + wide.Panel.Width <= 1920
    && wide.Left.X + wide.Left.Width < wide.Tiles[0].X && wide.Tiles[^1].X + wide.Tiles[^1].Width < wide.Right.X);
True("bar: same tiles and spacing as before", wide.Tiles[0].Width == 136 && wide.Tiles[1].X - wide.Tiles[0].X == 142);

// Selecting with a frame.
Vector3D[] frame = [new(-1, -1, -10), new(1, -1, -10), new(1, 1, -10), new(-1, 1, -10)];
Piece[] row = [Cube(-1, -1, -50, 2), Cube(-1, -1, -90, 2), Cube(30, 0, -50, 2), Cube(-1, -1, 50, 2)];
True("select: blocks in the frame, also one behind another, not one behind the viewer", EditorBoard.InFrame(row, Vector3D.Zero, frame) is [0, 1]);
True("select: the same when drawn the other way around", EditorBoard.InFrame(row, Vector3D.Zero, frame.Reverse().ToArray()) is [0, 1]);

// Pasting several blocks.
Piece[] pair = [Cube(0, 10, 0, 10), Cube(10, 10, 0, 10)];
True("paste: box around all", EditorBoard.Around(pair) is var both && both.Min == Cells(0, 10, 0) && both.Max == Cells(19, 19, 9));
True("paste: fits on top", EditorBoard.Fits([Cube(0, 0, 0, 10)], pair, EditorBoard.Around(pair)));
True("paste: one of them in the way", !EditorBoard.Fits([Cube(15, 15, 5, 2)], pair, EditorBoard.Around(pair)));

// The sidebar.
SideRow[] lines =
[
    new("Tools", Heading: true), new(Buttons: [new("Select"), new("Paint"), new("Edit")]),
    new(Colors: Enumerable.Repeat(new Swatch(1, 2, 3), 14).ToArray()), new("Speed", Value: "1 m/s", Fraction: 0.5), new("On", On: true), new("note"),
];
var side = SideLayout.Of(80, 860, 1, lines);
True("sidebar: lines below each other inside the panel", side.Rows.Zip(side.Rows.Skip(1)).All(r => r.First.Y + r.First.Height < r.Second.Y) && side.Rows[^1].Y + side.Rows[^1].Height <= side.Panel.Y + side.Panel.Height);
True("sidebar: everything inside its width", side.Parts.SelectMany(p => p).All(b => b.X >= side.Panel.X && b.X + b.Width <= side.Panel.X + side.Panel.Width));
True("sidebar: three buttons", side.At(side.Parts[1][2].X + 3, side.Parts[1][2].Y + 3) is { Row: 1, Part: 2 });
True("sidebar: colours over several lines", side.Parts[2].Count == 14 && side.Parts[2][6].Y > side.Parts[2][5].Y);
True("sidebar: along a slider", side.At(side.Parts[3][1].X + side.Parts[3][1].Width * 0.25, side.Parts[3][1].Y + 2) is { Row: 3, Part: 1 } s && Math.Abs(s.Fraction - 0.25) < 1e-9);
True("sidebar: notes can't be clicked", side.At(side.Rows[5].X + 2, side.Rows[5].Y + 2) == null && side.Covers(side.Rows[5].X + 2, side.Rows[5].Y + 2));
var rolledIn = SideLayout.Of(80, 860, 0, lines);
True("sidebar: rolled in only the arrow is left", rolledIn.Panel.X + rolledIn.Panel.Width <= 0 && rolledIn.Handle.X == 0 && rolledIn.Covers(5, rolledIn.Handle.Y + 5));
True("sidebar: the arrow stays at its height", rolledIn.Handle.Y == side.Handle.Y && SideLayout.Of(80, 860, 1, [lines[0]]).Handle.Y == side.Handle.Y);

True("sidebar: stands on the bar and grows upwards", side.Panel.Y + side.Panel.Height == 860 && SideLayout.Of(80, 860, 1, [lines[1]]).Panel.Y > side.Panel.Y);

var ask = AskLayout.Of(1920, 1080, true, 3);
True("question: field above its buttons, all inside", ask.Field.Y + ask.Field.Height < ask.Buttons[0].Y && ask.Buttons[^1].X + ask.Buttons[^1].Width <= ask.Panel.X + ask.Panel.Width && ask.Buttons[0].Y + ask.Buttons[0].Height <= ask.Panel.Y + ask.Panel.Height);

// Ores.
Vector3D[] Ball(Vector3D at, int r) => (from x in Enumerable.Range(-r, 2 * r + 1) from y in Enumerable.Range(-r, 2 * r + 1) from z in Enumerable.Range(-r, 2 * r + 1)
    where x * x + y * y + z * z <= r * r select at + new Vector3D(x, y, z)).ToArray();
OreBody Ore(string name, Vector3D at, int r, double depth) => new(name, at, r, Ball(at, r), 1, depth, 36_000, 18, 2);
OreBody iron = Ore("Iron", new(0, -20, 0), 8, 12), gold = Ore("Gold", new(0, -50, 0), 8, 42);
var upwards = new Vector3D(0, 1, 0);
DrillHead Drill(double x, double y = 0) => new(new(x, y, 0), 1.5, 10, 0.5, 1000);
var shortDrill = Drill(0) with { Down = 5 };
True("reach: too short a drill gets nothing", OreMap.Under(shortDrill, new(0, 1, 0), [iron]) == null && OreMap.Under(shortDrill with { Down = 11 }, new(0, 1, 0), [iron]) == iron);
True("reach: says how deep the ore is", OreMap.Report([shortDrill], new(0, 1, 0), [gold, iron], 1, 50).Full is [var leftOver, var tooDeep] && leftOver.StartsWith("Iron: ") && leftOver.EndsWith(" left, 12 m deep") && tooDeep.StartsWith("Out of reach"));
True("reach: counted from the ground, not from where it hangs", OreMap.Under((shortDrill with { At = new(0, 30, 0), Down = 11 }).FromGround(new(0, 0, 0), new(0, 1, 0)), new(0, 1, 0), [iron]) == iron
    && OreMap.Under((shortDrill with { At = new(0, 30, 0), Down = 1 }).FromGround(new(0, 0, 0), new(0, 1, 0)), new(0, 1, 0), [iron]) == null);
True("reach: lowest corner", OreMap.Lowest(new Place(new(0, 10, 0), Quaternion.Identity), new BoundingBox(new(-1, -2, -1), new(1, 3, 1)), new(0, 1, 0)).Y == 8);
True("reach: and how deep it digs", OreMap.Report([Drill(0) with { Down = 18.5 }], new(0, 1, 0), [iron], 0.02, 50).Full is [_, _, "Digs 20 m down"]);
True("reach: nothing at all", OreMap.Report([shortDrill], new(0, 1, 0), [], 1, 50).Short is ["No ore below it."] && OreMap.Report([], new(0, 1, 0), [iron], 1, 50).Short is []);
True("reach: by hand", OreMap.Under(DrillHead.ByHand(new(0, 0, 0), rules), new(0, 1, 0), [gold, iron]) == iron && OreMap.Under(DrillHead.ByHand(new(0, 0, 0), rules), new(0, 1, 0), [gold]) == null);
True("ore: the first below counts", OreMap.Under(Drill(0), upwards, [gold, iron]) == iron);
OreBody oil = Ore("Oil", new(0, -20, 0), 8, 12), water = Ore("Water", new(0, -50, 0), 8, 42);
True("pump: only water and oil, a drill never", OreMap.Under(Drill(0) with { Pump = true }, upwards, [oil, gold]) == oil && OreMap.Under(Drill(0) with { Pump = true }, upwards, [iron, water]) == water && OreMap.Under(Drill(0), upwards, [oil, gold]) == gold && OreMap.Under(Drill(0), upwards, [oil]) == null && OreMap.Under(DrillHead.ByHand(new(0, 0, 0), rules), upwards, [oil]) == oil);
True("ore: what is above doesn't count", OreMap.Under(Drill(0, -35), upwards, [gold, iron]) == gold);
True("ore: in the middle of it", OreMap.Under(Drill(0, -20), upwards, [iron]) == iron);
True("ore: beside it there is none", OreMap.Under(Drill(12), upwards, [iron, gold]) == null);
var rates = OreMap.Rates([Drill(0), Drill(2), Drill(30)], upwards, [iron, gold], 1, 1e12);
True("ore: two of three drills hit", rates is [{ Name: "Iron", Drills: 2, Amount: 36_000 }] && Math.Abs(rates[0].PerMinute - 2 * 10 * 18 * 60) < 1e-6);
True("ore: how long it lasts", OreMap.Text(rates[0]) == "Iron: 22 000 per minute, lasts about 2 min");
var deepRates = OreMap.Rates([Drill(0, -35)], upwards, [gold], 0.02, 42);
True("ore: deep ore is slower", Math.Abs(deepRates[0].PerMinute - 10 * 18 * 60 * 0.02 / 2) < 1e-6 && OreMap.SpeedAt(0, 50) == 1 && OreMap.SpeedAt(-3, 50) == 1);
True("ore: lines for the window", OreMap.Lines(deepRates[0]).ToArray() is [var much, var fast] && much == "Gold: 36 000 left, 42 m deep" && fast.StartsWith("110 per minute, lasts about"));

// Where ore lies.
Vector3 Spot(int i) => new(i * 37 % 1000, 60_000 + i % 7, i * 91 % 1000);
List<OreField> FieldsAt(double away) => Enumerable.Range(0, 4000).Select(i => OreFields.At(away, 5000, 7, Spot(i))).OfType<OreField>().ToList();
True("field: only starting patches near the start", FieldsAt(200).Count == 0);
List<OreField> close = FieldsAt(600), farOff = FieldsAt(6000);
True("field: never deeper than 200 m, and nearly that far out", farOff.Max(x => x.Top + 2 * x.Radius) is > 180 and <= OreFields.Deepest);
True("field: few stay near, more far away", close.Count is > 250 and < 400 && farOff.Count is > 700 and < 900);
True("field: further is deeper", farOff.Average(x => x.Top) > 5 * close.Average(x => x.Top));
double Worth(OreField x) => Math.Pow(x.Radius, 3) * OreMap.SpeedAt(x.Top, 50);
True("field: further is more, even counting the slower mining", farOff.Average(Worth) > 2 * close.Average(Worth));
True("field: coal, oil and water are all there", new[] { "Coal", "Oil", "Water" }.All(k => close.Count(x => x.Kind == k) > 15) && close.Count(x => x.Kind == null) > close.Count / 2);
True("field: the same every time", OreFields.At(900, 5000, 7, Spot(3)) == OreFields.At(900, 5000, 7, Spot(3)) && FieldsAt(600).SequenceEqual(close));
Vector3D home = new(30_000, 40_000, -20_000);
var around = OreFields.Around(home, 60_000).ToList();
True("field: every ore to begin with has a patch", new[] { "Iron", "Coal", "Water", "Nickel", "Silicon", "Copper", "Oil", "Magnesium", "Gold", "Chromium", "Cobalt", "Silver", "Uranium", "Lead", "Titanium" }.All(n => OreFields.Start.Any(s => s.Name == n)));
True("field: starting patches lie where they should", around.All(a => Math.Abs(OreFields.Distance(a.Direction, home, 60_000) - a.Ore.Away) < 0.5));
True("field: as far away as asked for", new[] { ("Uranium", 320), ("Chromium", 300), ("Gold", 280), ("Cobalt", 260) }.All(a => OreFields.Start.Single(s => s.Name == a.Item1).Away == a.Item2));
True("field: starting patches don't touch", around.All(a => around.All(b => a.Ore == b.Ore || (a.Direction - b.Direction).Length() * 60_000 > a.Ore.Radius + b.Ore.Radius + 10)));
True("field: works at the poles too", OreFields.Around(new(0, 50_000, 0), 50_000).All(a => a.Direction.IsValid()));

// New ores, made from the game's own files.
string content = Path.Combine(@"E:\steam\steamapps\common\SpaceEngineers2", "GameData", "Vanilla", "Content");
if (Directory.Exists(content))
{
    var wanted = OreDefinitions.Parts.Concat(OreDefinitions.Lists).ToHashSet();
    var files = new Dictionary<Guid, string>();
    foreach (string path in Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories))
    {
        string text = File.ReadAllText(path);
        if (System.Text.RegularExpressions.Regex.Match(text, "\"Guid\": \"([^\"]*)\"") is { Success: true } m && Guid.TryParse(m.Groups[1].Value, out var id) && wanted.Contains(id))
            files[id] = text;
    }
    True("new ores: every file of ice found", files.Count == wanted.Count);
    foreach (var ore in OreDefinitions.Ores)
        for (int part = 0; part < OreDefinitions.Parts.Length; part++)
        {
            string copy = OreDefinitions.Copy(files[OreDefinitions.Parts[part]], ore, part);
            True($"new ores: {ore.Name} {part} has nothing of ice left", copy.Contains(ore.Id(part).ToString()) && !OreDefinitions.Parts.Any(p => copy.Contains(p.ToString())));
        }
    foreach (var list in OreDefinitions.Lists)
    {
        string longer = OreDefinitions.Extend(files[list], list);
        True($"new ores: list {list} names them and ice", OreDefinitions.Ores.All(o => longer.Contains((list == OreDefinitions.Drops ? o.Item : o.Material).ToString())) && longer.Contains((list == OreDefinitions.Drops ? OreDefinitions.IceItem : OreDefinitions.Ice).ToString()));
    }
}

True("ore: label", iron.Label == "Iron, 12 m deep, 36 000" && (iron with { Depth = 0.4 }).Label == "Iron, at the surface, 36 000");
True("ore: short numbers", OreMap.Round(1_440_000) == "1.4 million" && OreMap.Round(87.4) == "87" && OreMap.Round(0) == "0" && OreMap.Round(12_345) == "12 000" && OreMap.Round(999_900) == "1.0 million");
BoundingBoxI Cube3(int at, int length) => new(new Vector3I(at), new Vector3I(at + length));
True("ore: touching pieces are one deposit", OreMap.Join([Cube3(0, 4), Cube3(20, 4), Cube3(5, 4), Cube3(10, 9)]) is [var one] && one.Min.X == 0 && one.Max.X == 24);
True("ore: apart they stay two", OreMap.Join([Cube3(0, 4), Cube3(6, 4)]).Count == 2);

ArmyTests.Run(True, rules);
CraftTests.Run(True, rules);
WorkTests.Run(True, rules);
LobbyTests.Run(True);
ToolTests.Run(True, @"E:\SE2proto\SE2CombatEngineers", content);
ConveyorTests.Run(True, content);
Console.WriteLine($"{run - failed} of {run} passed");
return failed == 0 ? 0 : 1;
