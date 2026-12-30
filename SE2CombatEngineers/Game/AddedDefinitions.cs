using System.IO;
using System.Text;
using Keen.VRage.Library.Definitions;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Puts the new ores and blocks among the game's definitions. Everything is in memory; no game file changes.</summary>
internal static class AddedDefinitions
{
    /// <param name="all">All definitions of the game's set for worlds. Ours are added.</param>
    /// <param name="textOf">The text of a definition's file.</param>
    /// <param name="folderOf">The folder it lies in, null if it has no file.</param>
    /// <returns>Name and text of every definition that does not come from a file of the game.</returns>
    public static Dictionary<Guid, (string Name, byte[] Text)> Add(Dictionary<Guid, DefinitionLoadingData> all, Func<Guid, string> textOf, Func<Guid, string?> folderOf, Func<Guid, string> nameOf)
    {
        var ours = new Dictionary<Guid, (string Name, byte[] Text)>();
        for (int part = 0; part < OreDefinitions.Parts.Length; part++)
        {
            var ice = all[OreDefinitions.Parts[part]];
            string text = textOf(ice.Guid);
            foreach (var ore in OreDefinitions.Ores)
            {
                var id = ore.Id(part);
                ours.Add(id, ($"Combat Engineers/{ore.Name} {part}.def", Encoding.UTF8.GetBytes(OreDefinitions.Copy(text, ore, part))));
                all.Add(id, new DefinitionLoadingData(id, ice.Type, flags: ice.Flags));
            }
        }
        foreach (var list in OreDefinitions.Lists)
        {
            string extended = OreDefinitions.Extend(textOf(list), list);
            ours.Add(list, (nameOf(list), Encoding.UTF8.GetBytes(list == OreDefinitions.Drops ? BlockCopies.ExtendDrops(extended) : extended)));
        }
        AddBlocks(all, ours, textOf, folderOf, nameOf);
        RefuseLiquids(all, ours, textOf, folderOf, nameOf);
        return ours;
    }

    /// <summary>The game's own cargo containers and connectors hold everything but liquids. The game only knows lists of what is let in, so theirs lists every item but those.</summary>
    private static void RefuseLiquids(Dictionary<Guid, DefinitionLoadingData> all, Dictionary<Guid, (string, byte[])> ours, Func<Guid, string> textOf, Func<Guid, string?> folderOf, Func<Guid, string> nameOf)
    {
        static bool Is<T>(Type t) => typeof(T).IsAssignableFrom(t);
        var items = all.Values.Where(d => (d.Flags & DefinitionFlags.Abstract) == 0 && (Is<Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition>(d.Type) || Is<Keen.Game2.Simulation.WorldObjects.Items.ItemDefinitionObjectBuilder>(d.Type)))
            .Select(d => d.Guid).ToList();
        if (!items.Contains(BlockCopies.Water) || items.Count < 20)
        {
            Log.Write($"Cargo containers keep taking liquids: only {items.Count} items found.");
            return;
        }
        int changed = 0;
        foreach (var (id, data) in all.ToList())
            if (!ours.ContainsKey(id) && (Is<Keen.Game2.Simulation.WorldObjects.Items.InventoryDefinition>(data.Type) || Is<Keen.Game2.Simulation.WorldObjects.Items.InventoryDefinitionObjectBuilder>(data.Type))
                && folderOf(id) is { } folder && Regular(folder.Replace('\\', '/')))
            {
                ours.Add(id, (nameOf(id), Encoding.UTF8.GetBytes(BlockCopies.RefuseLiquids(textOf(id), items))));
                changed++;
            }
        Log.Write($"Cargo containers and connectors: {changed} of their inventories let in {items.Count - BlockCopies.Liquids.Length} items, no liquids.");
        static bool Regular(string folder) => folder.Contains("/Blocks/CargoContainers/CargoContainers/", StringComparison.OrdinalIgnoreCase) || folder.Contains("/Blocks/Connectors/", StringComparison.OrdinalIgnoreCase)
            || folder.EndsWith("/Blocks/CargoContainers/CargoContainers", StringComparison.OrdinalIgnoreCase);
    }


    /// <summary>Steam, the boiler, the steam generator and everything for liquids.</summary>
    private static void AddBlocks(Dictionary<Guid, DefinitionLoadingData> all, Dictionary<Guid, (string, byte[])> ours, Func<Guid, string> textOf, Func<Guid, string?> folderOf, Func<Guid, string> nameOf)
    {
        var copies = new Dictionary<Guid, List<Guid>>(); // by the template they are filled in from
        void Add(Guid from, Guid to, string text, string name)
        {
            var data = all[from];
            ours.Add(to, ($"Combat Engineers/{name} {data.Type.Name}.def", Encoding.UTF8.GetBytes(text)));
            all.Add(to, new DefinitionLoadingData(to, data.Type, data.PartialKind, data.BaseGuid, data.Flags));
            if (data.PartialKind == PartialDefinitionKind.None)
                return;
            if (!copies.TryGetValue(data.BaseGuid, out var of))
                copies[data.BaseGuid] = of = new();
            of.Add(to);
        }

        // All definitions of a block lie in one folder.
        var folders = new Dictionary<string, List<Guid>>();
        foreach (var block in BlockCopies.All)
            folders[folderOf(block.Binding) ?? throw new FileNotFoundException($"no file of {block.Name}")] = new();
        foreach (var id in all.Keys)
            if (folderOf(id) is { } folder && folders.TryGetValue(folder, out var files))
                files.Add(id);
        foreach (var block in BlockCopies.All)
            foreach (var (from, to, text) in BlockCopies.Copy(block, folders[folderOf(block.Binding)!].ToDictionary(id => id, textOf)))
                Add(from, to, text, block.Name);
        foreach (var block in BlockCopies.All.DistinctBy(b => b.NewKind))
            Add(block.Kind, block.NewKind, BlockCopies.Kind(textOf(block.Kind), block), block.Name);
        foreach (var size in new[] { BlockCopies.SmallConnector, BlockCopies.LargeConnector })
        {
            var (id, text) = BlockCopies.ConnectorSize(size, textOf(size));
            Add(size, id, text, "Liquid connector");
        }
        Add(BlockCopies.PlateItem, BlockCopies.Steam, BlockCopies.SteamItem(textOf(BlockCopies.PlateItem)), "Steam");
        for (int mark = 1; mark <= BlockCopies.Notes.Length; mark++)
        {
            Add(BlockCopies.PlateItem, BlockCopies.Notes[mark - 1], BlockCopies.NotesItem(textOf(BlockCopies.PlateItem), mark), BlockCopies.NotesName(mark));
            Add(BlockCopies.PlateRecipe, BlockCopies.NotesRecipes[mark - 1], BlockCopies.NotesRecipeText(textOf(BlockCopies.PlateRecipe), mark), BlockCopies.NotesName(mark));
        }
        Add(BlockCopies.PlateRecipe, BlockCopies.SteelRecipe, BlockCopies.SteelRecipeText(textOf(BlockCopies.PlateRecipe)), "Steel");
        Add(BlockCopies.PlateRecipe, BlockCopies.TubeRecipe, BlockCopies.TubeRecipeText(textOf(BlockCopies.PlateRecipe)), "Steel tubes");
        ours.Add(BlockCopies.SmelterRecipes, (nameOf(BlockCopies.SmelterRecipes), Encoding.UTF8.GetBytes(BlockCopies.SmelterWithoutSteel(textOf(BlockCopies.SmelterRecipes)))));
        Add(BlockCopies.PlateRecipe, BlockCopies.SteamRecipe, BlockCopies.SteamRecipeText(textOf(BlockCopies.PlateRecipe)), "Steam");

        // The hand pump: the hand drill with all its parts, in its folder and below.
        string drill = folderOf(ToolCopies.DrillBinding) ?? throw new FileNotFoundException("no file of the hand drill");
        var tool = all.Keys.Where(id => folderOf(id) is { } folder && (folder == drill || folder.StartsWith(drill.TrimEnd('/', '\\') + "/", StringComparison.Ordinal) || folder.StartsWith(drill.TrimEnd('/', '\\') + "\\", StringComparison.Ordinal))).ToList();
        foreach (var (from, to, text) in ToolCopies.Copy(tool.ToDictionary(id => id, textOf)))
            Add(from, to, text, ToolCopies.PumpName);
        ours.Add(ToolCopies.Tools, (nameOf(ToolCopies.Tools), Encoding.UTF8.GetBytes(ToolCopies.ExtendTools(textOf(ToolCopies.Tools)))));
        // On the hotbar like the drill, and in the bag from the start with the rifle, like the game's own tools.
        var (tile, tileText) = ToolCopies.PumpTile(textOf(ToolCopies.DrillTile));
        Add(ToolCopies.DrillTile, tile, tileText, ToolCopies.PumpName);
        ours.Add(ToolCopies.StartingBody, (nameOf(ToolCopies.StartingBody), Encoding.UTF8.GetBytes(ToolCopies.ExtendStartingBag(textOf(ToolCopies.StartingBody)))));
        ours.Add(ToolCopies.Essentials, (nameOf(ToolCopies.Essentials), Encoding.UTF8.GetBytes(ToolCopies.ExtendEssentials(textOf(ToolCopies.Essentials)))));

        // The game goes from a template to everything made from it, so the templates have to know ours.
        foreach (var (template, made) in copies)
        {
            var data = all[template];
            all[template] = new DefinitionLoadingData(template, data.Type, data.PriorityOverrides, data.PartialDefinitions.AddRange(made), data.PartialKind, data.BaseGuid, data.Flags);
        }
    }
}
