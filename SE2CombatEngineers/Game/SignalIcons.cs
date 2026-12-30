using Keen.Game2.Client.GameSystems.GPS;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Remembers where the game drew its signal and GPS icons, so they can be clicked in the command view.</summary>
internal static class SignalIcons
{
    /// <param name="Screen">In pixels of the rendered picture.</param>
    public readonly record struct Icon(Vector2 Screen, float HalfSize, Vector3D Position);

    private static readonly object Gate = new();
    private static List<Icon> _drawn = new(), _drawing = new(); // under Gate

    /// <summary>The game starts drawing this frame's icons.</summary>
    public static void BeginFrame()
    {
        lock (Gate)
        {
            (_drawn, _drawing) = (_drawing, _drawn);
            _drawing.Clear();
        }
    }

    public static void Add(in MarkerBunch bunch, float halfSize)
    {
        // Icons close together are drawn as one. Go to the nearest of them; from there they come apart.
        Vector3D position = default;
        double nearest = double.PositiveInfinity;
        for (int i = 0; i < bunch.Markers.Count; i++)
        {
            var (marker, distance) = bunch.Markers[i];
            if (distance >= nearest)
                continue;
            nearest = distance;
            position = marker.Position;
        }
        if (double.IsFinite(nearest))
            lock (Gate) _drawing.Add(new Icon(bunch.ScreenPosition, halfSize, position));
    }

    /// <summary>World position of the icon under the mouse, or null.</summary>
    public static Vector3D? At(Vector2 screen)
    {
        Vector3D? found = null;
        float best = float.PositiveInfinity;
        lock (Gate)
        {
            foreach (var icon in _drawn)
            {
                float distance = (icon.Screen - screen).Length();
                if (distance > icon.HalfSize * 1.3f || distance >= best)
                    continue;
                best = distance;
                found = icon.Position;
            }
        }
        return found;
    }
}