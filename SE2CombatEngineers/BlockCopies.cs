using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SE2CombatEngineers;

/// <summary>What a new block does differently from the one it is made from.</summary>
public enum BlockRole
{
    Pipe, Connector, Container, Engine, Power, Cloning, Furnace,
    /// <summary>A drill that only gets water and oil.</summary>
    Pump,
    /// <summary>No block: the second inventory of a furnace, where its steel comes out.</summary>
    FurnaceOutput,
    /// <summary>The boiler as it is now: a smelter whose only recipe makes steam out of water and coal.</summary>
    Boiler,
    /// <summary>No block: the second inventory of a boiler, where its steam comes out.</summary>
    BoilerOutput,
    /// <summary>Makes oxygen and hydrogen out of ice or water.</summary>
    Gas,
    /// <summary>Keeps oxygen or hydrogen. Only liquid conveyors fit it.</summary>
    Tank,
    /// <summary>Burns uranium like the game's own, but needs water as well.</summary>
    Reactor,
    /// <summary>Writes research notes. All its openings are for solids.</summary>
    Research,
    /// <summary>What a garage, hangar, spaceport or space dock is known by. It makes nothing.</summary>
    Module,
}

/// <summary>A new block made from one of the game's own.</summary>
/// <param name="Binding">The game's definition that stands for the whole block. All other files of the block lie next to it.</param>
/// <param name="Kind">The entry of the game's build menu the original belongs to.</param>
/// <param name="SolidPorts">Names of the openings that stay as they are and take the game's own conveyors.</param>
public sealed record BlockCopy(string Name, Guid Binding, Guid Kind, BlockRole Role, params string[] SolidPorts)
{
    // Two blocks are made from the same one of the game, or from two sizes of it, and each has its own entry.
    public Guid NewKind => BlockCopies.NewId(Kind, Role == BlockRole.Module || Name is GridRules.StorageManager or GridRules.ResearchModule or GridRules.GasGenerator or GridRules.ContainerReactor or GridRules.BigReactor ? Name : "kind");
    public Guid NewBinding => BlockCopies.NewId(Binding, Name);
    /// <summary>A small opening for liquids where the original has none: made from a large one, that many metres beside it. Zero: in its place.</summary>
    public (string Of, double X, double Z)? Small { get; init; }
}

/// <summary>
/// Makes new blocks by copying all definitions of a block of the game and changing a few values. They share
/// the models of the original. Works on the text of the files; nothing on disk is changed.
/// </summary>
public static class BlockCopies
{
    /// <summary>An item like the plates and grids.</summary>
    public static readonly Guid Steam = new("5e20c0de-57ea-4000-8000-000000000001");
    public static readonly Guid PlateItem = new("292eba9e-e5f8-4951-8038-e476a677b584");
    public static readonly Guid SmallConnector = new("d268b52a-8a64-4a04-be52-bcc5b5df800e"), LargeConnector = new("72ab3e89-f4f9-48bc-8045-97cd7b5d31a7");
    public static Guid Coal => OreDefinitions.Ores[0].Item;
    public static Guid Oil => OreDefinitions.Ores[1].Item;
    public static Guid Water => OreDefinitions.Ores[2].Item;
    private static readonly Guid IceItem = OreDefinitions.IceItem;

    // The server side of the small antenna, and the part in it that broadcasts.
    private static readonly Guid AntennaServer = new("0068e82e-91d7-4222-b0b0-ad6d3e247a5b"), AntennaPart = new("764c9440-825a-432b-93fe-41c125d69969");

    /// <summary>What the high furnace makes, the list it is the only entry of, and the game's definitions both are made from.</summary>
    public static readonly Guid SteelRecipe = new("5e20c0de-57ea-4000-8000-000000000002"), PlateRecipe = new("eaf91378-721f-49a7-b1d4-e0823c79e56b");
    /// <summary>The high furnace's tubes, the item, the smelter's recipe for it, and the list of what the smelter makes.</summary>
    public static readonly Guid TubeRecipe = new("5e20c0de-57ea-4000-8000-000000000004"), TubeItem = new("b4216d5c-5c05-4788-a737-e6cd42c9f635"), SmelterTubeRecipe = new("49505151-2b85-4760-9106-3cc243ce6d3e"),
        SmelterRecipes = new("6eb93391-f5d2-4dea-bd23-512e8f3344cb");
    public static readonly Guid IronOre = new("cb651320-76fb-413d-bdde-c46f35b7180d");
    /// <summary>What the boiler makes, and the boiler of before, a reactor, that is only kept for the worlds and designs that have it.</summary>
    public static readonly Guid SteamRecipe = new("5e20c0de-57ea-4000-8000-000000000003");
    private static readonly Guid SmelterInput = new("ab0b042c-5b31-452a-9eb8-a1bf52f0d8c8");
    /// <summary>One batch of steam: as much steam as water, a unit of coal for every 40, 20 a second.</summary>
    public const int SteamWater = 40, SteamCoal = 1, SteamTicks = 20_000_000;
    public const double SteamSeconds = SteamTicks / 1e7;
    private static readonly Guid RefineryInput = new("1287ce51-d838-446a-88ee-588f3abe9850");

    /// <summary>One steel plate: ore and coal in (1 kg each), the plate out (35 kg, so nothing comes from nowhere), and how long it takes: 0.2 s, in ten millionths of a second. The coal is its fuel as well; electricity, in kW, only drives the blower.</summary>
    public const int SteelIron = 35, SteelCoal = 10, SteelTicks = 2_000_000, FurnacePower = 200;
    /// <summary>The same for one steel tube of 5 kg.</summary>
    public const int TubeIron = 4, TubeCoal = 2, TubeTicks = 2_000_000;

    /// <summary>Litres of hydrogen out of one unit of ice or water, and half as much oxygen: ten times what the game gives, whose ice comes by the ton. As many units a second at most.</summary>
    public const int HydrogenOfWater = 40, WaterPerSecond = 22;

    /// <summary>What the steam generator makes: kW at full load, and kJ out of one unit of steam.</summary>
    public const int EnginePower = 2000, EnergyOfSteam = 500;

    /// <summary>
    /// The game only joins two conveyor openings of exactly the same size. Those for liquids are one percent
    /// larger, so they fit each other and nothing else.
    /// </summary>
    public const double LiquidPort = 1.01;
    /// <summary>What the name of a second opening for liquids, in the same place as one for solids, ends with.</summary>
    public const string LiquidTwin = "Liquid";

    public static readonly BlockCopy[] All =
    {
        Pipe("straight", "c3a04a1e-e5d2-433a-8bcb-b69c2595d741", "23ee109d-a3df-4716-bdc2-38b0cf97242e"),
        Pipe("straight", "735dcdcf-0e9b-4044-a859-c1bfc5b3b7e7", "23b640ab-15de-4ed4-ab2d-9ab5835800bb"),
        Pipe("curve", "b2bbfc4b-d9ce-4890-8c08-1c2496927d7c", "688e06af-e4ca-46de-9cc2-5becf68ef45a"),
        Pipe("curve", "3523023a-0baf-4de1-8e7c-6a00fb9a4f37", "9db7b498-a93f-4af1-a84f-a07d713c9b38"),
        Pipe("T", "12fd511a-a210-482e-92a8-d321dbc2abce", "4a21cad3-bc97-4cfe-ac62-01cbf5f67694"),
        Pipe("T", "a98dd55a-ee8d-4273-9ed3-c532023aa7d9", "26eb5c6c-e166-44dc-8309-e256a7a7d10f"),
        Pipe("cross", "c04cbe6e-298e-4c34-8a7b-48e283ea4fb8", "12ea3c39-28e4-4e82-ae37-68d4cb9d16ce"),
        Pipe("cross", "b8ef8778-f0a9-4178-8f9e-45c66c4dea12", "64a7c995-0e05-42af-b55e-00330861200a"),
        Pipe("node", "2a6b8dbf-e952-464f-afeb-2dfef79e2f8f", "69608a4e-b212-4517-83fd-77cc3ac3ba28"),
        Pipe("node", "a9a52087-f4b2-4d91-bd9e-9b377921f5df", "83b65b40-dcd3-4ac7-92b7-a3b011ca61db"),
        Pipe("slice", "2af9652f-3cc5-4adf-8a4d-41cbc1668a84", "4047c031-7fe0-4c10-a688-773718bddaba"),
        Pipe("slice", "097d41c7-5d7a-4e77-82ec-bf2436944038", "d03f77c8-5821-4fce-9685-0620424e8bba"),
        Pipe("short", "4f66d270-73cd-4249-a0de-e6a06d0420f7", "06ad0dd8-f803-4da9-82ff-d9d367b1a869"),
        Pipe("adaptor", "bad4306b-b5f7-4e10-9799-aa457b342c81", "70342282-3666-47da-a240-fe5d5b644aad"),
        Pipe("end", "459f6798-7193-4225-86e0-4ba2503e117f", "b99381b9-7254-485e-af82-ab19e7a89fcb"),
        new(GridRules.LiquidConnector, new("75aa437c-b939-43ce-b74c-3b047c42d02e"), new("2a10a870-50cd-403c-ae16-810d35a9cad8"), BlockRole.Connector),
        new(GridRules.LiquidConnector, new("3f857609-710a-4e76-869a-0385dbe34dd1"), new("2a10a870-50cd-403c-ae16-810d35a9cad8"), BlockRole.Connector),
        // Two of the openings take both kinds of conveyors: pumps used to fit solid ones only, and stations were built that way.
        new(GridRules.LiquidContainer, new("bb9dc70d-48b6-4feb-8130-01d381d5f9e7"), new("39699122-1fe4-4ed4-a9e2-9f2797067398"), BlockRole.Container, "ConveyorLeft", "ConveyorRight"),
        new(GridRules.LiquidContainer, new("9ad45b0c-3510-4d51-8388-63d2bae61f0b"), new("39699122-1fe4-4ed4-a9e2-9f2797067398"), BlockRole.Container, "ConveyorTop", "ConveyorBottom"),
        new(GridRules.LiquidContainer, new("631c792d-1b99-4151-9bec-3bfc5b41dd40"), new("39699122-1fe4-4ed4-a9e2-9f2797067398"), BlockRole.Container, "ConveyorTop", "ConveyorBottom"),

        // The smelter's body: the large openings left and right and the small one on top take solid conveyors, the large one at the back and the small one below liquid ones.
        new(GridRules.Boiler, new("5ad2c8db-0e3b-4879-b4f8-ebe87d702eed"), new("781de383-e433-417d-a0f7-7880072f3263"), BlockRole.Boiler, "ConveyorLarge_Right01", "ConveyorSmall_Top01"),
        new(GridRules.SteamGenerator, new("c1c1976b-adf1-4ba9-998d-bf2cf68381b9"), new("d4dccb3f-2cce-4ce0-ab8d-381842a0b5c8"), BlockRole.Engine),
        new(GridRules.PowerConnector, new("e8970f0e-7e00-496c-a255-46905701924a"), new("ae7e1298-44b9-4144-bc83-bc0877c39b17"), BlockRole.Power),
        new(GridRules.CloningMachine, new("daee164d-9abc-4bfb-aac2-2af684e17313"), new("ad57103d-1c7b-43c3-9d88-310c9bce05cc"), BlockRole.Cloning, "ConveyorTop01", "ConveyorLeft01"),
        new(GridRules.StorageManager, new("daee164d-9abc-4bfb-aac2-2af684e17313"), new("ad57103d-1c7b-43c3-9d88-310c9bce05cc"), BlockRole.Cloning, "ConveyorTop01", "ConveyorLeft01"),
        new(GridRules.ResearchModule, new("daee164d-9abc-4bfb-aac2-2af684e17313"), new("ad57103d-1c7b-43c3-9d88-310c9bce05cc"), BlockRole.Research, "ConveyorTop01", "ConveyorLeft01"),
        // It has only three openings, all large.
        new(GridRules.BigCloningMachine, new("2f92f573-38ff-44db-82ba-0f5270b95eec"), new("ba549b1f-54fe-46f9-aa2c-e759395f80d8"), BlockRole.Cloning, "ConveyorLeft01", "ConveyorBack01"),
        // Of its five openings the large one below and the small one on the left are for liquids.
        new(GridRules.GasGenerator, new("c1c1976b-adf1-4ba9-998d-bf2cf68381b9"), new("d4dccb3f-2cce-4ce0-ab8d-381842a0b5c8"), BlockRole.Gas, "ConveyorTop", "ConveyorBack", "ConveyorRight"),
        new(GridRules.OxygenTank, new("61d3d224-c6a3-4632-841f-2e4a3cce6ae2"), new("4ecfaced-4ce4-4c37-9f66-f43cd6f04a93"), BlockRole.Tank),
        new(GridRules.HydrogenTank, new("dcbe6c04-6e33-4c89-a845-1e4ba90da5d0"), new("fa4b36a2-d96c-44cd-bf75-fdf67289e400"), BlockRole.Tank),
        new(GridRules.HydrogenTank, new("a4be730e-b2e6-40b1-9453-d977adbe31ce"), new("fa4b36a2-d96c-44cd-bf75-fdf67289e400"), BlockRole.Tank),
        new(GridRules.HydrogenTank, new("f8ea2d43-73b6-4a9f-b502-c7355f0eceb7"), new("fa4b36a2-d96c-44cd-bf75-fdf67289e400"), BlockRole.Tank),
        // The refinery's body. All its openings are the game's own: ore and coal come through solid conveyors.
        new(GridRules.HighFurnace, new("6d4d6adb-bd30-4b28-905e-7c357be6c26c"), new("7487a403-543f-445f-b9d6-d06d8ed27a47"), BlockRole.Furnace),
        // The game's drills, both sizes. They look the same; the plugin only lets them get water and oil. All their openings are for liquids.
        new(GridRules.Pump, new("d6c5a8c6-605a-4bfa-9c20-fb8af4710e5c"), new("e210cab6-1b79-4c6f-b656-6530db566866"), BlockRole.Pump),
        new(GridRules.Pump, new("51399829-d2a9-4598-b94a-284700e18bfe"), new("e210cab6-1b79-4c6f-b656-6530db566866"), BlockRole.Pump),
        // Two sizes of the game's reactor, each a block of its own: uranium goes in on top, water at the back and below.
        new(GridRules.ContainerReactor, new("55da49bd-bf40-4ed7-b24f-d71183ed470e"), new("47df8385-d76d-4136-84eb-ec9108c5a09c"), BlockRole.Reactor, "ConveyorTop01"),
        new(GridRules.BigReactor, new("e58a0e76-c37c-4410-828d-19abc294eccb"), new("47df8385-d76d-4136-84eb-ec9108c5a09c"), BlockRole.Reactor, "LargeConveyor_Top_01"),
        // The bodies of smelter, assembler, refinery and fabricator. One large and one small opening are for liquids: below, only the smelter has its large one on the right.
        new(GridRules.GarageModule, new("5ad2c8db-0e3b-4879-b4f8-ebe87d702eed"), new("781de383-e433-417d-a0f7-7880072f3263"), BlockRole.Module, "ConveyorLarge_Left01", "ConveyorLarge_Back01", "ConveyorSmall_Top01"),
        new(GridRules.HangarModule, new("98462889-38d1-4047-ab58-3b282f6271ed"), new("a35d3e9c-a93b-4d95-b711-357ca1c66beb"), BlockRole.Module, "LargeConveyor_Front_01", "LargeConveyor_Back_01", "LargeConveyor_Right_01", "LargeConveyor_Left_01", "LargeConveyor_Top_01")
            { Small = ("LargeConveyor_Bottom_01", 0, -2.5) },
        new(GridRules.SpacecraftModule, new("6d4d6adb-bd30-4b28-905e-7c357be6c26c"), new("7487a403-543f-445f-b9d6-d06d8ed27a47"), BlockRole.Module, "ConveyorRight", "ConveyorLeft", "ConveyorFront", "ConveyorBack", "ConveyorTop")
            { Small = ("ConveyorBottom", -2.5, -2.5) },
        new(GridRules.SpaceDockModule, new("8c730eaf-efc5-4212-aff9-bae51567606e"), new("99eb6da8-d60a-405e-b618-c665c868b3a5"), BlockRole.Module, "Conveyor01", "Conveyor02", "Conveyor03", "Conveyor04", "Conveyor05", "Conveyor06", "Conveyor07", "Conveyor08")
            { Small = ("Conveyor10", 0, 0) },
    };

    private static BlockCopy Pipe(string shape, string binding, string kind) => new($"{GridRules.LiquidConveyor} {shape}", new(binding), new(kind), BlockRole.Pipe);

    /// <summary>Always the same new id for the same original, so saved worlds and designs find the blocks again.</summary>
    public static Guid NewId(Guid of, string copy) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{of}|{copy}")).AsSpan(0, 16));

    /// <summary>The new id of the inventory of every size of a block, filled while the copies are made.</summary>
    public static readonly Dictionary<Guid, BlockRole> Inventories = new();
    /// <summary>What makes something out of an item and never does so for nothing, not even in a creative world.</summary>
    public static readonly HashSet<Guid> Burners = new();

    /// <summary>The copies of all files of one block. What lies elsewhere, like its recipe and its models, is shared.</summary>
    /// <param name="files">Id and text of every definition next to the block's own.</param>
    public static List<(Guid From, Guid To, string Text)> Copy(BlockCopy block, IReadOnlyDictionary<Guid, string> files)
    {
        if (!files.ContainsKey(block.Binding))
            throw new FormatException($"{block.Name}: its files are incomplete");
        var own = files.Where(f => !TypeOf(f.Value).EndsWith("RecipeDefinition", StringComparison.Ordinal) && TypeOf(f.Value) != "DummyTypeDefinition")
            .ToDictionary(f => f.Key, f => f.Value);
        var copies = new List<(Guid, Guid, string)>();
        // The power connector is an antenna without conveyors, and it must not send anything.
        bool named = false, sized = block.Role is BlockRole.Power or BlockRole.Furnace, melts = block.Role is not (BlockRole.Furnace or BlockRole.Boiler or BlockRole.Module), stored = false, silent = block.Role != BlockRole.Power, matched = silent;
        JsonNode? parts = null;
        (int Index, JsonNode Root)? prefab = null;
        foreach (var (id, text) in own)
        {
            string renamed = Regex.Replace(text, "[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}", m => own.ContainsKey(new Guid(m.Value)) ? NewId(new Guid(m.Value), block.Name).ToString() : m.Value);
            var root = JsonNode.Parse(renamed)!;
            var value = root["$Value"]!.AsObject();
            var to = NewId(id, block.Name);
            if (value["Guid"]?.GetValue<string>() != to.ToString())
                throw new FormatException($"{block.Name}: file {id} has another id");
            switch (TypeOf(text))
            {
                case "FunctionalBlockDefinition" or "PowerableBlockDefinition":
                    value["UIData"]!["Name"] = block.Name;
                    value["BlockKind"] = block.NewKind.ToString();
                    if (block.Role == BlockRole.Power)
                    {
                        value["ConsumedResource"]!["Amount"] = 1;
                        value["ConsumptionPriority"] = new JsonObject { ["Priority"] = 1 }; // what a centre uses for its people comes last
                    }
                    // Its fire is the coal. Even asking for no electricity, a block stands still where none can reach it. Null asks for nothing;
                    // left out, it would come from the template the block is filled in from.
                    // The steam generator likewise: it makes the electricity, it cannot wait for some to start.
                    if (block.Role is BlockRole.Boiler or BlockRole.Engine)
                        value["ConsumedResource"] = null;
                    named = true;
                    break;
                case "EntityCompositeDefinition" when block.Role == BlockRole.Power && value["Guid"]!.GetValue<string>() == NewId(AntennaServer, block.Name).ToString():
                    value["Components"]!["Removed"] = Ids(AntennaPart);
                    parts = value["Components"]!["Keys"]!.DeepClone();
                    value["TagSlots"] = new JsonObject { ["$DeltaEncoded"] = true, ["RemovedKeys"] = new JsonArray("AntennaComponent"), ["ModifiedKeys"] = new JsonArray() };
                    silent = true;
                    break;
                // The prefab has its own list of the same parts. The game refuses every world if the two differ.
                case "PrefabDefinition" when block.Role == BlockRole.Power && value["_entity"]!["Definition"]!.GetValue<string>() == NewId(AntennaServer, block.Name).ToString():
                    prefab = (copies.Count, root);
                    break;
                case "ItemRecipesDefinition" when block.Role == BlockRole.Furnace:
                    value["Recipes"] = new JsonArray(new[] { SteelRecipe, TubeRecipe }.Select(r => (JsonNode)new JsonObject { ["Key"] = NewId(r, "entry").ToString(), ["Value"] = r.ToString() }).ToArray());
                    melts = true;
                    break;
                case "ItemRecipesDefinition" when block.Role == BlockRole.Module:
                    value["Recipes"] = new JsonArray();
                    melts = true;
                    break;
                case "InventoryDefinition" when block.Role == BlockRole.Module:
                    Inventories[to] = block.Role; // so nothing takes it for a machine
                    break;
                case "ItemConverterDefinition" when block.Role == BlockRole.Furnace:
                    value["ConsumedResource"] = FurnacePower;
                    break;
                // Its fire is the coal: it needs no electricity.
                case "ItemRecipesDefinition" when block.Role == BlockRole.Boiler:
                    value["Recipes"] = new JsonArray(new JsonObject { ["Key"] = NewId(SteamRecipe, "entry").ToString(), ["Value"] = SteamRecipe.ToString() });
                    melts = true;
                    break;
                case "ItemConverterDefinition" when block.Role == BlockRole.Boiler:
                    value["ConsumedResource"] = 0;
                    break;
                case "InventoryDefinition" when block.Role == BlockRole.Boiler:
                    bool takes = id == SmelterInput;
                    value["WhitelistedItems"] = new JsonObject { ["$DeltaEncoded"] = true, ["Removed"] = Ids(), ["Added"] = takes ? Ids(Coal, Water) : Ids(Steam) };
                    value["WhitelistedTypes"] = takes ? "Ore" : "Component";
                    Inventories[to] = takes ? BlockRole.Boiler : BlockRole.BoilerOutput;
                    stored |= takes;
                    break;
                case "InventoryDefinition" when block.Role == BlockRole.Furnace:
                    bool into = id == RefineryInput;
                    value["WhitelistedItems"] = new JsonObject { ["$DeltaEncoded"] = true, ["Removed"] = Ids(), ["Added"] = into ? Ids(IronOre, Coal) : Ids(PlateItem, TubeItem) };
                    // The kinds have to fit the recipe as well as the items do, or the game refuses every world.
                    value["WhitelistedTypes"] = into ? "Ore" : "Component";
                    Inventories[to] = into ? BlockRole.Furnace : BlockRole.FurnaceOutput;
                    stored |= into;
                    break;
                case "BlockModelComponentDefinition" when block.Role is not (BlockRole.Power or BlockRole.Furnace):
                    sized = Widen(value, block);
                    break;
                case "ConnectorDefinition" when block.Role == BlockRole.Connector:
                    value["ConnectorSize"] = NewId(new Guid(value["ConnectorSize"]!.GetValue<string>()), "liquid").ToString();
                    break;
                case "InventoryDefinition" when block.Role == BlockRole.Gas:
                    value["WhitelistedItems"] = new JsonObject { ["$DeltaEncoded"] = true, ["Removed"] = Ids(), ["Added"] = Ids(IceItem, Water) };
                    value["WhitelistedTypes"] = "PresetAll";
                    Inventories[to] = block.Role;
                    stored = true;
                    break;
                case "InventoryDefinition" when block.Role == BlockRole.Reactor:
                    // It already lets in its own uranium, by its template or by a list like this.
                    if (value["WhitelistedItems"]?["Added"] is JsonArray fuels)
                        fuels.Add(Water.ToString());
                    else
                        value["WhitelistedItems"] = new JsonObject { ["$DeltaEncoded"] = true, ["Removed"] = Ids(), ["Added"] = Ids(Water) };
                    value["WhitelistedTypes"] = "PresetAll";
                    Inventories[to] = block.Role;
                    stored = true;
                    break;
                case "ResourceContainerDefinition" when block.Role == BlockRole.Tank:
                    value["InfiniteSourceInCreative"] = false; // our world counts as one
                    stored = true;
                    break;
                case "InventoryDefinition" when block.Role is BlockRole.Container or BlockRole.Engine:
                    // The templates of boiler and engine only let in their own fuel.
                    value["WhitelistedItems"] = new JsonObject
                    {
                        ["$DeltaEncoded"] = true,
                        ["Removed"] = Ids(),
                        ["Added"] = block.Role == BlockRole.Engine ? Ids(Steam, Water) : Ids(Water, Oil, Steam),
                    };
                    value["WhitelistedTypes"] = "PresetAll";
                    value["PreventStockpilingFromRemovingItems"] = block.Role != BlockRole.Container; // the plugin moves what they make
                    Inventories[to] = block.Role;
                    stored = true;
                    break;
                case "InventoryStockpileDefinition" when block.Role != BlockRole.Gas: // the game brings that its ice
                    value.Remove("Items"); // the plugin fetches what they need
                    value["FillRatioPull"] = null;
                    break;
                case "ItemToResourceConverterDefinition" when block.Role == BlockRole.Gas:
                    var gases = value["ResourcesProduced"]!["Changed"]!.AsArray();
                    if (gases.Count != 2)
                        throw new FormatException($"{block.Name}: it does not make two gases");
                    foreach (var (gas, share) in gases.Zip(new[] { 1, 2 }))
                        gas!["Value"]!["ConversionRate"] = HydrogenOfWater / share;
                    (value["ResourcesPerItem"], value["MaxItemsPerSecondConsumed"]) = (HydrogenOfWater, WaterPerSecond);
                    Burners.Add(to);
                    break;
                case "ItemToResourceConverterDefinition" when block.Role == BlockRole.Reactor:
                    // As much electricity out of its uranium as the game's, but the small one not as fast.
                    value["MaxResourceProduction"] = (int)(block.Name == GridRules.BigReactor ? SteamRules.BigReactorPower : SteamRules.ReactorPower);
                    Burners.Add(to);
                    break;
                case "ItemToResourceConverterDefinition":
                    root["$Value"] = Converter(to, block.Role);
                    Burners.Add(to);
                    break;
            }
            copies.Add((id, to, root.ToJsonString()));
        }
        if (parts != null && prefab is { } server)
        {
            if (server.Root["$Value"]!["_entity"]!["ObjectBuilders"] != null)
                throw new FormatException($"{block.Name}: its server prefab is not as expected");
            server.Root["$Value"]!["_entity"]!["ObjectBuilders"] = new JsonObject { ["$DeltaEncoded"] = true, ["Keys"] = parts, ["Changed"] = new JsonArray(), ["Removed"] = Ids(AntennaPart) };
            copies[server.Index] = copies[server.Index] with { Item3 = server.Root.ToJsonString() };
            matched = true;
        }
        if (!named || !sized || !silent || !matched || !melts || !stored && block.Role is BlockRole.Container or BlockRole.Engine or BlockRole.Furnace or BlockRole.Boiler or BlockRole.Gas or BlockRole.Tank or BlockRole.Reactor)
            throw new FormatException($"{block.Name}: its files are not as expected");
        return copies;
    }

    /// <summary>The steam generator burns steam like a reactor does uranium.</summary>
    private static JsonObject Converter(Guid id, BlockRole role) => new()
    {
        ["Guid"] = id.ToString(),
        ["ItemConsumed"] = Steam.ToString(),
        ["MaxResourceProduction"] = EnginePower,
        ["ResourcesPerItem"] = EnergyOfSteam,
    };

    private static JsonArray Ids(params Guid[] ids) => new(ids.Select(i => (JsonNode)i.ToString()).ToArray());

    /// <summary>Makes the openings for liquids a little larger. False if there are none. The solid ones of containers get a second one for liquids in the same place.</summary>
    private static bool Widen(JsonObject model, BlockCopy block)
    {
        int liquid = 0, solid = 0;
        bool both = block.Role == BlockRole.Container;
        var twins = new List<JsonObject>();
        const double Little = 0.5; // metres
        // Either the whole list, or what changes against the template.
        foreach (var entry in (model["Dummies"] as JsonArray ?? model["Dummies"]?["Changed"] as JsonArray ?? new()))
        {
            if (entry!["Value"] is not JsonObject opening || opening["Type"]?.GetValue<string>() is not ("29d45e5b-2ddf-4ba5-9031-885260550947" or "e4203734-4c68-4490-a77e-7e299ad6839d"))
                continue;
            if (block.SolidPorts.Contains(opening["Name"]!.GetValue<string>()))
            {
                solid++;
                if (!both)
                    continue;
                opening = opening.DeepClone().AsObject();
                opening["Name"] = opening["Name"]!.GetValue<string>() + LiquidTwin;
                twins.Add(opening);
            }
            if (block.Small is { } small && small.Of == opening["Name"]!.GetValue<string>())
            {
                var one = small is { X: 0, Z: 0 } ? opening : opening.DeepClone().AsObject();
                foreach (string axis in new[] { "X", "Y" })
                    one["Scale"]![axis] = Math.Round(Little * LiquidPort, 5);
                liquid++;
                if (ReferenceEquals(one, opening))
                    continue;
                one["Name"] = small.Of + LiquidTwin;
                var place = one["Transform"]!["Transform"]!["Position"]!;
                (place["X"], place["Z"]) = (place["X"]!.GetValue<double>() + small.X, place["Z"]!.GetValue<double>() + small.Z);
                twins.Add(one);
            }
            foreach (string axis in new[] { "X", "Y" })
                opening["Scale"]![axis] = Math.Round(opening["Scale"]![axis]!.GetValue<double>() * LiquidPort, 5);
            liquid++;
        }
        foreach (var twin in twins)
        {
            string key = NewId(block.Binding, twin["Name"]!.GetValue<string>()).ToString();
            if (model["Dummies"] is JsonArray whole)
                whole.Add(new JsonObject { ["Key"] = key, ["Value"] = twin });
            else
            {
                var keys = model["Dummies"]!["Keys"]!.AsArray();
                model["Dummies"]!["Changed"]!.AsArray().Add(new JsonObject { ["Kind"] = "Insert", ["Index"] = keys.Count, ["Value"] = twin });
                keys.Add(key);
            }
        }
        return liquid > 0 && solid == block.SolidPorts.Length && (block.Role != BlockRole.Module || liquid == 2);
    }

    /// <summary>The entry of a new block in the build menu, next to the one it is made from.</summary>
    public static string Kind(string text, BlockCopy block)
    {
        var root = JsonNode.Parse(text)!;
        var value = root["$Value"]!;
        value["Guid"] = block.NewKind.ToString();
        value["Name"] = block.Name;
        value["Description"] = DescriptionOf(block);
        value["BlockGroups"]![0]!["Key"] = NewId(block.NewKind, "group").ToString();
        return root.ToJsonString();
    }

    public static string DescriptionOf(BlockCopy block) => block.Role switch
        {
            BlockRole.Pipe => "Carries water, oil, steam, oxygen and hydrogen. Fits liquid conveyors only.",
            BlockRole.Connector => "Passes water, oil, steam, oxygen and hydrogen on to another liquid connector.",
            BlockRole.Container => "Stores water, oil and steam. Blue conveyors fit every opening, all framed blue in the editor. Top and bottom (small one: left and right) also take yellow ones.",

            BlockRole.Boiler => $"Coal + water = steam, no electricity needed. Yellow conveyors: the small opening on top and the large one on the right. Blue conveyors: the others, framed blue in the editor. Anything goes through any opening.",
            BlockRole.Power => "Every building needs one. The cable tool of the command view (Power) runs cables between them that carry electricity.",
            BlockRole.Research => "Writes research notes, which are made of ore and parts and ordered with Production. It stands with 2 tube racks and 2 laptops in a building of its own. Yellow conveyors: the large opening on top and, seen from the front, the small one on the right, to a cargo container and connector. Blue conveyors: the large one below and the small one on the left, to a liquid container and connector. The blue ones are framed in the editor.",
            BlockRole.Cloning when block.Name == GridRules.StorageManager => "Every storage needs one, and no other building. Yellow conveyors: the large opening on top and, seen from the front, the small one on the right, to a cargo container and connector. Blue conveyors: the large one below and the small one on the left, to a liquid container and connector. The blue ones are framed in the editor.",
            BlockRole.Cloning => block.Name == GridRules.CloningMachine ? "Where new people come from. Every outpost, village and town needs one, and no other building. Yellow conveyors: the large opening on top and, seen from the front, the small one on the right, to a cargo container and connector. Blue conveyors: the large one below and the small one on the left, to a liquid container and connector." : "Where a lot of new people come from. Every city and mega-city needs one. Yellow conveyors: the openings at the back and, seen from the front, on the right, to a cargo container and connector. Blue conveyors: the one on the left, framed blue in the editor, to a liquid container and connector.",
            BlockRole.Pump => "Pumps water and oil up from below, where a drill gets nothing. A pumping station with one gets them into its liquid containers. Only blue conveyors fit its openings, framed blue in the editor.",
            BlockRole.Reactor => $"Turns {(block.Name == GridRules.BigReactor ? "enriched uranium, which a refinery makes," : "uranium ore")} into a lot of electricity, and needs water all the time: a unit a second for every MW. The only reactor for buildings, each in one of its own. Yellow conveyors: the opening on top, to a cargo container and connector. Blue conveyors: the ones at the back and below, framed blue in the editor, to a liquid container and connector.",
            BlockRole.Furnace => $"Makes steel plates and steel tubes from iron ore and coal, which is also its fuel. It only makes what is ordered with Production. {SteelIron} iron and {SteelCoal} coal make a plate, {TubeIron} iron and {TubeCoal} coal a tube. Bring everything with cargo conveyors. It needs {FurnacePower} kW of electricity.",
            BlockRole.Gas => $"Makes hydrogen and oxygen from ice or water, with a lot of electricity: {HydrogenOfWater} and {HydrogenOfWater / 2} litres from every unit. Yellow conveyors: the large openings on top and at the back and the small one on the right, to a cargo container and connector. Blue conveyors: the large one below and the small one on the left, framed blue in the editor, to a liquid container and connector; water comes in there and the gases go out.",
            BlockRole.Module => $"Every {block.Name switch { GridRules.GarageModule => "garage", GridRules.HangarModule => "hangar", GridRules.SpacecraftModule => "spaceport", _ => "space dock" }} needs one, and no other building. It makes nothing itself. Blue conveyors: {(block.Name == GridRules.GarageModule ? "the large opening on the right and the small one below" : "the large and the small opening below")}, framed blue in the editor, to a liquid container and connector. One of them is enough. Yellow conveyors: any other opening, to a cargo container and connector.",
            BlockRole.Tank => $"Keeps {(block.Name == GridRules.OxygenTank ? "oxygen" : "hydrogen")} from O2/H2 generators. It only takes liquid conveyors, framed blue in the editor. An O2/H2 storage needs {(block.Name == GridRules.OxygenTank ? "this and a tank for hydrogen" : "this and a tank for oxygen")}; the game's own tanks are for ships.",
            _ => "Turns steam into electricity. Only a little of the water comes back, a tenth; the rest goes up as vapour. It takes only liquids, through liquid conveyors.",
        };

    /// <summary>A copy of a definition that has nothing in it but its id: the sizes of connectors. Only equal ones dock.</summary>
    public static (Guid Id, string Text) ConnectorSize(Guid size, string text)
    {
        var id = NewId(size, "liquid");
        return (id, text.Replace(size.ToString(), id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Steam from the text of the steel plate.</summary>
    /// <summary>The liquids: only liquid containers, liquid connectors and the blocks that use them hold these.</summary>
    public static Guid[] Liquids => new[] { Water, Oil, Steam };

    /// <summary>An inventory of the game's cargo containers or connectors: it lets in every item but the liquids.</summary>
    public static string RefuseLiquids(string inventory, IEnumerable<Guid> items)
    {
        var root = JsonNode.Parse(inventory)!;
        root["$Value"]!["WhitelistedItems"] = new JsonObject { ["$DeltaEncoded"] = true, ["Removed"] = Ids(), ["Added"] = Ids(items.Except(Liquids).Distinct().OrderBy(i => i).ToArray()) };
        return root.ToJsonString();
    }

    public static string SteamItem(string plate)
    {
        var root = JsonNode.Parse(plate)!;
        var value = root["$Value"]!;
        value["Guid"] = Steam.ToString();
        value["DisplayName"] = "Steam";
        value["Icon"] = "{G}0bf6f362-ca47-43a1-bf28-9c23a42fd90b"; // the game's gas tank
        value["MassPerUnit"] = 1;
        value["VolumePerUnit"] = 0.001;
        value["Flags"] = "Stackable, Divisible"; // the game burns fractions of a unit
        return root.ToJsonString();
    }

    /// <summary>What a research module writes. The first kind has the id from when there was only one.</summary>
    public static readonly Guid[] Notes = Enumerable.Range(5, 5).Select(n => new Guid($"5e20c0de-57ea-4000-8000-{n:d12}")).ToArray();
    public static readonly Guid[] NotesRecipes = Enumerable.Range(11, 5).Select(n => new Guid($"5e20c0de-57ea-4000-8000-{n:d12}")).ToArray();

    /// <param name="mark">From 1 to 5.</param>
    public static string NotesName(int mark) => $"Research note Mk{mark}";

    /// <summary>What goes into a note. Every kind takes what the one before takes, and two rarer things.</summary>
    private static readonly (Guid Item, int Amount)[] NotesParts =
    {
        (Water, 10), (IronOre, 5), (Coal, 2),
        (PlateItem, 1), (new("942cffbd-9836-44a1-84e9-b10953ada571"), 1),                                   // lead bar
        (new("4fce2b3e-0b52-4dc1-84bb-5d82c0796078"), 1), (new("69839789-a548-4173-818b-521894e74091"), 1), // silver rod, magnesium bar
        (new("d92a5083-ff39-4fd9-a876-fef754d08c13"), 1), (new("25708e8a-c097-434c-96c2-56641fb0c3d1"), 1), // gold thread, titanium sheet
        (new("a97511dc-b3a9-4761-8249-7a48ab329e53"), 1), (new("677cc316-b5d8-4967-ad1e-712cf56295a6"), 1), // platinum electrode, enriched uranium
    };
    public static IReadOnlyList<(Guid Item, int Amount)> NotesTake(int mark) => NotesParts.Take(1 + 2 * mark).ToArray();

    /// <summary>Seconds a module writes at one.</summary>
    public static double NotesSeconds(int mark) => 4 + 2 * mark;

    /// <summary>Made from the text of the plates.</summary>
    public static string NotesItem(string plate, int mark)
    {
        var root = JsonNode.Parse(plate)!;
        var value = root["$Value"]!;
        value["Guid"] = Notes[mark - 1].ToString();
        value["DisplayName"] = NotesName(mark);
        value["Icon"] = "{G}4d4ab18b-8303-4fd4-9a46-df5a815c913a"; // the game's datapad
        value["MassPerUnit"] = 0.1;
        value["VolumePerUnit"] = 0.001;
        return root.ToJsonString();
    }

    /// <summary>How a note is made, from the text of the smelter's recipe for plates. No machine of the game has it; the plugin goes by it.</summary>
    public static string NotesRecipeText(string plates, int mark)
    {
        var root = JsonNode.Parse(plates)!;
        var value = root["$Value"]!;
        var id = NotesRecipes[mark - 1];
        value["Guid"] = id.ToString();
        value["TimeToConvert"] = (long)(NotesSeconds(mark) * 1e7);
        value["Inputs"] = new JsonArray(NotesTake(mark).Select((p, i) => (JsonNode)Entry($"in {i}", p.Item, p.Amount)).ToArray());
        value["Outputs"] = new JsonArray(Entry("note", Notes[mark - 1], 1));
        return root.ToJsonString();

        JsonObject Entry(string key, Guid item, int amount) =>
            new() { ["Key"] = NewId(id, key).ToString(), ["Value"] = new JsonObject { ["Item"] = item.ToString(), ["Amount"] = amount } };
    }

    /// <summary>How steel is made, from the text of the smelter's recipe for plates.</summary>
    public static string SteelRecipeText(string plates) => FurnaceRecipe(plates, SteelRecipe, PlateItem, SteelIron, SteelCoal, SteelTicks);

    /// <summary>How the high furnace makes tubes, from the same text.</summary>
    public static string TubeRecipeText(string plates) => FurnaceRecipe(plates, TubeRecipe, TubeItem, TubeIron, TubeCoal, TubeTicks);

    /// <summary>What the smelter makes, without plates and tubes: they are the high furnace's.</summary>
    public static string SmelterWithoutSteel(string list)
    {
        var root = JsonNode.Parse(list)!;
        var recipes = root["$Value"]!["Recipes"]!.AsArray();
        var steel = recipes.Where(r => new Guid(r!["Value"]!.GetValue<string>()) is var id && (id == PlateRecipe || id == SmelterTubeRecipe)).ToList();
        if (steel.Count != 2)
            throw new FormatException("the recipes of the smelter are not as expected");
        foreach (var recipe in steel)
            recipes.Remove(recipe);
        return root.ToJsonString();
    }

    private static string FurnaceRecipe(string plates, Guid recipe, Guid makes, int iron, int coal, int ticks)
    {
        var root = JsonNode.Parse(plates)!;
        var value = root["$Value"]!;
        value["Guid"] = recipe.ToString();
        value["TimeToConvert"] = ticks; // the original says 2000000, which is 0.2 s
        value["Inputs"] = coal > 0 ? new JsonArray(Entry("iron", IronOre, iron), Entry("coal", Coal, coal)) : new JsonArray(Entry("iron", IronOre, iron));
        // The game allows one recipe with a single output for each item, and refuses every world otherwise. The smelter
        // has that one for plates and for tubes, and welders use it, so here a second output of nothing stands beside the piece.
        value["Outputs"] = new JsonArray(Entry("steel 0", makes, 1), Entry("steel 1", makes, 0));
        return root.ToJsonString();

        JsonObject Entry(string key, Guid item, int amount) =>
            new() { ["Key"] = NewId(recipe, key).ToString(), ["Value"] = new JsonObject { ["Item"] = item.ToString(), ["Amount"] = amount } };
    }

    /// <summary>How steam is made, from the text of the smelter's recipe for plates.</summary>
    public static string SteamRecipeText(string plates)
    {
        var root = JsonNode.Parse(plates)!;
        var value = root["$Value"]!;
        value["Guid"] = SteamRecipe.ToString();
        value["TimeToConvert"] = SteamTicks;
        value["Inputs"] = new JsonArray(Entry("water", Water, SteamWater), Entry("coal", Coal, SteamCoal));
        value["Outputs"] = new JsonArray(Entry("steam", Steam, SteamWater));
        return root.ToJsonString();

        static JsonObject Entry(string key, Guid item, int amount) =>
            new() { ["Key"] = NewId(SteamRecipe, key).ToString(), ["Value"] = new JsonObject { ["Item"] = item.ToString(), ["Amount"] = amount } };
    }

    /// <summary>What lies on the ground when steam is thrown out.</summary>
    public static string ExtendDrops(string text)
    {
        var root = JsonNode.Parse(text)!;
        var prefabs = root["$Value"]!["ItemPrefabs"]!.AsObject();
        prefabs[Steam.ToString()] = prefabs[IceItem.ToString()]!.GetValue<string>();
        if (prefabs[PlateItem.ToString()] is { } plate)
            foreach (var note in Notes)
                prefabs[note.ToString()] = plate.GetValue<string>();
        ToolCopies.ExtendDrops(prefabs);
        return root.ToJsonString();
    }

    /// <summary>"PrefabDefinition" of "VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinitionObjectBuilder".</summary>
    public static string TypeOf(string text)
    {
        var type = Regex.Match(text, "\"\\$Type\"\\s*:\\s*\"([^\"]*)ObjectBuilder\"");
        return type.Success ? type.Groups[1].Value[(type.Groups[1].Value.LastIndexOf('.') + 1)..] : throw new FormatException("definition without a type");
    }
}
