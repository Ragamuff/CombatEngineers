using System.Text.Json;

namespace SE2CombatEngineers;

/// <summary>One kind of block on a grid: the game's block name key ("ToolDrill"), its size in metres and how many.</summary>
public readonly record struct BlockTally(string Name, float SizeMetres, int Count);

/// <summary>Whether a container is joined to a connector by conveyors: for solid goods, and for liquids.</summary>
/// <param name="Dig">Every drill and pump of it is joined to a container and a connector.</param>
/// <param name="Boil">Every boiler of it is joined to containers and connectors, for solids and liquids.</param>
/// <param name="Dry">The openings for solids of every cloning machine and storage manager lead to a cargo container and a cargo connector.</param>
/// <param name="Weld">Its assemblers and welders are joined to a container and a connector.</param>
/// <param name="Wet">Their openings for liquids lead to a liquid container and a liquid connector.</param>
/// <param name="Gas">Its storage tanks for oxygen and hydrogen are joined to a liquid connector.</param>
/// <param name="Loose">Keys of the blocks of GridRules.Fed that are not joined to a container and a connector, with | between them.</param>
public readonly record struct Links(bool Solid, bool Liquid, bool Dig = true, bool Boil = true, bool Dry = true, bool Wet = true, bool Weld = true, bool Gas = true, string Loose = "");

/// <summary>The thrusters of a design by the way they push it, in newtons; directions are its own, Up against gravity.</summary>
/// <param name="LiftAtGround">What pushes it up near the ground of a planet, where the air is thick: atmospheric and hydrogen thrusters push fully there, ion ones not at all.</param>
/// <param name="CargoKg">What its containers hold when full.</param>
public readonly record struct Thrust(double Up, double Down, double Left, double Right, double Forward, double Back, double LiftAtGround, double CargoKg);

/// <summary>Wrong: it is there but must not be, or not like this. Missing with a count: there are too few.</summary>
public enum LineState { Counts, Missing, Info, Wrong }

/// <summary>One row of the "why is this grid that category" list. What is simply needed and there has no Role.</summary>
public readonly record struct ReasonLine(LineState State, string Block, int Count, string Role)
{
    /// <summary>It has a switch: the number of the resource, else null. <see cref="Off"/>: it is switched off.</summary>
    public int? Switch { get; init; }
    public bool Off { get; init; }
}

/// <param name="Group">The tab of the bar it belongs to once it is complete, see DesignGroups.</param>
/// <param name="Workers">People it takes from the population centres.</param>
/// <param name="Line">Only conveyors, to join buildings.</param>
public sealed record Classification(string Title, bool IsBuilding, bool Complete, IReadOnlyList<ReasonLine> Reasons, string Group = DesignGroups.Unfinished, int Workers = 0, bool Line = false);

/// <summary>Numbers a player can tune in rules.json next to the DLL.</summary>
public sealed class RuleSettings
{
    /// <summary>From how many kg on something is medium, heavy, giant and colossal. Below the first one it is light.</summary>
    public float MediumFromKg { get; set; } = 50_000;
    public float HeavyFromKg { get; set; } = 100_000;
    public float GiantFromKg { get; set; } = 500_000;
    public float ColossalFromKg { get; set; } = 2_000_000;
    /// <summary>No building can be designed lighter than this.</summary>
    public float BuildingMinKg { get; set; } = 25_000;
    /// <summary>Only a power pole can be lighter: from this on.</summary>
    public float PoleMinKg { get; set; } = 500;
    /// <summary>Drills or pumps that make a station "hyper".</summary>
    public int Tier3Blocks { get; set; } = 4;
    /// <summary>Beds an outpost needs, and those for village, town, city and mega city.</summary>
    public int OutpostBeds { get; set; } = 2;
    public int[] PopulationBeds { get; set; } = { 4, 10, 25, 60 };
    /// <summary>What outpost, village, town, city and mega city may weigh at most, in kg.</summary>
    public float[] CentreMaxKg { get; set; } = { 100_000, 250_000, 600_000, 1_500_000, 4_000_000 };
    /// <summary>Containers from this size (metres) are medium, and big.</summary>
    public float MediumContainerMetres { get; set; } = 2.5f;
    public float BigContainerMetres { get; set; } = 7.5f;
    /// <summary>Medium containers, or passenger seats, needed to be called a transport. One big container is enough.</summary>
    public int TransportContainers { get; set; } = 2;
    public int TransportSeats { get; set; } = 2;
    /// <summary>Heavy armour blocks needed to be called armoured.</summary>
    public int ArmouredBlocks { get; set; } = 1;
    /// <summary>Steepest ground a building can stand on, in degrees.</summary>
    public float MaxSlopeDegrees { get; set; } = 30f;
    /// <summary>How fast stations mine compared to the bare drills of the game, which empty a deposit in minutes.</summary>
    public float MiningSpeed { get; set; } = 0.02f;
    /// <summary>The same for a station that is worked by hand, compared to one with power; and how many people it takes.</summary>
    public float ManualMiningSpeed { get; set; } = 0.3f;
    public int ManualMiningPeople { get; set; } = 1;
    /// <summary>People it takes to run a turret building.</summary>
    public int TurretPeople { get; set; } = 2;
    /// <summary>People it takes to work in these buildings.</summary>
    public int BoilerHousePeople { get; set; } = 2;
    public int SteamPlantPeople { get; set; } = 2;
    public int HighFurnacePeople { get; set; } = 2;
    public int ContainerReactorPeople { get; set; } = 5;
    public int BigReactorPeople { get; set; } = 10;
    public int RedirectingPeople { get; set; } = 2;
    public int AssemblerPeople { get; set; } = 3;
    public int FabricatorPeople { get; set; } = 4;
    public int RefineryPeople { get; set; } = 5;
    public int SmelterPeople { get; set; } = 2;
    public int ArmoryPeople { get; set; } = 3;
    public int GasGeneratorPeople { get; set; } = 2;
    public int AutoMiningPeople { get; set; } = 2;
    public int StoragePeople { get; set; } = 2;
    public int GasStoragePeople { get; set; } = 1;
    public int BatteryBankPeople { get; set; } = 1;
    public int SolarPlantPeople { get; set; } = 1;
    public int WindPlantPeople { get; set; } = 1;
    public int BarracksPeople { get; set; } = 2;
    public int GaragePeople { get; set; } = 3;
    public int HangarPeople { get; set; } = 4;
    public int SpaceportPeople { get; set; } = 5;
    public int SpaceDockPeople { get; set; } = 5;
    /// <summary>These two also need a bed for everybody who works there.</summary>
    public int RadarPeople { get; set; } = 4;
    public int ResearchPeople { get; set; } = 4;
    /// <summary>How far a radar building finds enemies, in metres, and a unit with a large antenna. Nothing hides from them.</summary>
    public float RadarMetres { get; set; } = 1500f;
    public float UnitRadarMetres { get; set; } = 800f;
    /// <summary>How far people, crafts and buildings see an enemy that nothing stands in front of, in metres.</summary>
    public float PeopleSeeMetres { get; set; } = 200f;
    public float CraftsSeeMetres { get; set; } = 300f;
    public float BuildingsSeeMetres { get; set; } = 200f;
    /// <summary>Notes a research module of the opponent writes in a minute. The player's go by the recipes.</summary>
    public float NotesPerMinute { get; set; } = 10f;
    /// <summary>Cargo connectors a building can have at most, and as many liquid ones; a population centre; a redirecting station can have any number.</summary>
    public int MostConnectors { get; set; } = 3;
    public int MostConnectorsCentre { get; set; } = 1;
    /// <summary>Cables that can end at a building, and at a power pole.</summary>
    public int BuildingCables { get; set; } = 1;
    public int PoleCables { get; set; } = 4;
    /// <summary>How deep people dig by hand, in metres.</summary>
    public float ManualMiningMetres { get; set; } = 20f;
    /// <summary>How deep an automatic station digs, in metres, before its pistons lower the drills any further.</summary>
    public float AutoMiningMetres { get; set; } = 20f;
    /// <summary>How fast those people are together: as many drills with power.</summary>
    public float ManualMiningDrills { get; set; } = 1f;
    /// <summary>At this depth, in metres, mining is half as fast as at the surface.</summary>
    public float HalfSpeedDepth { get; set; } = 50f;
    /// <summary>What the commander digs up alone at the surface, per minute.</summary>
    public float CommanderMiningPerMinute { get; set; } = 300f;
    /// <summary>This far from the start, in metres, deposits are as big and as deep as they get.</summary>
    public float OreFarMetres { get; set; } = 5000f;
    /// <summary>What an outpost takes at most per minute: water, iron, coal; then electricity in kW; then steel and steam per minute.</summary>
    public float[] CentreRates { get; set; } = { 120, 60, 30, 500, 10, 120 };
    /// <summary>Every bigger stage takes this many times as much.</summary>
    public float CentreRateGrowth { get; set; } = 2f;
    /// <summary>Minutes until outpost, village, town and city grow into the next stage: without any supplies, and with all of them.</summary>
    public float[] CentreMinutesAlone { get; set; } = { 104.17f, 156.25f, 208.33f, 312.5f };
    public float[] CentreMinutesFed { get; set; } = { 17.36f, 26.04f, 34.72f, 52.08f };
    /// <summary>New people per minute in outpost, village, town, city and mega city: at a prosperity of 0, and of 100 %.</summary>
    public float[] PeoplePerMinuteAlone { get; set; } = { 1, 2, 4, 8, 16 };
    public float[] PeoplePerMinuteFed { get; set; } = { 1.54f, 3.08f, 6.16f, 12.32f, 24.64f };
    /// <summary>Seconds it takes to train a soldier of each kind; and a miner, welder or grinder.</summary>
    public float RiflemanSeconds { get; set; } = 10f;
    public float MilitiaSeconds { get; set; } = 6f;
    public float RocketSoldierSeconds { get; set; } = 18f;
    public float MedicSeconds { get; set; } = 10f;
    /// <summary>A medic gives one person so much health in so many seconds.</summary>
    public float MedicHeals { get; set; } = 5f;
    public float MedicHealSeconds { get; set; } = 3f;
    public float WorkerSeconds { get; set; } = 8f;
    /// <summary>What a miner digs up at the surface, per minute.</summary>
    public float MinerPerMinute { get; set; } = 300f;
    /// <summary>Seconds a welder needs to repair a broken block, and a grinder to take one apart.</summary>
    public float WelderSecondsPerBlock { get; set; } = 2f;
    public float GrinderSecondsPerBlock { get; set; } = 0.3f;
    /// <summary>Seconds it takes until a placed building stands: so many, some more for every ton, and never longer than this.</summary>
    public float BuildingSeconds { get; set; } = 16f;
    public float BuildingSecondsPerTon { get; set; } = 0.3f;
    public float BuildingSecondsMost { get; set; } = 120f;
    /// <summary>What a building costs compared to the parts the game wants for its blocks: 1 is as in the game, 0.5 half of it, 0 nothing.</summary>
    public float BuildingCostShare { get; set; } = 1f;
    /// <summary>Everybody starts with the parts for a small base (Costs.StartSet), this many times.</summary>
    public float StartingMaterials { get; set; } = 1f;
    /// <summary>How far from the player's start the computer opponent has its own, in metres. 0: there is no opponent.</summary>
    public float OpponentMetres { get; set; } = 5000f;
    /// <summary>Minutes until it attacks for the first time at the earliest, and between two attacks.</summary>
    public float OpponentFirstMinutes { get; set; } = 10f;
    public float OpponentMinutesBetween { get; set; } = 7.5f;
    /// <summary>The same for a main enemy who has to come from the other planet: it builds up its base first.</summary>
    public float FarFirstMinutes { get; set; } = 41f;
    public float FarMinutesBetween { get; set; } = 18f;
    /// <summary>However hard the game is, it does not set out before this, in minutes.</summary>
    public float FarNotBeforeMinutes { get; set; } = 60f;
    /// <summary>So far from what it attacks it lands, in metres.</summary>
    public float LandingMetres { get; set; } = 3000f;
    /// <summary>Seconds of work a welder does at a building site in one second. Every one of them counts.</summary>
    public float WelderHelp { get; set; } = 1f;
    /// <summary>A welder or grinder block on a craft is as fast as so many people with one in their hands.</summary>
    public float CraftToolSpeed { get; set; } = 3f;
    /// <summary>How much more the commander can take than anybody else.</summary>
    public float CommanderHealth { get; set; } = 2f;
    /// <summary>Seconds it takes to build a vehicle, aircraft or spacecraft: so many, some more for every ton, and never longer than this.</summary>
    public float CraftSeconds { get; set; } = 5f;
    public float CraftSecondsPerTon { get; set; } = 0.2f;
    public float CraftSecondsMost { get; set; } = 40f;
    /// <summary>Longest cable between two power connectors.</summary>
    public float CableMaxMetres { get; set; } = 150f;

    public static RuleSettings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<RuleSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip,
        }) ?? new RuleSettings();
        if (s.PopulationBeds is not { Length: 4 })
            throw new FormatException("PopulationBeds needs exactly 4 numbers");
        if (s.CentreRates is not { Length: 6 } || s.CentreMinutesAlone is not { Length: 4 } || s.CentreMinutesFed is not { Length: 4 }
            || s.CentreRates.Concat(s.CentreMinutesAlone).Concat(s.CentreMinutesFed).Append(s.CentreRateGrowth).Any(n => !(n > 0)))
            throw new FormatException("CentreRates needs 6 numbers, CentreMinutesAlone and CentreMinutesFed 4, all above 0");
        if (s.CentreMaxKg is not { Length: 5 } || s.PeoplePerMinuteAlone is not { Length: 5 } || s.PeoplePerMinuteFed is not { Length: 5 })
            throw new FormatException("CentreMaxKg, PeoplePerMinuteAlone and PeoplePerMinuteFed need 5 numbers each");
        return s;
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>Turns the blocks on a grid into a category, with the reasons. Pure logic: no game types.</summary>
public static class GridRules
{
    private const string Bed = "Bed", Toilet = "Toilet", Shower = "Shower", Drill = "ToolDrill", Refinery = "Refinery",
        Smelter = "Smelter", Assembler = "Assembler", Fabricator = "Fabricator", Locker = "Locker", Reactor = "PowerReactor",
        Wheel = "WheelSuspension", Atmo = "ThrusterAtmo", Hydro = "ThrusterHydro", Ion = "ThrusterIon", Cargo = "CargoContainer",
        InteriorTurret = "WeaponInteriorTurret", Detector = "OreDetector", Kitchen = "Kitchen", Coffee = "CoffeeMaker", GatlingTurret = "WeaponGatlingTurret", RocketTurret = "WeaponRocketTurret",
        GatlingCannon = "WeaponGatlingCannon", RocketLauncher = "WeaponRocketLauncherBlock", // these two only shoot straight ahead
        Welder = "ToolWelder", Grinder = "ToolGrinder", Battery = "PowerBattery", Solar = "PowerSolarPanels", Wind = "WindTurbineName", Seat = "Seat",
        Connector = "Connector", Conveyor = "Conveyor", Gyro = "Gyroscope", Piston = "Piston", GravityGen = "GravityGenerator", Gearforge = "Gearforge", TubeRack = "TubeRack50", Laptop = "Laptop50", Antenna = "Antenna",
        LargeAntenna = "Large antenna"; // no name of the game: an antenna from a certain size

    /// <summary>
    /// Keys of the blocks this mode adds. What one reads comes from ModeTexts. The steam generator was called
    /// steam engine at first and keeps that key, so worlds and designs from then still have it.
    /// </summary>
    public const string Boiler = "Boiler", SteamGenerator = "Steam engine", LiquidConnector = "Liquid connector", LiquidConveyor = "Liquid conveyor", LiquidContainer = "Liquid container", PowerConnector = "Power connector",
        CloningMachine = "Cloning machine", BigCloningMachine = "Big cloning machine", HighFurnace = "High furnace", Pump = "Pump", StorageManager = "Storage manager",
        GasGenerator = "O2/H2 generator", OxygenTank = "O2 storage tank", HydrogenTank = "H2 storage tank", ContainerReactor = "Container reactor", BigReactor = "Big reactor", ResearchModule = "Research module",
        GarageModule = "Garage module", HangarModule = "Hangar module", SpacecraftModule = "Spacecraft module", SpaceDockModule = "Space dock module"; // the reactors are also what their buildings are called

    /// <summary>The game's own, with openings for solids. They belong on ships; buildings have the ones above.</summary>
    public const string ShipGenerator = "O2H2Generator", ShipOxygenTank = "TankOxygen", ShipHydrogenTank = "TankHydrogen";

    public const string SteamPlantName = SteamPlant;

    /// <summary>A space dock, finished or not: it can only be built in space.</summary>
    public static bool IsSpaceDock(Classification category) => category.IsBuilding && category.Group == SpaceDock + "s";
    public const string BatteryBlock = Battery, ConnectorBlock = Connector, ContainerBlock = Cargo, DrillBlock = Drill, WelderBlock = Welder, AssemblerBlock = Assembler;

    /// <summary>Blocks that work with goods: each has to be joined to a container and a connector, for liquids or for the rest.</summary>
    public static readonly IReadOnlyList<(string Key, string Block, bool Liquid)> Fed = new[]
    {
        (Refinery, "refinery", false), (Smelter, "smelter", false), (HighFurnace, "high furnace", false), (Assembler, "assembler", false), (Fabricator, "fabricator", false), (Gearforge, "gearforge", false),
        (SteamGenerator, "steam generator", true), (InteriorTurret, "interior turret", false), (GatlingTurret, "gatling turret", false), (RocketTurret, "rocket turret", false),
    };

    private static readonly string[] PopTiers = { "Outpost", "Village", "Town", "City", "Mega-city" };
    private static readonly string[] Weights = { "light", "medium", "heavy", "giant", "colossal" };

    private const string Manual = "Manual mining station", Station = "Mining station", Pumping = "Pumping station", SmelterHouse = "Smelter", RefineryHouse = "Refinery", FurnaceHouse = "High furnace", AssemblerHouse = "Assembler", Parts = "Fabricator", Armory = "Armory", Turret = "Turret", Garage = "Garage", Hangar = "Hangar", Spaceport = "Spaceport", SpaceDock = "Space dock",
        SolarPlant = "Solar power plant", WindPlant = "Wind power plant", Radar = "Radar", ResearchHouse = "Research", SteamPlant = "Steam power plant", BoilerHouse = "Boiler house", BatteryBank = "Battery bank", PumpStation = "Redirecting station", Storage = "Storage", GasHouse = "O2/H2 generator", GasStorage = "O2/H2 storage", Pole = "Power pole", Barracks = "Barracks", Vehicle = "Vehicle", Aircraft = "Aircraft", IonCraft = "Ion craft", Spacecraft = "Spacecraft";
    private const double G = 9.81; // m/s², at the ground of a planet

    /// <summary>Everything one can aim for in the editor, in menus.</summary>
    public static readonly IReadOnlyList<(string Menu, IReadOnlyList<string> Targets)> Targets = new (string, IReadOnlyList<string>)[]
    {
        ("Population centre", PopTiers),
        ("Industry", new[] { Manual, Station, Pumping, SmelterHouse, FurnaceHouse, RefineryHouse, AssemblerHouse, Parts, Armory, GasHouse, ResearchHouse }),
        ("Power", new[] { BoilerHouse, SteamPlant, ContainerReactor, BigReactor, SolarPlant, WindPlant, BatteryBank, Pole }),
        ("Logistics", new[] { PumpStation, Storage, GasStorage }),
        ("Military", new[] { Barracks, Turret, Radar, Garage, Hangar, Spaceport, SpaceDock }),
        ("Units", new[] { Vehicle, Aircraft, IonCraft, Spacecraft }),
    };

    /// <summary>The weight classes one can aim for. Population centres have their own limits.</summary>
    public static IReadOnlyList<string> TargetWeights => Weights;

    /// <summary>What a population centre of this stage is called in a sentence, 0 for an outpost.</summary>
    public static string Centre(int stage) => Lower(PopTiers[Math.Clamp(stage, 0, PopTiers.Length - 1)]);

    /// <summary>The stage its beds are enough for.</summary>
    public static int StageOf(IReadOnlyList<BlockTally> blocks, RuleSettings rules) => rules.PopulationBeds.Count(need => Count(blocks, Bed) >= need);

    /// <summary>What it moves as: a spacecraft has hydrogen thrusters, an ion craft ion ones and no hydrogen, an aircraft only atmospheric ones. Null if it doesn't move.</summary>
    public static string? DriveOf(IReadOnlyList<BlockTally> blocks) =>
        Count(blocks, Hydro) > 0 ? Spacecraft : Count(blocks, Ion) > 0 ? IonCraft : Count(blocks, Atmo) > 0 ? Aircraft : Count(blocks, Wheel) > 0 ? Vehicle : null;

    /// <summary>True if it has thrusters; one with wheels too flies.</summary>
    /// <summary>Hydrogen thrusters push everywhere; ion ones in thin air and space, with atmospheric ones to get up there. Aircraft stay in the atmosphere.</summary>
    public static bool ReachesSpace(string? drive) => drive is Spacecraft or IonCraft;

    public static bool CanFly(IReadOnlyList<BlockTally> blocks) => Count(blocks, Atmo) + Count(blocks, Hydro) + Count(blocks, Ion) > 0;

    /// <summary>True if the grid carries something that can move it.</summary>
    public static bool CanMove(IReadOnlyList<BlockTally> blocks) =>
        blocks.Any(b => b.Count > 0 && (Is(b, Wheel) || Is(b, Atmo) || Is(b, Hydro) || Is(b, Ion)));

    private static readonly (string Block, string Topic)[] Learned =
    {
        (Solar, ResearchRules.Solar), (Wind, ResearchRules.Wind), (LargeAntenna, ResearchRules.Radar), (GatlingTurret, ResearchRules.Gatling), (GatlingCannon, ResearchRules.Gatling),
        (RocketTurret, ResearchRules.Rockets), (RocketLauncher, ResearchRules.Rockets),
    };

    /// <summary>What on this grid has to be researched first, or null.</summary>
    /// <param name="known">Whether a topic of ResearchRules is done. Null: nothing is.</param>
    /// <param name="unit">What a unit is called: transports with weapons are a topic of their own.</param>
    public static string? Later(IReadOnlyList<BlockTally> blocks, Func<string, bool>? known = null, string? unit = null) =>
        Learned.Where(l => Count(blocks, l.Block) > 0).Select(l => l.Topic).Concat(new[] { ResearchRules.ArmedTransport, ResearchRules.AttackTransport }.Where(t => unit?.Contains(t, StringComparison.OrdinalIgnoreCase) == true))
            .FirstOrDefault(t => known?.Invoke(t) != true);

    /// <summary>It can shoot at what it is sent against. Weapons that are fixed to it only shoot when somebody sits in it and aims.</summary>
    public static bool HasTurrets(IReadOnlyList<BlockTally> blocks) => Count(blocks, InteriorTurret) + Count(blocks, GatlingTurret) + Count(blocks, RocketTurret) > 0;

    /// <summary>It has a large antenna: it finds enemies without seeing them.</summary>
    public static bool IsRadar(string name, float metres) => name == Antenna && metres >= AntennaFrom;
    public static bool HasRadar(IReadOnlyList<BlockTally> blocks) => Count(blocks, LargeAntenna) > 0;

    /// <param name="stage">What a population centre has grown to, if that is more than its beds say.</param>
    /// <param name="links">Null if nobody looked; then nothing is said about it.</param>
    /// <param name="thrust">Where its thrusters push it, if that is known: then a flying one needs them to every side and enough lift.</param>
    /// <param name="design">Not built yet: a building has to weigh enough. One that stands already stays what it is.</param>
    public static Classification Classify(IReadOnlyList<BlockTally> blocks, float massKg, bool asBuilding, RuleSettings rules, int stage = 0, Links? links = null, Thrust? thrust = null, bool design = false)
    {
        if (!asBuilding)
            return Unit(blocks, massKg, rules, DriveOf(blocks), null, thrust);
        var reasons = new List<ReasonLine>();
        string? kind = KindOf(blocks, rules, reasons, out string? line);
        if (line != null)
            return new Classification(line, true, true, reasons, DesignGroups.Logistics, 0, true);
        int built = StageOf(blocks, rules);
        return Building(kind, blocks, massKg, rules, built, Math.Max(built, stage), links, null, false, design);
    }

    /// <summary>Holds a grid against one of Targets, whatever it would be called by itself: says what it still needs for that.</summary>
    /// <param name="weight">One of TargetWeights, or null for any.</param>
    public static Classification Aim(IReadOnlyList<BlockTally> blocks, float massKg, RuleSettings rules, string target, string? weight, Links? links, Thrust? thrust = null)
    {
        int stage = Array.IndexOf(PopTiers, target);
        return IsUnit(target) ? Unit(blocks, massKg, rules, target, weight, thrust)
            : stage >= 0 ? Building(null, blocks, massKg, rules, stage, stage, links, null, true, true)
            : Building(target, blocks, massKg, rules, 0, 0, links, weight, true, true);
    }

    /// <summary>People dig there by hand, without a drill. Other buildings can need people too.</summary>
    public static bool ByHand(Classification category) => category is { IsBuilding: true, Workers: > 0, Group: "Mining" } && category.Title.EndsWith(Manual, StringComparison.OrdinalIgnoreCase);

    /// <summary>Cables that can end at a building with this title: a power pole passes electricity on, all others only take or give it.</summary>
    public static int Cables(string title, RuleSettings rules) => title.EndsWith(Pole, StringComparison.OrdinalIgnoreCase) ? rules.PoleCables : rules.BuildingCables;

    public static bool IsUnit(string target) => target is Vehicle or Aircraft or IonCraft or Spacecraft;

    /// <summary>True if the target is a stage of a population centre, which has a weight limit instead of a class.</summary>
    public static bool IsCentre(string target) => Array.IndexOf(PopTiers, target) >= 0;

    // ------------------------------------------------------------------ buildings

    /// <summary>The blocks that give a building its purpose. It can have only one; what is not listed here goes with everything.</summary>
    private static readonly (bool Centre, string[] Kinds, (string Key, string Block)[] Blocks)[] Purposes =
    {
        (true, Array.Empty<string>(), new[] { (CloningMachine, "Cloning machine"), (BigCloningMachine, "Big cloning machine") }),
        (false, new[] { Parts }, new[] { (Fabricator, "Fabricator") }),
        (false, new[] { AssemblerHouse }, new[] { (Assembler, "Assembler") }),
        (false, new[] { Armory }, new[] { (Gearforge, "Gearforge") }),
        (false, new[] { RefineryHouse }, new[] { (Refinery, "Refinery") }),
        (false, new[] { SmelterHouse }, new[] { (Smelter, "Smelter") }),
        (false, new[] { FurnaceHouse }, new[] { (HighFurnace, "High furnace") }),
        (false, new[] { Station }, new[] { (Drill, "Drill") }),
        (false, new[] { Pumping }, new[] { (Pump, "Pump") }),
        (false, new[] { SteamPlant }, new[] { (SteamGenerator, "Steam generator") }),
        (false, new[] { BoilerHouse }, new[] { (Boiler, "Boiler") }),
        (false, new[] { ContainerReactor }, new[] { (ContainerReactor, "Container reactor") }),
        (false, new[] { BigReactor }, new[] { (BigReactor, "Big reactor") }),
        (false, new[] { Storage }, new[] { (StorageManager, "Storage manager") }),
        (false, new[] { GasHouse }, new[] { (GasGenerator, "Building O2/H2 Generator") }),
        (false, new[] { GasStorage }, new[] { (OxygenTank, "Building O2 Tank"), (HydrogenTank, "Building H2 Tank") }),
        (false, new[] { SolarPlant }, new[] { (Solar, "Solar panel") }),
        (false, new[] { WindPlant }, new[] { (Wind, "Wind turbine") }),
        (false, new[] { Radar }, new[] { (LargeAntenna, "Large antenna") }),
        (false, new[] { ResearchHouse }, new[] { (ResearchModule, "Research module") }),
        (false, new[] { Garage }, new[] { (GarageModule, GarageModule) }),
        (false, new[] { Hangar }, new[] { (HangarModule, HangarModule) }),
        (false, new[] { Spaceport }, new[] { (SpacecraftModule, "Spaceport module") }),
        (false, new[] { SpaceDock }, new[] { (SpaceDockModule, SpaceDockModule) }),
        // Electricity is kept in one kind of building only; the others get it by cable.
        (false, new[] { BatteryBank }, new[] { (Battery, "Battery") }),
    };

    /// <summary>What the building is for, null for a population centre. <paramref name="line"/>: it is only conveyors.</summary>
    private static string? KindOf(IReadOnlyList<BlockTally> blocks, RuleSettings rules, List<ReasonLine> reasons, out string? line)
    {
        line = null;
        bool Has(params string[] keys) => keys.Any(k => Count(blocks, k) > 0);
        if (Has(CloningMachine, BigCloningMachine))
            return null;
        if (Has(SpaceDockModule))
            return SpaceDock;
        if (Has(SpacecraftModule))
            return Spaceport;
        if (Has(HangarModule))
            return Hangar;
        if (Has(GarageModule))
            return Garage;
        if (Has(Fabricator))
            return Parts;
        if (Has(Assembler))
            return AssemblerHouse;
        if (Has(Gearforge))
            return Armory;
        if (Has(HighFurnace))
            return FurnaceHouse;
        if (Has(Refinery))
            return RefineryHouse;
        if (Has(Smelter))
            return SmelterHouse;
        if (Has(Drill))
            return Station;
        if (Has(Pump))
            return Pumping;
        if (Has(SteamGenerator))
            return SteamPlant;
        if (Has(Boiler))
            return BoilerHouse;
        if (Has(BigReactor))
            return BigReactor;
        if (Has(ContainerReactor))
            return ContainerReactor;
        if (Has(StorageManager))
            return Storage;
        if (Has(GasGenerator))
            return GasHouse;
        if (Has(OxygenTank, HydrogenTank))
            return GasStorage;
        if (Has(ResearchModule))
            return ResearchHouse;
        if (Has(LargeAntenna))
            return Radar;
        if (Has(Solar))
            return SolarPlant;
        if (Has(Wind))
            return WindPlant;
        if (Has(Battery) && !Has(Locker, Detector))
            return BatteryBank;
        if (Has(Locker))
            return Barracks;
        if (Has(Detector))
            return Manual;
        // Any other building can have turrets as well; one with nothing else is a turret.
        if (Has(InteriorTurret, GatlingTurret, RocketTurret))
            return Turret;
        // More connectors of a kind than any other building can have: it passes things on. It may have containers.
        bool home = Has(Bed, Toilet, Shower), holds = Has(Cargo, LiquidContainer);
        if ((home || holds || Has(PowerConnector)) && Math.Max(Count(blocks, Connector), Count(blocks, LiquidConnector)) > rules.MostConnectors)
            return PumpStation;
        if (Has(Bed))
            return null;
        if (!Has(Toilet, Shower) && Has(Cargo, LiquidContainer))
            return Storage;
        if (!Has(Toilet, Shower) && Has(PowerConnector) && Connectors(blocks) >= 2)
            return PumpStation;
        line = Line(blocks, reasons);
        // Something that only holds cables up.
        return line == null && Has(PowerConnector) && !Has(Toilet, Shower) && Connectors(blocks) == 0 ? Pole : null;
    }

    private const int StationBeds = 2;
    private static int Connectors(IReadOnlyList<BlockTally> blocks) => Count(blocks, Connector) + Count(blocks, LiquidConnector);

    /// <param name="kind">One of the names above, null for a population centre.</param>
    /// <param name="built">The stage the building itself has to be good for; <paramref name="stage"/>: the one it is called after.</param>
    private static Classification Building(string? kind, IReadOnlyList<BlockTally> blocks, float massKg, RuleSettings rules, int built, int stage, Links? links, string? weightAim, bool aimed, bool design)
    {
        var reasons = new List<ReasonLine>();
        bool whole = true, living = true, powered = true, stores = true, liquids = false;
        string name, group;
        int workers = 0;
        const string Every = "every building needs one";
        string self = kind == null ? "a population centre" : kind == Barracks ? "barracks" : An(Lower(kind));

        void Need(string key, string block, string why, int least = 1) => NeedOf(Count(blocks, key), block, why, least);
        void NeedOf(int n, string block, string why, int least = 1)
        {
            whole &= n >= least;
            reasons.Add(n >= least ? new ReasonLine(LineState.Counts, block, n, "") : new ReasonLine(LineState.Missing, block, n, why));
        }
        // The block it is named after.
        int Key(string block, string needs, params string[] keys)
        {
            int n = keys.Sum(k => Count(blocks, k));
            whole &= n > 0;
            reasons.Add(n > 0 ? new ReasonLine(LineState.Counts, block, n, Lower(kind!)) : new ReasonLine(LineState.Missing, block, 0, needs));
            return n;
        }

        // A block with openings of its own for solids and for liquids: both have to lead somewhere.
        void Led(string block)
        {
            foreach (var (joined, side, what) in new[] { (links?.Dry, "yellow", "cargo"), (links?.Wet, "blue", "liquid") })
                if (joined == false)
                {
                    whole = false;
                    reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, $"{block}: lead conveyors from its {side} openings to a {what} container and a {what} connector"));
                }
        }

        switch (kind)
        {
            case Garage or Hangar or Spaceport or SpaceDock:
                string module = kind switch { Garage => GarageModule, Hangar => HangarModule, Spaceport => SpacecraftModule, _ => SpaceDockModule };
                Key(ModeTexts.Name(module), $"{self} needs one", module);
                (name, group, workers) = (kind, kind + "s", kind switch { Garage => rules.GaragePeople, Hangar => rules.HangarPeople, Spaceport => rules.SpaceportPeople, _ => rules.SpaceDockPeople });
                Need(Welder, "Welder", $"{self} needs one");
                Led(ModeTexts.Name(module));
                liquids = true;
                if (kind == SpaceDock)
                    Need(GravityGen, "Gravity generator", "makes it a space dock; it can only be built in space");
                else if (kind == Garage)
                {
                    if (links is { Weld: false })
                    {
                        whole = false;
                        reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, "lead conveyors from the welder to a cargo container and a cargo connector"));
                    }
                }
                break;
            case Parts:
                Key("Fabricator", "this building needs one", Fabricator);
                (name, group, workers) = (Parts, "Fabricating", rules.FabricatorPeople);
                break;
            case AssemblerHouse:
                Key("Assembler", "this building needs one", Assembler);
                (name, group, workers) = (AssemblerHouse, "Fabricating", rules.AssemblerPeople);
                break;
            case Armory:
                Key("Gearforge", "an armory needs one", Gearforge);
                (name, group, workers) = (Armory, "Fabricating", rules.ArmoryPeople);
                break;
            case RefineryHouse:
                Key("Refinery", "this building needs one", Refinery);
                (name, group, workers) = (RefineryHouse, "Fabricating", rules.RefineryPeople);
                break;
            case SmelterHouse:
                Key("Smelter", "this building needs one", Smelter);
                (name, group, workers) = (SmelterHouse, "Smelting", rules.SmelterPeople);
                break;
            case FurnaceHouse:
                Key("High furnace", "this building needs one", HighFurnace);
                (name, group, workers) = (FurnaceHouse, "Smelting", rules.HighFurnacePeople);
                break;
            case Manual:
                (name, group, powered, liquids, workers) = (Manual, "Mining", false, true, rules.ManualMiningPeople);
                Need(Detector, "Ore detector", "a mining station needs one");
                reasons.Add(new ReasonLine(LineState.Info, "Worked by hand", 0, $"takes {People(workers)}, needs no power, digs {rules.ManualMiningMetres:0} m deep. With a drill it is automatic"));
                break;
            case Station or Pumping:
                bool pumps = kind == Pumping;
                int drills = pumps ? Key("Pump", "an automatic pumping station needs one", Pump) : Key("Drill", "an automatic mining station needs one", Drill), pistons = Count(blocks, Piston);
                string what = pumps ? "pumping station" : "mining station";
                (name, group, stores, liquids, workers) = ((drills >= rules.Tier3Blocks ? "Hyper " : "Auto ") + what, "Mining", !pumps, pumps, rules.AutoMiningPeople);
                Need(Detector, "Ore detector", $"a {what} needs one");
                reasons.Add(new ReasonLine(LineState.Info, pistons > 0 ? "Piston" : "Reach", pistons, $"digs {rules.AutoMiningMetres:0} m deep, and deeper with {(pistons > 0 ? "every piston that lowers" : "pistons that lower")} the {(pumps ? "pump" : "drill")}"));
                if (links is { Dig: false })
                {
                    whole = false;
                    reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, pumps ? "Pump has to be connected to a liquid container and liquid connector" : "Drill has to be connected to a cargo container and cargo connector"));
                }
                break;
            case Storage:
                Key("Storage manager", "a storage needs one", StorageManager);
                (name, group, liquids, workers) = (Storage, DesignGroups.Logistics, true, rules.StoragePeople);
                Led("Storage manager");
                break;
            case GasHouse:
                Key("Building O2/H2 Generator", "this building needs one", GasGenerator);
                (name, group, liquids, workers) = (GasHouse, "Fabricating", true, rules.GasGeneratorPeople);
                Led("Building O2/H2 Generator");
                break;
            case GasStorage:
                Key("Building O2 Tank", $"{self} needs one or more", OxygenTank);
                Key("Building H2 Tank", $"{self} needs one or more", HydrogenTank);
                (name, group, stores, workers) = (GasStorage, DesignGroups.Logistics, false, rules.GasStoragePeople);
                Need(LiquidConnector, "Liquid connector", "the gas goes in and out through it");
                if (links is { Gas: false })
                {
                    whole = false;
                    reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, $"lead liquid conveyors from every tank to a liquid connector"));
                }
                break;
            case SteamPlant:
                Key("Steam generator", "a steam power plant needs one", SteamGenerator);
                // Steam comes in by liquid conveyors from a boiler house; it has no boiler of its own, so no solid goods either.
                (name, group, liquids, stores, workers) = ("Steam power plant", "Power", true, false, rules.SteamPlantPeople);
                break;
            case BoilerHouse:
                Key("Boiler", "a boiler house needs one", Boiler);
                (name, group, liquids, powered, workers) = ("Boiler house", "Power", true, false, rules.BoilerHousePeople); // its fire is the coal
                if (links is { Boil: false })
                {
                    whole = false;
                    reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, "Boiler has to be connected to conveyors and connectors"));
                }
                break;
            case ContainerReactor or BigReactor:
                Key(kind, $"{self} needs one", kind);
                (name, group, liquids, workers) = (kind, "Power", true, kind == BigReactor ? rules.BigReactorPeople : rules.ContainerReactorPeople);
                Led(kind);
                break;
            case Barracks:
                Key("Locker", "barracks need one", Locker);
                (name, group, workers) = (Barracks, Barracks, rules.BarracksPeople);
                Need(Kitchen, "Kitchen", "barracks need one");
                Need(Coffee, "Coffee machine", "barracks need one");
                break;
            case Turret:
                string kinds = Turrets(blocks, reasons);
                whole &= kinds != "";
                (name, group, liquids, workers) = (kinds == "" ? Turret : $"{kinds} turret", DesignGroups.Turrets, true, rules.TurretPeople);
                reasons.Add(new ReasonLine(LineState.Info, "Crew", 0, $"takes {People(workers)}. It shoots by itself, but only with electricity"));
                break;
            case Pole:
                (name, group, living, stores) = (Pole, "Power", false, false);
                break;
            case BatteryBank:
                Key("Battery", "a battery bank needs one", Battery);
                (name, group, workers) = (BatteryBank, "Power", rules.BatteryBankPeople);
                reasons.Add(new ReasonLine(LineState.Info, "Keeps electricity", 0, "from the power plants and reactors it is cabled to, for every building cabled to it. Its batteries come empty"));
                break;
            case SolarPlant:
                Key("Solar panel", "a solar power plant needs one or more", Solar);
                (name, group, workers) = (SolarPlant, "Power", rules.SolarPlantPeople);
                reasons.Add(new ReasonLine(LineState.Info, "Sun", 0, "it makes the most with its panels facing the sun, and nothing at night: cable it to a battery bank"));
                break;
            case WindPlant:
                Key("Wind turbine", "a wind power plant needs one or more", Wind);
                (name, group, workers) = (WindPlant, "Power", rules.WindPlantPeople);
                reasons.Add(new ReasonLine(LineState.Info, "Wind", 0, "its turbines need air and free room around them"));
                break;
            case Radar:
                Key("Large antenna", "a radar needs one", LargeAntenna);
                (name, group, stores, workers) = (Radar, DesignGroups.Radars, false, rules.RadarPeople);
                reasons.Add(new ReasonLine(LineState.Info, "Reach", 0, $"finds every enemy within {rules.RadarMetres:0} m, also behind hills and walls, but only with electricity"));
                break;
            case ResearchHouse:
                Key("Research module", "this building needs one", ResearchModule);
                (name, group, liquids, workers) = (ResearchHouse, DesignGroups.Research, true, rules.ResearchPeople);
                Led("Research module");
                Need(TubeRack, "Tube rack", "this building needs 2", 2);
                Need(Laptop, "Laptop", "this building needs 2", 2);
                reasons.Add(new ReasonLine(LineState.Info, "Research notes", 0, "order them with Production. The first kind is made of water, coal and iron ore, better ones of rarer things too"));
                break;
            case PumpStation:
                (name, group, stores, workers) = (PumpStation, DesignGroups.Logistics, false, rules.RedirectingPeople);
                foreach (var (key, block) in new[] { (Connector, "Cargo connector"), (LiquidConnector, "Liquid connector") })
                    if (Math.Max(Count(blocks, Connector), Count(blocks, LiquidConnector)) <= rules.MostConnectors)
                        Need(key, block, $"a redirecting station needs {rules.MostConnectors + 1} or more cargo connectors, or as many liquid ones, or both", rules.MostConnectors + 1);
                    else if (Count(blocks, key) is > 0 and var has)
                        Add(reasons, block, has, "");
                break;
            default:
                (name, group, liquids) = (PopTiers[stage], DesignGroups.Population, true);
                // The big one does everything the small one does.
                if (built >= PopulationRules.City)
                    Need(BigCloningMachine, "Big cloning machine", $"a {Centre(built)} needs one");
                else
                    NeedOf(Count(blocks, CloningMachine) + Count(blocks, BigCloningMachine), "Cloning machine", $"{An(Centre(built))} needs one");
                Led("Cloning machine");
                break;
        }

        foreach (var (key, block, liquid) in Fed)
            if (links is { Loose: { Length: > 0 } loose } && Count(blocks, key) > 0 && loose.Split('|').Contains(key)
                && (kind == Turret || key is not (InteriorTurret or GatlingTurret or RocketTurret)))
            {
                whole = false;
                reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, $"lead {(liquid ? "liquid" : "cargo")} conveyors from the {block} to a {(liquid ? "liquid" : "cargo")} container and a {(liquid ? "liquid" : "cargo")} connector"));
            }

        // One purpose only.
        foreach (var (centre, kinds, its) in Purposes)
            if (kind == null ? !centre : !kinds.Contains(kind))
                foreach (var (key, block) in its)
                    if (Count(blocks, key) is > 0 and var n)
                    {
                        whole = false;
                        reasons.Add(new ReasonLine(LineState.Wrong, block, n, $"does not belong in {self}"));
                    }
        foreach (var (key, block, instead) in new[] { (ShipGenerator, "O2/H2 generator for ships", "Building O2/H2 Generator"), (ShipOxygenTank, "Oxygen tank for ships", "Building O2 Tank"), (ShipHydrogenTank, "Hydrogen tank for ships", "Building H2 Tank"), (Reactor, "Reactor for ships", $"{ContainerReactor}\" or \"{BigReactor}") })
            if (Count(blocks, key) is > 0 and var ships)
            {
                whole = false;
                reasons.Add(new ReasonLine(LineState.Wrong, block, ships, $"buildings use the block \"{instead}\", in a building of its own"));
            }
        if (kind != PumpStation)
            foreach (var (key, block) in new[] { (Connector, "Cargo connector"), (LiquidConnector, "Liquid connector") })
                if ((kind == null ? rules.MostConnectorsCentre : rules.MostConnectors) is var most && Count(blocks, key) is var many && many > most)
                {
                    whole = false;
                    reasons.Add(new ReasonLine(LineState.Wrong, block, many, $"{self} can have {most} at most, only a redirecting station more"));
                }
        if (workers > 0 && kind is not (Manual or Turret))
            reasons.Add(new ReasonLine(LineState.Info, "Crew", 0, $"takes {People(workers)}"));

        if (living)
        {
            int beds = kind == PumpStation ? StationBeds : kind is ContainerReactor or BigReactor or Radar or ResearchHouse ? workers : kind != null ? 1 : built == 0 ? rules.OutpostBeds : rules.PopulationBeds[built - 1];
            Need(Bed, "Bed", beds == 1 ? Every : $"{(kind == null ? An(Centre(built)) : self)} needs {beds}", beds);
            Need(Toilet, "Toilet", Every);
            Need(Shower, "Shower", Every);
        }
        if (stores)
            Store(Cargo, "Cargo container", Connector, "Cargo connector", Every, links?.Solid);
        if (liquids)
            Store(LiquidContainer, "Liquid container", LiquidConnector, "Liquid connector", $"{self} needs one", links?.Liquid, kind == BoilerHouse ? 2 : 1);
        // A boiler house takes water in at one and gives steam out at the other.
        void Store(string container, string containerName, string connector, string connectorName, string why, bool? joined, int connectors = 1)
        {
            Need(container, containerName, why);
            Need(connector, connectorName, connectors > 1 ? $"{self} needs {connectors}: water in, steam out" : why, connectors);
            if (joined != false || Count(blocks, container) == 0 || Count(blocks, connector) == 0)
                return;
            whole = false;
            reasons.Add(new ReasonLine(LineState.Wrong, "Not connected", 0, $"lead conveyors from the {Lower(containerName)} to the {Lower(connectorName)}"));
        }
        if (powered)
            Need(PowerConnector, "Power connector", kind switch
            {
                Pole => "a power pole needs one",
                SteamPlant or ContainerReactor or BigReactor or SolarPlant or WindPlant => "the electricity goes out through it, by cable to a battery bank",
                BatteryBank => "cables join it to the power plants, the reactors and the buildings it powers",
                _ => "electricity comes in through it, by cable from a battery bank, a power plant or a reactor",
            });
        if (powered && kind is not (Pole or Storage or PumpStation or BatteryBank))
            Generators(blocks, reasons);

        string weight = "";
        if (kind == null)
        {
            float most = rules.CentreMaxKg[stage];
            whole &= massKg <= most;
            reasons.Add(new ReasonLine(massKg <= most ? LineState.Counts : LineState.Wrong, $"Weight {Tons(massKg)} t", 0, $"{An(Centre(stage))} can have {Tons(most)} t"));
            reasons.Add(new ReasonLine(LineState.Info, "Takes", 0, string.Join(", ", Needs(stage))));
        }
        else
            weight = Weight(massKg, reasons, rules, weightAim, ref whole);
        // One that stands stays what it is when it loses blocks. 0: not weighed yet.
        float least = kind == Pole ? rules.PoleMinKg : rules.BuildingMinKg;
        if (design && massKg > 0 && massKg < least)
        {
            whole = false;
            reasons.Add(new ReasonLine(LineState.Wrong, "Too light", 0, $"{(kind == Pole ? "a power pole" : "a building")} weighs at least {Tons(least)} t"));
        }
        bool armoured = Armoured(blocks, reasons, rules);
        string weapons = kind == Turret ? "" : Weapons(blocks, reasons, true); // a turret is armed anyway
        if (!whole)
            // Nothing yet says what it is going to be.
            name = !aimed && kind == null && Count(blocks, Bed) + Count(blocks, CloningMachine) + Count(blocks, BigCloningMachine) == 0 ? "Unfinished building" : $"Unfinished: {Full()}";
        else
            name = Upper(Full());
        string Full() => string.Join(" ", new[] { weight, armoured ? "armoured" : "", weapons, Lower(name) }.Where(w => w != ""));
        return new Classification(name, true, whole, reasons, group, workers);
    }

    /// <summary>What a population centre of this tier, 0 for an outpost, wants to be supplied with.</summary>
    public static IReadOnlyList<string> Needs(int tier) =>
        tier == 0 ? new[] { "water", "iron", "coal", "electricity" } : new[] { "water", "iron", "coal", "electricity", "steel plates", "steam" };

    /// <summary>A grid that is mostly conveyors only connects buildings. Nobody lives there.</summary>
    private static string? Line(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons)
    {
        int solid = blocks.Where(b => b.Name.StartsWith(Conveyor, StringComparison.Ordinal) || Is(b, Connector)).Sum(b => b.Count);
        int liquid = blocks.Where(b => b.Name.StartsWith(LiquidConveyor, StringComparison.Ordinal) || Is(b, LiquidConnector)).Sum(b => b.Count);
        if (solid + liquid == 0 || (solid + liquid) * 2 < blocks.Sum(b => b.Count))
            return null;
        if (solid > 0) Add(reasons, "Conveyor", solid, "moves solid things");
        if (liquid > 0) Add(reasons, "Liquid conveyor", liquid, "moves water, oil and steam");
        return solid == 0 ? "Liquid conveyor" : liquid == 0 ? "Conveyor" : "Double conveyor";
    }

    /// <summary>What makes electricity in a building, if anything: buildings get it by cable, so nothing is needed here.</summary>
    private static void Generators(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons)
    {
        int engines = Count(blocks, SteamGenerator);
        if (engines > 0 && !reasons.Any(r => r.Block == "Steam generator")) Add(reasons, "Steam generator", engines, "");
    }

    /// <summary>A battery, a reactor or a steam generator. Solar and wind power come and go, so they need a battery too.</summary>
    private static bool Power(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons)
    {
        int batteries = Count(blocks, Battery), reactors = Count(blocks, Reactor), engines = Count(blocks, SteamGenerator), solar = Count(blocks, Solar), wind = Count(blocks, Wind);
        if (batteries > 0) Add(reasons, "Battery", batteries, "");
        if (reactors > 0) Add(reasons, "Reactor", reactors, "");
        if (engines > 0 && !reasons.Any(r => r.Block == "Steam generator")) Add(reasons, "Steam generator", engines, "");
        if (solar > 0) Add(reasons, "Solar panel", solar, "");
        if (wind > 0) Add(reasons, "Wind turbine", wind, "");
        if (batteries + reactors + engines > 0)
            return true;
        reasons.Add(new ReasonLine(LineState.Missing, "Battery", 0, solar + wind > 0 ? "solar and wind power need one" : "a battery or a reactor has to power it"));
        return false;
    }

    // ------------------------------------------------------------------ units

    private static Classification Unit(IReadOnlyList<BlockTally> blocks, float massKg, RuleSettings rules, string? type, string? weightAim, Thrust? thrust = null)
    {
        var reasons = new List<ReasonLine>();
        int hydro = Count(blocks, Hydro), ion = Count(blocks, Ion), atmo = Count(blocks, Atmo), wheels = Count(blocks, Wheel), gyros = Count(blocks, Gyro);

        if (hydro > 0) Add(reasons, "Hydrogen thruster", hydro, "spacecraft");
        if (ion > 0) Add(reasons, "Ion thruster", ion, hydro > 0 ? "spacecraft" : "ion craft");
        if (atmo > 0) Add(reasons, "Atmospheric thruster", atmo, "aircraft");
        if (wheels > 0) Add(reasons, "Wheel", wheels, "vehicle");
        bool whole = type switch { Vehicle => wheels > 0, Aircraft => atmo > 0, IonCraft => ion > 0, Spacecraft => hydro > 0, _ => false };
        if (!whole)
            reasons.Add(type switch
            {
                Vehicle => new ReasonLine(LineState.Missing, "Wheels", 0, "a vehicle needs them"),
                Aircraft => new ReasonLine(LineState.Missing, "Atmospheric thrusters", 0, "an aircraft needs them"),
                IonCraft => new ReasonLine(LineState.Missing, "Ion thrusters", 0, "an ion craft needs them"),
                Spacecraft => new ReasonLine(LineState.Missing, "Hydrogen thrusters", 0, "a spacecraft needs them"),
                _ => new ReasonLine(LineState.Missing, "Wheels or thrusters", 0, "a unit has to be able to move"),
            });
        if (type is Aircraft or IonCraft or Spacecraft)
        {
            whole &= gyros > 0;
            reasons.Add(gyros > 0 ? new ReasonLine(LineState.Counts, "Gyroscope", gyros, "") : new ReasonLine(LineState.Missing, "Gyroscope", 0, $"{An(Lower(type))} needs one to turn"));
            if (thrust is { } push)
                whole &= Thrusters(push, massKg, reasons);
        }
        whole &= Power(blocks, reasons);

        string weight = Weight(massKg, reasons, rules, weightAim, ref whole);
        bool armoured = Armoured(blocks, reasons, rules);
        string weapons = Weapons(blocks, reasons, false);
        int antennas = Count(blocks, LargeAntenna);
        if (antennas > 0) Add(reasons, "Large antenna", antennas, "radar");

        // The last word is what it is, the one before it what it does: welding vehicle, mining aircraft.
        int welders = Count(blocks, Welder), grinders = Count(blocks, Grinder), drills = Count(blocks, Drill) + Count(blocks, Pump);
        if (welders > 0) Add(reasons, "Welder", welders, "welding");
        if (grinders > 0) Add(reasons, "Grinder", grinders, welders > 0 ? "" : "grinding");
        if (drills > 0) Add(reasons, "Drill", drills, welders + grinders > 0 ? "" : "mining");
        bool carries = Carries(blocks, reasons, rules);
        string last = (welders > 0 ? "welding " : grinders > 0 ? "grinding " : drills > 0 ? "mining " : carries ? "transport " : "") + Lower(type ?? "unit");
        string title = Upper(weight + (armoured ? " armoured" : "") + (antennas > 0 ? " radar" : "") + (weapons == "" ? "" : " " + weapons) + " " + last);
        string group = type switch { Vehicle => "Vehicles", Aircraft => "Aircraft", IonCraft => IonCraft, _ => "Spacecraft" };
        return new Classification(whole ? title : type == null ? "Unfinished unit" : $"Unfinished: {Lower(title)}", false, whole, reasons, group);
    }

    /// <summary>What flies needs thrusters to every side. Lift that is too weak is only a warning: in space it does not matter.</summary>
    /// <returns>False when a side has none.</returns>
    public static bool Thrusters(Thrust push, float massKg, List<ReasonLine> reasons)
    {
        var none = new[] { ("up", push.Up), ("down", push.Down), ("forward", push.Forward), ("back", push.Back), ("left", push.Left), ("right", push.Right) }
            .Where(side => side.Item2 <= 0).Select(side => side.Item1).ToArray();
        if (none.Length > 0)
            reasons.Add(new ReasonLine(LineState.Missing, "Thrusters to every side", 0, $"nothing pushes it {string.Join(", ", none)}"));
        double lifts = push.LiftAtGround / G / 1000, weighs = massKg / 1000.0, loaded = (massKg + push.CargoKg) / 1000;
        if (push.Up > 0 && lifts < weighs)
            reasons.Add(new ReasonLine(LineState.Wrong, "Too heavy to lift off", 0, $"the thrusters pointing down lift {lifts:0.#} t near the ground, it weighs {weighs:0.#} t"));
        else if (push.Up > 0 && push.CargoKg > 0 && lifts < loaded)
            reasons.Add(new ReasonLine(LineState.Wrong, "Too heavy when loaded", 0, $"with full containers it weighs {loaded:0.#} t, the thrusters pointing down lift {lifts:0.#} t near the ground"));
        return none.Length == 0;
    }

    /// <summary>Whether it is a transport: one big container, several medium ones, or seats for passengers.</summary>
    private static bool Carries(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons, RuleSettings rules)
    {
        int Containers(float from, float to) => blocks.Where(b => (Is(b, Cargo) || Is(b, LiquidContainer)) && b.SizeMetres >= from && b.SizeMetres < to).Sum(b => b.Count);
        int medium = Containers(rules.MediumContainerMetres, rules.BigContainerMetres), big = Containers(rules.BigContainerMetres, float.MaxValue), seats = Count(blocks, Seat);
        bool cargo = big > 0 || medium >= rules.TransportContainers, people = seats >= rules.TransportSeats;
        if (big > 0) Add(reasons, "Big container", big, "transport");
        if (medium > 0) Add(reasons, "Medium container", medium, cargo ? "transport" : $"{rules.TransportContainers} make a transport");
        if (seats > 0) Add(reasons, "Passenger seat", seats, $"carries {seats} {(seats == 1 ? "person" : "people")}");
        return cargo || people;
    }

    // ------------------------------------------------------------------ both

    /// <param name="aim">The class it should have, null for any.</param>
    private static string Weight(float massKg, List<ReasonLine> reasons, RuleSettings rules, string? aim, ref bool whole)
    {
        float[] from = { 0, rules.MediumFromKg, rules.HeavyFromKg, rules.GiantFromKg, rules.ColossalFromKg };
        int now = Array.FindLastIndex(from, m => massKg >= m), wanted = Array.IndexOf(Weights, aim);
        string weight = Weights[Math.Max(now, 0)], text = $"Weight {Tons(massKg)} t";
        if (wanted < 0)
        {
            reasons.Add(new ReasonLine(LineState.Info, text, 0, weight));
            return weight;
        }
        whole &= wanted == now;
        string range = wanted == 0 ? $"under {Tons(from[1])} t" : wanted == from.Length - 1 ? $"{Tons(from[wanted])} t and more" : $"{Tons(from[wanted])} to {Tons(from[wanted + 1])} t";
        reasons.Add(new ReasonLine(wanted == now ? LineState.Counts : LineState.Wrong, text, 0, $"{aim} is {range}"));
        return Weights[wanted];
    }

    private static string Tons(float kg) => FormattableString.Invariant($"{kg / 1000f:0.#}");

    private static bool Armoured(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons, RuleSettings rules)
    {
        int heavy = blocks.Where(b => b.Name.StartsWith("Armor", StringComparison.Ordinal) && b.Name.EndsWith("Heavy", StringComparison.Ordinal)).Sum(b => b.Count);
        if (heavy == 0 || heavy < rules.ArmouredBlocks)
            return false;
        Add(reasons, "Heavy armour", heavy, "armoured");
        return true;
    }

    /// <summary>What a turret building is called after: "Autocannon", "Gatling and rocket", or "" without any.</summary>
    private static string Turrets(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons)
    {
        var has = new List<string>();
        foreach (var (key, block, called) in new[] { (InteriorTurret, "Interior turret", "autocannon"), (GatlingTurret, "Gatling turret", "gatling"), (RocketTurret, "Rocket turret", "rocket") })
            if (Count(blocks, key) is > 0 and var n)
            {
                Add(reasons, block, n, called);
                has.Add(called);
            }
        if (has.Count == 0)
        {
            reasons.Add(new ReasonLine(LineState.Missing, "Turret", 0, "this building needs one: interior, gatling or rocket"));
            return "";
        }
        return has.Count < 2 ? Upper(string.Concat(has)) : Upper($"{string.Join(", ", has.SkipLast(1))} and {has[^1]}");
    }

    /// <summary>Returns "defensive" for a building, "attack" or "armed" for a unit, or "".</summary>
    private static string Weapons(IReadOnlyList<BlockTally> blocks, List<ReasonLine> reasons, bool building)
    {
        int interior = Count(blocks, InteriorTurret), gatling = Count(blocks, GatlingTurret), rocket = Count(blocks, RocketTurret);
        if (gatling > 0) Add(reasons, "Gatling turret", gatling, building ? "defensive" : "attack");
        if (rocket > 0) Add(reasons, "Rocket turret", rocket, building ? "defensive" : "attack");
        if (interior > 0) Add(reasons, "Interior turret", interior, building ? "defensive" : "armed");
        // A building can't aim with weapons that are fixed to it.
        int cannons = building ? 0 : Count(blocks, GatlingCannon), launchers = building ? 0 : Count(blocks, RocketLauncher);
        if (cannons > 0) Add(reasons, "Gatling cannon", cannons, "attack");
        if (launchers > 0) Add(reasons, "Rocket launcher", launchers, "attack");
        return gatling + rocket + interior + cannons + launchers == 0 ? "" : building ? "defensive" : gatling + rocket + cannons + launchers > 0 ? "attack" : "armed";
    }

    // ------------------------------------------------------------------ helpers

    public static string People(int count) => count == 1 ? "1 person" : $"{count} people";

    private static void Add(List<ReasonLine> reasons, string block, int count, string role) =>
        reasons.Add(new ReasonLine(LineState.Counts, block, count, role));

    /// <summary>How many people live on a grid with these blocks: one for every bed.</summary>
    /// <summary>The tool blocks it can work with.</summary>
    /// <summary>How many wheels: a landed craft drives on them.</summary>
    public static int Wheels(IReadOnlyList<BlockTally> blocks) => Count(blocks, Wheel);

    public static int Welders(IReadOnlyList<BlockTally> blocks) => Count(blocks, Welder);
    public static int Grinders(IReadOnlyList<BlockTally> blocks) => Count(blocks, Grinder);
    public static int Drills(IReadOnlyList<BlockTally> blocks) => Count(blocks, Drill);
    public static int Pumps(IReadOnlyList<BlockTally> blocks) => Count(blocks, Pump);

    public static int People(IReadOnlyList<BlockTally> blocks) => Count(blocks, Bed);

    public static bool SunOrWind(string name) => name is Solar or Wind;

    /// <summary>Holds goods for others, solid or liquid.</summary>
    public static bool IsContainer(string name) => name is Cargo or LiquidContainer;
    public static bool IsWelder(string name) => name == Welder;
    /// <summary>For a passenger. Nobody steers from it, though to the game every seat is a cockpit.</summary>
    public static bool IsSeat(string name) => name == Seat;
    public static bool IsGrinder(string name) => name == Grinder;
    public static bool IsDrill(string name) => name is Drill or Pump;

    /// <summary>Blocks without which nothing moves, besides wheels, thrusters and gyroscopes.</summary>
    public static bool Drives(string name) => name is Atmo or Hydro or Ion or Gyro or Wheel or Battery or Reactor;

    /// <summary>Blocks that count for a mining station even when they hang on its pistons.</summary>
    public static bool Digs(string name) => name is Drill or Piston or Pump;

    /// <summary>Whether looking for a hanging drill is worth it.</summary>
    public static bool MayMine(IReadOnlyList<BlockTally> blocks) => Count(blocks, Detector) > 0;

    /// <summary>From this size on an antenna is a large one. The game has one of 1.5 and one of 12.5 metres.</summary>
    private const float AntennaFrom = 5;

    private static int Count(IReadOnlyList<BlockTally> blocks, string key) => blocks.Where(b => Is(b, key)).Sum(b => b.Count);

    // The coffee machine has its size in its name.
    private static bool Is(BlockTally b, string key) => key == LargeAntenna ? b.SizeMetres >= AntennaFrom && string.Equals(b.Name, Antenna, StringComparison.OrdinalIgnoreCase)
        : key == Coffee ? b.Name.StartsWith(key, StringComparison.OrdinalIgnoreCase)
        : string.Equals(b.Name, key, StringComparison.OrdinalIgnoreCase);

    private static string An(string word) => ("aeiou".Contains(word[0]) || Formula(word) ? "an " : "a ") + word;
    /// <summary>"O2..." and "H2..." keep their capital.</summary>
    private static bool Formula(string s) => s.Length > 1 && char.IsDigit(s[1]);
    private static string Lower(string s) => Formula(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
    private static string Upper(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}
