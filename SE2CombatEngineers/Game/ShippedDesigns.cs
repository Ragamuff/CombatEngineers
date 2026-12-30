using System.Text.Json;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Designs made in the editor that are built into the plugin. add-default.ps1 puts them there.</summary>
internal static class ShippedDesigns
{
    /// <param name="Folder">Also the id the blueprint had on the PC it was made on.</param>
    /// <param name="Replaces">"World/Grid" of the vanilla design it stands in for, or empty.</param>
    /// <param name="Scenery">Not to build: the plugin puts it into the world.</param>
    public sealed record Info(string Name, bool Building, string Replaces, int GameVersion, int GameBuildNumber, DateTimeOffset LastEdited, bool Scenery = false)
    {
        public string Folder { get; init; } = "";
    }

    /// <summary>The game keeps setting these to itself. Found by the feature check.</summary>
    public static System.Reflection.PropertyInfo? GameVersion, GameBuildNumber;

    public static IReadOnlyList<Info> All => ToBuild.Value;

    /// <summary>The wreck near the start.</summary>
    public static Info? Ship => Found.Value.FirstOrDefault(i => i.Scenery);

    private static readonly Lazy<IReadOnlyList<Info>> ToBuild = new(() => Found!.Value.Where(i => !i.Scenery).ToArray());

    // The build writes sub folders with backslashes.
    private static readonly Lazy<Dictionary<string, string>> Files = new(() =>
        typeof(ShippedDesigns).Assembly.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/')));

    private static readonly Lazy<IReadOnlyList<Info>> Found = new(() =>
    {
        var found = new List<Info>();
        foreach (string path in Files.Value.Keys.Where(k => k.EndsWith("/default.json", StringComparison.Ordinal)))
            try
            {
                using var stream = Open(path)!;
                string folder = path["Defaults/".Length..^"/default.json".Length];
                if (JsonSerializer.Deserialize<Info>(stream) is { } info)
                    found.Add(info with { Folder = folder });
            }
            catch (Exception ex) { Log.Write($"Built-in design {path} left out: {ex.Message}"); }
        return found;
    });

    private static Stream? Open(string path) =>
        Files.Value.TryGetValue(path, out var name) ? typeof(ShippedDesigns).Assembly.GetManifestResourceStream(name) : null;

    /// <summary>True if this blueprint of the player is the very one that was built in.</summary>
    public static bool IsSame(string id, DateTime edited) =>
        All.Any(i => i.Folder == id && i.LastEdited.UtcDateTime == edited.ToUniversalTime());

    /// <summary>Game worker thread.</summary>
    public static async System.Threading.Tasks.Task<Design> Read(Info info, RuleSettings rules) =>
        Designs.From($"default:{info.Folder}", info.Name, await Load(info), info.Building, rules, Picture(info), async () => await Load(info));

    private static async System.Threading.Tasks.Task<EntityBundle> Load(Info info)
    {
        await Keen.VRage.Library.Threading.Parallel.MoveTo(); // the reader needs memory that only the game's worker threads have
        using var reader = new EntityContainerDeserializer<BlueprintMetadata>(new Source(info), Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>());
        return await reader.Deserialize();
    }

    /// <summary>The game version it was made with; the reader converts older ones.</summary>
    private static BlueprintMetadata MetaOf(Info info)
    {
        object meta = new BlueprintMetadata();
        GameVersion!.SetValue(meta, info.GameVersion);
        GameBuildNumber!.SetValue(meta, info.GameBuildNumber);
        return (BlueprintMetadata)meta;
    }

    private static object? Picture(Info info) => Picture($"Defaults/{info.Folder}/icon.png", info.Folder);

    /// <summary>The game only shows pictures from its own folders, so it gets a copy in its temporary one.</summary>
    public static object? Picture(string built, string name)
    {
        try
        {
            using var stream = Open(built);
            if (stream == null)
                return null;
            string path = $"CombatEngineers/{name}.png";
            var writable = FileSystem.Temp.GetFileHandleWritable(path);
            writable.CreateDirectories();
            using (var copy = writable.Open(FileMode.Create, FileAccess.Write, FileShare.None))
                stream.CopyTo(copy);
            return RuntimeGUIAssetService.Instance.GetAsset(FileSystem.Temp.GetFileHandle(path)).Asset;
        }
        catch (Exception ex)
        {
            Log.Write($"No picture from {built}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Lets the game's reader read out of the plugin instead of a folder. Read only.</summary>
    private sealed class Source(Info info) : IEntityContainerAdapter<BlueprintMetadata>
    {
        public string Id => info.Folder;
        public BlueprintMetadata Meta { get; } = MetaOf(info);
        public Keen.VRage.Library.Threading.Task<Stream?> TryOpenReadStream(string fileName) =>
            Keen.VRage.Library.Threading.Task.FromResult(Open($"Defaults/{info.Folder}/{fileName}.vrb") ?? Open($"Defaults/{info.Folder}/{fileName}"));
        public Keen.VRage.Library.Threading.Task<Stream> OpenWriteStream(string fileName) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task StoreBlobs(BlobSetIndexer blobsIndex, IDataOffloadingSnapshot blobsData) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task ExportBlobs(BlobSetIndexer blobsIndex, IStreamedOutBlobs blobsData) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task DeleteUnrelatedBlobs(BlobSetIndexer blobsIndex, IStreamedOutBlobs? blobsData = null) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task DeleteFileIfPresent(string fileName) => throw new NotSupportedException();
        public void Dispose() { }
    }
}