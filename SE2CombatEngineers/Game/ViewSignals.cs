using System.Reflection;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The game only draws an antenna's icon when the player is inside its range. While the command view is
/// on, antennas around the place it looks at are drawn too: their range is raised for just the moment
/// the icons are drawn, and nothing else in the game reads that number.
/// </summary>
internal static class ViewSignals
{
    /// <summary>Covers everything the view loads, also grids whose own antenna only reaches 100 m.</summary>
    private const double Reach = 10000;

    public static FieldInfo? Antennas;
    private static Action<AntennaMarkersSessionComponent.AntennaHUDMarker, float>? _setRange;

    private static readonly object Gate = new();
    private static Vector3D? _around; // under Gate

    // Client scene only.
    private static readonly List<(AntennaMarkersSessionComponent.AntennaHUDMarker Marker, float Range)> Raised = new();

    public static void Bind(PropertyInfo? range) =>
        _setRange = range?.GetSetMethod(nonPublic: true)?.CreateDelegate<Action<AntennaMarkersSessionComponent.AntennaHUDMarker, float>>();

    /// <summary>Any thread. Null when the view is off.</summary>
    public static void Around(Vector3D? place)
    {
        lock (Gate) _around = place;
    }

    public static void BeforeDraw(GPSMarkerRenderSessionComponent renderer)
    {
        AfterDraw(); // in case the last drawing failed halfway
        Vector3D? around;
        lock (Gate) around = _around;
        if (around is not { } place || Antennas!.GetValue(renderer) is not AntennaMarkersSessionComponent.AntennaMarkers antennas)
            return;
        foreach (var marker in antennas.ActiveMarkers)
        {
            // A grid that has an icon from GridIcons doesn't need another for its antenna.
            bool covered = GridIcons.Covers(marker.Position);
            if (!covered && (marker.Position - place).Length() > Reach)
                continue;
            Raised.Add((marker, marker.BroadcastRange));
            _setRange!(marker, covered ? 0 : float.PositiveInfinity);
        }
    }

    public static void AfterDraw()
    {
        foreach (var (marker, range) in Raised)
            _setRange!(marker, range);
        Raised.Clear();
    }
}