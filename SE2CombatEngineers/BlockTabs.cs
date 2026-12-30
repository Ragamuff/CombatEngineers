namespace SE2CombatEngineers;

/// <summary>Where a block is found in the editor. Mostly as in the game's build menu, with a few moved together.</summary>
public static class BlockTabs
{
    public const string Living = "Living quarters", Command = "Command and control";

    /// <summary>In the order they are shown; what every building needs comes first.</summary>
    private static readonly string[] LivingBlocks =
    {
        "Bed", "Toilet", "Shower", GridRules.CloningMachine, GridRules.BigCloningMachine, "Sink", "Kitchen", "Table", "Seat", "Locker", "CoffeeMaker50", "Laptop50", "TrashBin75", "Barrel",
    };

    /// <summary>The game's name key of the category a block is shown in instead of its own, or null.</summary>
    public static string? Moved(string block) => block switch
    {
        GridRules.ConnectorBlock or GridRules.LiquidConnector or GridRules.StorageManager => "LogisticsCategoryName",
        GridRules.PowerConnector or GridRules.Boiler or GridRules.SteamGenerator or GridRules.ContainerReactor or GridRules.BigReactor => "EnergyCategoryName",
        GridRules.ResearchModule or GridRules.GarageModule or GridRules.HangarModule or GridRules.SpacecraftModule or GridRules.SpaceDockModule => "ProductionCategoryName",
        _ => null,
    };

    /// <param name="block">The game's name key of the block.</param>
    /// <param name="category">The game's name key of its category.</param>
    /// <param name="shown">What the game calls that category.</param>
    public static string Of(string block, string category, string shown) =>
        Array.IndexOf(LivingBlocks, block) >= 0 || category == "EntrancesCategoryName" ? Living
        : category is "ControlCategoryName" or "CommunicationCategoryName" ? Command
        : shown;

    /// <summary>For sorting within a tab; equal ones keep the game's order.</summary>
    /// <summary>The name shown for a kind of block: the game's connector and conveyors are for solid goods, so they say "Cargo", beside the liquid ones.</summary>
    public static string Shown(string block, string text)
    {
        if (text.Length == 0 || text.Contains("Cargo", StringComparison.OrdinalIgnoreCase) || text.Contains("Liquid", StringComparison.OrdinalIgnoreCase))
            return text;
        if (block == GridRules.ConnectorBlock || block.StartsWith("Conveyor", StringComparison.Ordinal) || block.Contains("InsertConveyor", StringComparison.Ordinal))
            return "Cargo " + char.ToLowerInvariant(text[0]) + text[1..];
        return text;
    }

    public static int Rank(string block) => Array.IndexOf(LivingBlocks, block) is >= 0 and var i ? i : LivingBlocks.Length;
}