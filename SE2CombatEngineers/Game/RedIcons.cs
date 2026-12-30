using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.VRage.Core.Render;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The game draws the icon of a signal green for everybody and only writes the name of hostile ones in red. This
/// makes red, yellow and blue copies of its icons once, in the game's temporary folder, and gives them to the sides.
/// </summary>
internal static class RedIcons
{
    private const int Header = 148; // of a DDS file of the newer kind

    private static bool _made;
    private static ResourceHandle<TextureAsset>? _green;
    private static readonly ResourceHandle<TextureAsset>?[] Icons = new ResourceHandle<TextureAsset>?[3], Stacks = new ResourceHandle<TextureAsset>?[3]; // red, yellow, blue

    /// <summary>Client drawing, just before an icon is drawn, or several that are close together.</summary>
    public static void Paint(in MarkerBunch bunch, ref GPSMarkerHelpers.MarkerDrawSettings settings)
    {
        Make();
        if (_green is not { } green || Icons.Contains(null))
            return;
        int all = -2; // the shade of all of them, -1: none of ours, or different ones
        for (int i = 0; i < bunch.Markers.Count; i++)
        {
            var marker = bunch.Markers[i].Marker;
            int shade = ShadeOf(marker.Color);
            all = all == -2 || all == shade ? shade : -1;
            if (marker.Icon == green || Array.Exists(Icons, icon => marker.Icon == icon!.Value))
            {
                var wanted = shade < 0 ? green : Icons[shade]!.Value;
                if (marker.Icon != wanted)
                    marker.Icon = wanted;
            }
        }
        if (all >= 0 && Stacks[all] is { } stack)
            settings.BunchIcon = stack;
    }

    private static int ShadeOf(ColorSRGB c) => c.R > 0.5f && c.R > c.G * 1.8f && c.R > c.B * 1.8f ? 0 : c.R > 0.5f && c.G > 0.5f && c.B < c.R * 0.45f ? 1 : c.B > 0.5f && c.B > c.R * 1.8f && c.B > c.G * 1.5f ? 2 : -1;

    private static void Make()
    {
        if (_made)
            return;
        _made = true;
        try
        {
            _green = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<AntennaDefinition>().Select(a => a.HUDMarker).First(m => m != null)!.Icon;
            for (int shade = 0; shade < 3; shade++)
                (Icons[shade], Stacks[shade]) = (Copy("Signal", 0, shade), Copy("Stacked", 1, shade));
        }
        catch (Exception ex) { Log.Write($"No coloured icons: {ex.Message}"); }
    }

    /// <param name="more">How much stronger than in the original the colour gets.</param>
    private static ResourceHandle<TextureAsset> Copy(string name, int more, int shade)
    {
        byte[] picture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "GameData", "Vanilla", "Content", "UI", "HUD", "GPS", name + ".png"));
        // Despite its name it is a DDS file; 28 and 29 are plain red, green, blue and opacity, a byte each.
        if (picture.Length < Header || picture[0] != 'D' || picture[1] != 'D' || picture[2] != 'S' || BitConverter.ToInt32(picture, 128) is not (28 or 29))
            throw new FormatException($"{name} has another format now");
        for (int i = Header; i + 3 < picture.Length; i += 4)
        {
            byte most = Math.Max(picture[i], Math.Max(picture[i + 1], picture[i + 2])), least = Math.Min(picture[i], Math.Min(picture[i + 1], picture[i + 2]));
            byte low = (byte)Math.Max(0, least - (most - least) * more); // white stays white
            (picture[i], picture[i + 1], picture[i + 2]) = shade switch { 0 => (most, low, low), 1 => (most, most, low), _ => (low, low, most) };
        }
        string path = $"CombatEngineers/side{shade}-{name.ToLowerInvariant()}.png";
        var copy = FileSystem.Temp.GetFileHandleWritable(path);
        copy.CreateDirectories();
        using (var stream = copy.Open(FileMode.Create, FileAccess.Write, FileShare.Read))
            stream.Write(picture);
        return new ResourceHandle<TextureAsset>(ResourceHandle.GetOrRegister(FileSystem.Temp.GetFileHandle(path)).GetGuid());
    }
}
