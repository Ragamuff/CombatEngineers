using System.Text.Json.Nodes;

namespace SE2CombatEngineers;

/// <summary>An ore made from the game's ice.</summary>
/// <param name="Color">The texture that replaces the colour of the ice, its shape stays. Null: looks just like ice.</param>
/// <param name="Shine">0 is matte, 1 is like ice, 2 the most the game allows.</param>
/// <param name="FarColor">Seen from far away, 0xBBGGRR.</param>
/// <param name="LabelColor">Of its name on screen, 0xAABBGGRR.</param>
public sealed record NewOre(string Name, int Number, string? Color, double Shine, uint FarColor, uint LabelColor)
{
    /// <summary>The game numbers the materials of the ground in the order of their ids, so ours must come after all of its own.</summary>
    public Guid Id(int part) => new($"ffffff{Number:x2}-5e20-4ce0-8000-{part:x12}");
    public Guid Material => Id(0);
    public Guid Item => Id(4);
}

/// <summary>
/// Makes the definitions of new ores by copying those of ice out of the game's own files and changing a few values.
/// Works on the text of the files; nothing on disk is changed.
/// </summary>
public static class OreDefinitions
{
    public static readonly Guid Ice = new("35aca48e-3a67-419e-8d1c-e53f12691dc2"), IceItem = new("6ae64849-8c10-4341-88da-dbe385cbb3bb");

    /// <summary>The ground material, what digging it gives, how it is drawn (two), and the item.</summary>
    public static readonly Guid[] Parts =
    {
        Ice, new("3a3dfdc0-eb62-4cf6-9ab6-64af9a2f3e3f"), new("2042079d-5a6e-4065-be47-dcc15d505fd3"), new("0bf6e639-6604-4c3b-8857-89e59d5a3cd7"), IceItem,
    };

    /// <summary>The game's lists that name every ore: dropped items, names and icons on screen, what detectors find, what the voxel hand paints with.</summary>
    public static readonly Guid Drops = new("f26ed8fd-6e7c-48ee-84ed-1d978040ae54"), Labels = new("cae802b7-bf44-4c23-902d-9993e43ee0ed"), Detector = new("c1106d29-c208-446f-8159-245db62db802"),
        Brushes = new("28e9744d-7ba9-4365-ba81-cc7c39796e1f");

    public static readonly Guid[] Lists = { Drops, Labels, Detector, Brushes };

    public static readonly NewOre[] Ores =
    {
        new("Coal", 1, "{G}603bb9d2-92be-4928-91a0-e58b1afded2e", 0.1, 0x101010, 0xFFB0B0B0), // the game's darkest gravel
        new("Oil", 2, "{G}7c17b5c4-ac1a-4fd3-b8d4-0cbf52d9f335", 2, 0x050505, 0xFFFF78C8),   // plain black
        new("Water", 3, null, 1, 0, 0xFFFFC850),
    };

    /// <summary>Part <paramref name="part"/> of a new ore, from the text of the same part of ice.</summary>
    public static string Copy(string ice, NewOre ore, int part)
    {
        for (int i = 0; i < Parts.Length; i++)
            ice = ice.Replace(Parts[i].ToString(), ore.Id(i).ToString(), StringComparison.OrdinalIgnoreCase);
        var (root, value) = Read(ice);
        if (value["Guid"]?.GetValue<string>() != ore.Id(part).ToString())
            throw new FormatException($"part {part} of ice has another id");
        switch (part)
        {
            case 0:
                Change(value, "Name", ore.Name + "Ore");
                break;
            case 3 when ore.Color != null:
                Change(value, "ColorMetalXZNear", ore.Color);
                Change(value, "ColorMetalYNear", ore.Color);
                Change(value, "ReflectanceMultiplier", ore.Shine);
                Change(value, "EmissivityMultiplier", 0); // ice glows a little
                Change(value, "WeatheringMultiplier", 0); // and has white edges
                Change(value, "ColorFar3", new JsonObject { ["PackedValue"] = ore.FarColor });
                break;
            case 4:
                Change(value, "DisplayName", ore.Name);
                break;
        }
        return root.ToJsonString();
    }

    /// <summary>One of the game's lists with the new ores added next to ice.</summary>
    public static string Extend(string text, Guid list)
    {
        var (root, value) = Read(text);
        string ice = Ice.ToString(), item = IceItem.ToString();
        if (list == Drops)
        {
            var prefabs = value["ItemPrefabs"]!.AsObject();
            string prefab = prefabs[item]!.GetValue<string>();
            foreach (var ore in Ores)
                prefabs[ore.Item.ToString()] = prefab;
        }
        else if (list == Brushes)
        {
            var entries = value["BrushMaterials"]!.AsArray();
            _ = entries.Single(e => e!.GetValue<string>() == ice);
            foreach (var ore in Ores)
                entries.Add(ore.Material.ToString());
        }
        else
        {
            bool labels = list == Labels;
            var entries = value[labels ? "VoxelMaterialMarkers" : "DetectableOreMaterials"]!.AsArray();
            var of = entries.Single(e => (labels ? e!["Value"]!["VoxelMaterial"] : e!["Value"])!.GetValue<string>() == ice)!;
            foreach (var ore in Ores)
            {
                var copy = of.DeepClone();
                copy["Key"] = ore.Id(labels ? 5 : 6).ToString();
                if (labels)
                {
                    copy["Value"]!["VoxelMaterial"] = ore.Material.ToString();
                    copy["Value"]!["Color"] = new JsonObject { ["PackedValue"] = ore.LabelColor };
                }
                else
                    copy["Value"] = ore.Material.ToString();
                entries.Add(copy);
            }
        }
        return root.ToJsonString();
    }

    private static (JsonNode Root, JsonObject Value) Read(string text)
    {
        var root = JsonNode.Parse(text) ?? throw new FormatException("empty definition");
        return (root, root["$Value"]!.AsObject());
    }

    /// <summary>Only what is there: a value the game no longer knows would stop it from loading.</summary>
    private static void Change(JsonObject value, string name, JsonNode? to)
    {
        if (!value.ContainsKey(name))
            throw new FormatException($"ice has no {name}");
        value[name] = to;
    }
}
