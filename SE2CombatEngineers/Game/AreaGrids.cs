using Keen.Game2.Simulation.GameSystems.ManagedAreas;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Grids of the survival world. Its stations are not in the world's save but in files of their own, one for
/// each area, which the game loads when somebody comes near. Read only, on the game's worker threads.
/// </summary>
internal static class AreaGrids
{
    private const int MostDirectory = 20_000; // bytes; the files that list the parts of an area are small

    private static string FolderOf(string world) => Path.Combine(AppContext.BaseDirectory, "..", "GameData", "Vanilla", "Worlds", world, "Blobs");

    /// <summary>The file of the area a grid stands in, or null. <paramref name="likely"/> is looked at first; updates of the game rename the files.</summary>
    public static async System.Threading.Tasks.Task<(string File, EntityBundle Bundle)?> Find(string world, string grid, string likely)
    {
        string folder = FolderOf(world);
        if (!Directory.Exists(folder))
            return null;
        string first = Path.Combine(folder, likely);
        if (File.Exists(first) && await Load(first, grid) is { } there)
            return (first, there);
        Log.Write($"\"{grid}\" is not where it was in {world}, looking through all its areas. This can take minutes.");
        foreach (string file in Directory.EnumerateFiles(folder).Where(f => new FileInfo(f).Length < MostDirectory))
            if (await Load(file, grid) is { } bundle)
                return (file, bundle);
        return null;
    }

    /// <summary>One grid out of an area, or null when this file is something else or the grid isn't there.</summary>
    public static async System.Threading.Tasks.Task<EntityBundle?> Load(string file, string grid)
    {
        await Keen.VRage.Library.Threading.Parallel.MoveTo(); // the reader needs memory that only the game's worker threads have
        ManagedWorldAreaMetadata parts;
        try
        {
            using var context = new SerializationContext(new MemoryStream(File.ReadAllBytes(file)), Path.GetFileName(file));
            parts = SerializationHelper.DeserializeAny<ManagedWorldAreaMetadata>(context);
        }
        catch (Exception)
        {
            return null; // one of the many other kinds of files there
        }
        if (parts.FileMapping is not { Count: > 0 })
            return null;
        using var reader = new EntityContainerDeserializer<ManagedWorldAreaMetadata>(new Source(Path.GetDirectoryName(file)!, parts), Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>());
        var all = await reader.Deserialize();
        return VanillaGrids.Split(all).Where(g => g.Name == grid).OrderByDescending(g => g.Bundle.Builders.Count).Select(g => g.Bundle).FirstOrDefault();
    }

    private sealed class Source(string folder, ManagedWorldAreaMetadata parts) : IEntityContainerAdapter<ManagedWorldAreaMetadata>
    {
        public string Id => "area";
        public ManagedWorldAreaMetadata Meta => parts;
        public Keen.VRage.Library.Threading.Task<Stream?> TryOpenReadStream(string fileName) => Keen.VRage.Library.Threading.Task.FromResult<Stream?>(
            parts.FileMapping.TryGetValue(fileName, out var blob) && Path.Combine(folder, blob.ToString()) is var path && File.Exists(path) ? new MemoryStream(File.ReadAllBytes(path)) : null);
        public Keen.VRage.Library.Threading.Task<Stream> OpenWriteStream(string fileName) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task StoreBlobs(BlobSetIndexer blobsIndex, IDataOffloadingSnapshot blobsData) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task ExportBlobs(BlobSetIndexer blobsIndex, IStreamedOutBlobs blobsData) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task DeleteUnrelatedBlobs(BlobSetIndexer blobsIndex, IStreamedOutBlobs? blobsData = null) => throw new NotSupportedException();
        public Keen.VRage.Library.Threading.Task DeleteFileIfPresent(string fileName) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
