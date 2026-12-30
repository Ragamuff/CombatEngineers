namespace SE2CombatEngineers;

/// <summary>
/// What the names and descriptions of this mode's blocks, items and ores read. The game looks every one up
/// among its texts, by the name that stands in the definition. It only has English ones.
/// </summary>
public static class ModeTexts
{
    private static Dictionary<string, string>? _all;

    public static IReadOnlyDictionary<string, string> All => _all ??= Make();

    /// <summary>What a block of ours is called on screen. Its key stays, so worlds and designs keep it.</summary>
    public static string Name(string key) => key switch
    {
        GridRules.SteamGenerator => "Steam generator",
        GridRules.SpacecraftModule => "Spaceport module",
        GridRules.OxygenTank => "Building O2 Tank",
        GridRules.HydrogenTank => "Building H2 Tank",
        GridRules.GasGenerator => "Building O2/H2 Generator",
        _ => key,
    };

    private static Dictionary<string, string> Make()
    {
        var texts = new Dictionary<string, string>();
        foreach (var block in BlockCopies.All)
        {
            texts[block.Name] = Name(block.Name);
            string description = BlockCopies.DescriptionOf(block);
            texts[description] = description;
        }
        foreach (var ore in OreDefinitions.Ores)
        {
            texts[ore.Name] = ore.Name;
            texts[ore.Name + "Ore"] = $"{ore.Name} ore";
        }
        texts["Steam"] = "Steam";
        for (int mark = 1; mark <= BlockCopies.Notes.Length; mark++)
            texts[BlockCopies.NotesName(mark)] = BlockCopies.NotesName(mark);
        return texts;
    }
}
