using System.Reflection;
using System.Text;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Definitions;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Adds coal, oil and water to the game's world definitions while it loads them. They are then known like the game's
/// own ores: drills bring them up, detectors find them. They only lie in the ground of our own world.
/// </summary>
internal static class NewOres
{
    /// <summary>The game asks where a set of definitions comes from. Ours come along with the set for worlds.</summary>
    public static void OnLocator(string setName, ref IDefinitionObjectBuilderLocator locator)
    {
        if (setName == "World" && locator is not Added)
        {
            locator = new Added(locator);
            Hooks.Names.Run(Texts.Add);
        }
    }

    /// <summary>Null if the ores could not be added.</summary>
    public static VoxelMaterialDefinition? Material(string name) => name switch
    {
        _ when Array.Find(OreDefinitions.Ores, o => o.Name == name) is { } ore => Find(ore.Material),
        _ => null,
    };

    public static FieldInfo? Locator, Known;
    public static MethodBase? Reserve, Next;
    private static int _told;

    /// <summary>
    /// A planet lists the materials it has and gives the other numbers to the transitions between them, like
    /// grass into rock. Every ore we put into the ground has to be on the list before that, or its number means something
    /// else: coal and oil, and those of the game this planet doesn't have, like uranium.
    /// </summary>
    public static void OnPlanetMaterials(object planet, object list)
    {
        FactoryWorld.MoveLikePlayers();
        if (!FactoryWorld.LoadingOurs)
            return;
        var locator = Locator!.GetValue(planet)!;
        var known = (Dictionary<byte, VoxelMaterialDefinition>)Known!.GetValue(list)!;
        foreach (var ore in OreDefinitions.Ores)
            if (Find(ore.Material) is { } material)
            {
                Reserve!.Invoke(locator, new object[] { material.Index });
                known[material.Index] = material;
                if (Interlocked.Increment(ref _told) <= 4)
                    Log.Write($"{ore.Name} is material {material.Index}, one of {known.Count} of a planet.");
            }
        var lacking = OreFields.Start.Select(o => OreWorld.MaterialOf(o.Name)).OfType<VoxelMaterialDefinition>().Where(m => !known.ContainsKey(m.Index)).ToList();
        foreach (var material in lacking)
        {
            Reserve!.Invoke(locator, new object[] { material.Index });
            known[material.Index] = material;
        }
        if (lacking.Count > 0)
            Log.Write($"Ores this planet did not have: {string.Join(", ", lacking.Select(m => m.Name.TextId.String))}.");
        Next!.Invoke(locator, null);
    }

    private static VoxelMaterialDefinition? Find(Guid id) =>
        Singleton<DefinitionManager>.Instance.TryGetDefinition<VoxelMaterialDefinition>(id, out var found) ? found : null;

    private sealed class Added(IDefinitionObjectBuilderLocator game) : IDefinitionObjectBuilderLocator
    {
        private readonly Dictionary<Guid, (string Name, byte[] Text)> _ours = new(); // filled before the game starts reading
        private IDefinitionLoader? _loader;

        public void BeforeLoading(IDefinitionLoader loader)
        {
            _loader = loader;
            game.BeforeLoading(loader);
        }

        public async Keen.VRage.Library.Threading.Task<DictionaryReader<Guid, DefinitionLoadingData>> GetDefinitionsAsync()
        {
            var theirs = await game.GetDefinitionsAsync();
            if (_loader == null)
                return theirs; // only asked what there is
            try
            {
                var all = new Dictionary<Guid, DefinitionLoadingData>();
                foreach (var (id, data) in theirs)
                    all.Add(id, data);
                var ours = AddedDefinitions.Add(all, TextOf, FolderOf, game.GetDebugName);
                foreach (var (id, added) in ours)
                    _ours.Add(id, added);
                Log.Write($"New ores: {string.Join(", ", OreDefinitions.Ores.Select(o => o.Name))}, and {BlockCopies.All.Length} new blocks added to the game's definitions.");
                return all;
            }
            catch (Exception ex)
            {
                // All or nothing, so the game loads as if we were not here.
                _ours.Clear();
                Log.Write($"New ores not added: {ex}");
                return theirs;
            }
        }

        private static string? FolderOf(Guid id) =>
            Singleton<FileSystem>.Instance.ContentCache.TryTranslateResourceHandle(new ResourceHandle(in id), out var file) ? Path.GetDirectoryName(file.Path.ToString()) : null;

        /// <summary>Straight from the file: the game's own way only works once it has the list we are still making.</summary>
        private static string TextOf(Guid id)
        {
            if (!Singleton<FileSystem>.Instance.ContentCache.TryTranslateResourceHandle(new ResourceHandle(in id), out var file))
                throw new FileNotFoundException($"no file of definition {id}");
            using var reader = new StreamReader(file.OpenRead(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        public SerializationContext GetDefinitionContext(Guid definitionGuid)
        {
            if (!_ours.TryGetValue(definitionGuid, out var ours))
                return game.GetDefinitionContext(definitionGuid);
            ServiceLocatorContext.Builder services = default;
            _loader!.ConfigureServices(definitionGuid, ref services);
            return new SerializationContext(new MemoryStream(ours.Text, writable: false), ours.Name, services);
        }

        public string GetDebugName(Guid definitionGuid) =>
            _ours.TryGetValue(definitionGuid, out var ours) ? ours.Name : game.GetDebugName(definitionGuid);

        public bool TryGetInstance(Guid definitionGuid, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Definition instance) =>
            game.TryGetInstance(definitionGuid, out instance);
    }
}
