using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Sessions;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>A kind of block in all the sizes it comes in, smallest first.</summary>
internal sealed record BlockChoice(string Name, string Group, object? Icon, IReadOnlyList<(EntityCompositeDefinition Block, CubeBlockDefinition Cube)> Sizes);

/// <summary>The blocks of the game's own build menu, under the same categories.</summary>
internal static class BlockCatalog
{
    private static IReadOnlyList<(string Tab, IReadOnlyList<BlockChoice> Blocks)>? _all;

    /// <summary>Any thread. Null until the editor was opened once.</summary>
    public static IReadOnlyList<(string Tab, IReadOnlyList<BlockChoice> Blocks)>? Known => _all;

    /// <summary>For a new world: it can have other blocks.</summary>
    public static void Forget()
    {
        _all = null;
        ByKind = new();
        Pipes.Forget();
    }

    private static Dictionary<Guid, IReadOnlyList<(EntityCompositeDefinition Block, CubeBlockDefinition Cube)>> ByKind = new();

    /// <summary>The kind of point in a block's model that is a conveyor opening. Its scale is the width in metres.</summary>
    private static readonly Guid Opening = new("29d45e5b-2ddf-4ba5-9031-885260550947");

    /// <summary>Client scene. The block for a piece of a conveyor line.</summary>
    public static (EntityCompositeDefinition Block, CubeBlockDefinition Cube)? LineBlock(Session client, LinePart part, bool liquid, bool large)
    {
        Get(client);
        string name = part == LinePart.Connector ? GridRules.LiquidConnector : $"{GridRules.LiquidConveyor} {part.ToString().ToLowerInvariant()}";
        foreach (var copy in BlockCopies.All.Where(c => c.Name == name))
            foreach (var size in ByKind.GetValueOrDefault(liquid ? copy.NewKind : copy.Kind) ?? Array.Empty<(EntityCompositeDefinition, CubeBlockDefinition)>())
                if (size.Block.DefsOfType<BlockModelComponentDefinition>().FirstOrDefault() is { } model && model.Dummies.Any(d => d.Type.Guid == Opening && d.Scale.X > 1 == large))
                    return size;
        Log.Write($"No block for {name}, {(large ? "large" : "small")}, {(liquid ? "liquid" : "solid")}.");
        return null;
    }


    /// <summary>Client scene.</summary>
    public static IReadOnlyList<(string Tab, IReadOnlyList<BlockChoice> Blocks)> Get(Session client)
    {
        if (_all != null)
            return _all;
        var pairs = client.Get<IReplicationMapping>();
        var names = new List<string>(); // tabs in the order they are met
        var byTab = new Dictionary<string, List<(string Key, BlockChoice Choice)>>();
        var categories = Singleton<DefinitionManager>.Instance.GetPostProcessor<CategoryDefinitionPostProcessor>().SortedCategories;
        foreach (var category in categories)
        {
            var known = new HashSet<BlockKindDefinition>();
            foreach (var sub in category.Subcategories)
                foreach (var group in sub.Tiles.OfType<BlockGroupDefinition>())
                    foreach (var kind in group.BlockKinds)
                    {
                        if (!known.Add(kind))
                            continue;
                        var sizes = new List<(EntityCompositeDefinition, CubeBlockDefinition)>();
                        foreach (var block in kind.Blocks)
                            if (pairs.HasPairing(block) && block.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } cube)
                                sizes.Add((block, cube));
                        if (sizes.Count == 0)
                            continue;
                        sizes = sizes.OrderBy(s => s.Item2.DisplaySize).ToList();
                        ByKind[kind.Guid] = sizes;
                        string key = (string)kind.Name ?? "";
                        var shownIn = BlockTabs.Moved(key) is { } moved ? categories.FirstOrDefault(c => (string)c.Name == moved) ?? category : category;
                        string tab = BlockTabs.Of(key, (string)shownIn.Name ?? "", Text(shownIn.Name));
                        if (!byTab.TryGetValue(tab, out var blocks))
                        {
                            byTab[tab] = blocks = new();
                            names.Add(tab);
                        }
                        blocks.Add((key, new BlockChoice(BlockTabs.Shown(key, Text(kind.Name)), Text(sub.Name), sizes[^1].Item2.UIData.Icon, sizes)));
                    }
        }
        var tabs = names.Select(n => (n, (IReadOnlyList<BlockChoice>)byTab[n].OrderBy(b => BlockTabs.Rank(b.Key)).Select(b => b.Choice).ToList())).ToList();
        Log.Write($"Editor blocks: {tabs.Sum(t => t.Item2.Count)} kinds in {tabs.Count} categories: {string.Join(", ", tabs.Select(t => $"{t.n} {t.Item2.Count}"))}.");
        Log.Write($"{BlockTabs.Living}: {string.Join(", ", byTab.GetValueOrDefault(BlockTabs.Living)?.OrderBy(b => BlockTabs.Rank(b.Key)).Select(b => b.Choice.Name) ?? Array.Empty<string>())}.");
        return _all = tabs;
    }

    /// <summary>UI thread. The game's icon of a block as a picture for the overlay.</summary>
    public static Avalonia.Media.Imaging.Bitmap? Picture(object icon) => Keen.VRage.UI.AvaloniaInterface.Bitmaps.MarkupImageConvert.Convert(icon) as Avalonia.Media.Imaging.Bitmap;

    public static string Text(LocKey key) => LocalizableText.FromLocKey(key).EvaluateText() ?? "";
}