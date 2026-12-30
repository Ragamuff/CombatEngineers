using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SE2CombatEngineers;

/// <summary>
/// The hand pump: a copy of the game's hand drill, item and tool, with new ids. It digs the same way; the plugin
/// lets it get water and oil, which a drill does not. Works on the text of the files; nothing on disk is changed.
/// </summary>
public static class ToolCopies
{
    /// <summary>What the player reads, <see cref="ToolName"/> above the hotbar. <see cref="PumpSeed"/>: what its ids are made from, the same as ever, so saved worlds find it again.</summary>
    public const string PumpName = "Hand pump Mk1", ToolName = "Pump", PumpSeed = "Pump";

    /// <summary>The hand drill: what stands for the tool, the tool in hands, its item, and the item as it lies on the ground.</summary>
    public static readonly Guid DrillBinding = new("1649f318-f7af-4dd1-b33f-90716cdce05c"), DrillTool = new("13bef13e-8601-40c4-99f9-99bc7029d2a7"),
        DrillItem = new("0ad65a3f-1d03-4db5-bbed-7738b20b6eac"), DrillDropped = new("87d22794-399f-47da-af25-e3081150457f");

    /// <summary>The game's list of which item every tool comes from.</summary>
    public static readonly Guid Tools = new("e4de8d3f-b37e-4427-8fff-0e13a28ff3b7");

    /// <summary>The drill's tile in the tools of the G screen, which the hotbar takes its tools from; the starting body; the items nobody loses.</summary>
    public static readonly Guid DrillTile = new("eff2b71b-2aef-4915-a4c6-2d2e88285823"), StartingBody = new("94691a72-de5c-4ad8-ae6e-420d4049613f"),
        Essentials = new("d0ed6c94-7146-4d25-94ff-d12b5745c1de"), RifleItem = new("759a8207-9953-4b2d-bd78-8ec3d2e6fe8c"), WelderItem = new("c61a5156-5ff7-4ab5-85ef-4942c4cd47d8");

    public static Guid Pumped(Guid of) => BlockCopies.NewId(of, PumpSeed);
    public static Guid PumpTool => Pumped(DrillTool);
    public static Guid PumpItem => Pumped(DrillItem);

    /// <summary>Whether a file of the drill's folders belongs to the copy. Recipes and materials stay shared.</summary>
    public static bool Copied(string text) => BlockCopies.TypeOf(text) is var type && !type.EndsWith("RecipeDefinition", StringComparison.Ordinal) && type != "PBRMaterialDefinition";

    /// <param name="files">Id and text of every definition in the folders of the hand drill.</param>
    public static List<(Guid From, Guid To, string Text)> Copy(IReadOnlyDictionary<Guid, string> files)
    {
        if (!files.ContainsKey(DrillBinding) || !files.ContainsKey(DrillItem) || !files.ContainsKey(DrillTool))
            throw new FormatException("hand drill: its files are incomplete");
        var own = files.Where(f => Copied(f.Value)).ToDictionary(f => f.Key, f => f.Value);
        var copies = new List<(Guid, Guid, string)>();
        foreach (var (id, text) in own)
        {
            string renamed = Regex.Replace(text, "[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}", m => own.ContainsKey(new Guid(m.Value)) ? Pumped(new Guid(m.Value)).ToString() : m.Value);
            var root = JsonNode.Parse(renamed)!;
            if (id == DrillItem)
            {
                var value = root["$Value"]!;
                value["DisplayName"] = PumpName;
                value["Description"] = "Pumps water and oil up from below, where a drill gets nothing.";
                value["ShowDiscoveryFanfare"] = false;
            }
            if (BlockCopies.TypeOf(text) == "ToolComponentDefinition")
                root["$Value"]!["DisplayName"] = ToolName;
            copies.Add((id, Pumped(id), root.ToJsonString()));
        }
        return copies;
    }

    /// <summary>The game's list of tools, with the pump coming from its item.</summary>
    public static string ExtendTools(string text)
    {
        var root = JsonNode.Parse(text)!;
        var prefabs = root["$Value"]!["ItemPrefabs"]!.AsObject();
        if (prefabs[DrillTool.ToString()]?.GetValue<string>() != DrillItem.ToString())
            throw new FormatException("the list of tools is not as expected");
        prefabs[PumpTool.ToString()] = PumpItem.ToString();
        return root.ToJsonString();
    }

    /// <summary>A tile for the pump next to the drill's, so it can be put on the hotbar like the drill.</summary>
    public static (Guid Id, string Text) PumpTile(string drillTile)
    {
        var root = JsonNode.Parse(drillTile)!;
        var value = root["$Value"]!;
        if (value["ToolPrefab"]?.GetValue<string>() != DrillTool.ToString() || value["Subcategories"] is not JsonArray subs)
            throw new FormatException("the drill's tile is not as expected");
        var id = Pumped(DrillTile);
        value["Guid"] = id.ToString();
        value["Name"] = PumpName;
        value["Description"] = "Pumps water and oil up from below, where a drill gets nothing.";
        value["ToolPrefab"] = PumpTool.ToString();
        value["Order"] = (value["Order"]?.GetValue<int>() ?? 0) + 1;
        foreach (var sub in subs)
            sub!["Key"] = Pumped(new Guid(sub["Key"]!.GetValue<string>())).ToString();
        return (id, root.ToJsonString());
    }

    /// <summary>
    /// The body a player starts with: their bag holds the welder, grinder and drill. The rifle and the pump go in with them,
    /// so the commander has them from the start as the game's own tools, without being handed them afterwards.
    /// </summary>
    public static string ExtendStartingBag(string body)
    {
        var root = JsonNode.Parse(body)!;
        var bag = Bags(root).FirstOrDefault(items => items.Any(i => i?["Definition"]?.GetValue<string>() == WelderItem.ToString()))
            ?? throw new FormatException("the starting body has no bag with a welder");
        foreach (var item in new[] { RifleItem, PumpItem })
            if (!bag.Any(i => i?["Definition"]?.GetValue<string>() == item.ToString()))
                bag.Add(new JsonObject { ["Definition"] = item.ToString(), ["Amount"] = 1, ["MetaData"] = null });
        return root.ToJsonString();

        static IEnumerable<JsonArray> Bags(JsonNode? node)
        {
            if (node is JsonObject o)
            {
                if (o["$Type"]?.GetValue<string>()?.EndsWith(".InventoryObjectBuilder", StringComparison.Ordinal) == true && o["Items"] is JsonArray items)
                    yield return items;
                foreach (var (_, child) in o)
                    foreach (var found in Bags(child))
                        yield return found;
            }
            else if (node is JsonArray a)
                foreach (var child in a)
                    foreach (var found in Bags(child))
                        yield return found;
        }
    }

    /// <summary>The items one never loses, like the drill: the pump and the rifle too.</summary>
    public static string ExtendEssentials(string configuration)
    {
        var root = JsonNode.Parse(configuration)!;
        if (root["$Value"]?["EssentialItems"] is not JsonArray items || !items.Any(i => i?.GetValue<string>() == DrillItem.ToString()))
            throw new FormatException("the list of essential items is not as expected");
        foreach (var item in new[] { RifleItem, PumpItem })
            if (!items.Any(i => i?.GetValue<string>() == item.ToString()))
                items.Add(item.ToString());
        return root.ToJsonString();
    }

    /// <summary>The pump as it lies on the ground, in the game's list of dropped things.</summary>
    public static void ExtendDrops(JsonObject prefabs) => prefabs[PumpItem.ToString()] = Pumped(DrillDropped).ToString();
}
