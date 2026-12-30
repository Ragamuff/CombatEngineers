using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// An icon for every grid in the world while the command view is on, with or without antenna, however far
/// away. The server side knows all grids, the client only those near the player, so the server lists them
/// and the client hands them to the game's own icon drawing, which also groups the ones close together.
/// </summary>
internal static class GridIcons
{
    private const int MinBlocks = 8; // less is debris
    private const double SecondsBetweenLists = 1, HideWithin = 120, HidePeopleWithin = 40;

    private readonly record struct Seen(Entity Entity, string Name, Side Side, float Radius, Vector3D Position);

    private static volatile bool _on;
    private static volatile Selectable? _commander;
    private static Vector3D[] _camera = { default }; // replaced as a whole
    private static volatile Seen[] _seen = Array.Empty<Seen>(); // replaced as a whole

    // Server scene only.
    private static Scene? _scene;
    private static List<(Entity Entity, string Name, Side Side, float Radius, Vector3 Center)> _list = new();
    private static double _nextList;

    // Client drawing only.
    private static readonly Dictionary<object, GPSMarker> Markers = new();
    private static BlockMarkersClientSessionComponent? _into;

    /// <summary>Any thread.</summary>
    private static volatile bool _viewing;

    /// <summary>Where distances on icons are measured from: the camera of the command view, else null for the game's own choice.</summary>
    public static Vector3D? Anchor => _viewing ? Volatile.Read(ref _camera)[0] : null;

    public static void Set(Vector3D? camera, Selectable? commander = null)
    {
        _commander = commander;
        if (camera is { } at)
            Volatile.Write(ref _camera, new[] { at });
        _on = camera != null && Hooks.AllIcons.On;
        _viewing = camera != null;
    }

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            _list = new();
            _seen = Array.Empty<Seen>();
            _nextList = 0;
        }
        if (!_on)
        {
            _nextList = 0;
            return;
        }
        if (RtsView.Now >= _nextList)
        {
            _nextList = RtsView.Now + SecondsBetweenLists;
            _list = new();
            foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid || entity.TryGetDirectChilds().Length < MinBlocks
                    || !entity.Data.TryGet<BoundingBoxData>(out var box))
                    continue;
                Vector3 half = (box.BoundingBox.Max - box.BoundingBox.Min) * 0.5f;
                _list.Add((entity, grid.DisplayName.ToString() ?? "", Sides.Of(server, entity), half.Length(), box.BoundingBox.Min + half));
            }
        }
        var seen = new List<Seen>(_list.Count);
        foreach (var (entity, name, side, radius, center) in _list)
            if (entity.Scene is { } s && s.IsEntityAlive(entity.DEntity))
                seen.Add(new Seen(entity, name, side, radius, Keen.VRage.Core.WorldTransform.Transform((Vector3D)center, entity.Data.GetWorldTransform())));
        _seen = seen.ToArray();
    }

    /// <summary>Client scene, just before the game draws its icons.</summary>
    public static void BeforeDraw()
    {
        Vector3D camera = Volatile.Read(ref _camera)[0];
        var into = Sessions.Client?.TryGet<BlockMarkersClientSessionComponent>();
        if (!ReferenceEquals(into, _into))
        {
            Markers.Clear(); // went with their world
            _into = into;
        }
        if (into == null || !_on && Markers.Count == 0)
            return;
        // What it is (a grid, or the number of a person), its name, side, place, and from how close it is hidden.
        var seen = new List<(object Key, string Name, Side Side, Vector3D Position, double Hide)>();
        if (_on)
        {
            foreach (var s in _seen)
                if (Fog.Sees(s.Entity, s.Side))
                    seen.Add((s.Entity, string.IsNullOrWhiteSpace(s.Name) ? "Grid" : s.Name, s.Side, s.Position, Math.Max(HideWithin, s.Radius * 3)));
            foreach (var p in Army.People)
                if (Fog.Sees(p))
                    seen.Add((p.Id, p.Name, p.Side, p.At, HidePeopleWithin));
            if (_commander is { } commander && GridScanner.Alive(commander.Entity))
                seen.Add((Army.CommanderId, commander.Name, Side.Yours, commander.Entity.Data.GetWorldTransform().Position, HidePeopleWithin));
        }
        foreach (var gone in Markers.Keys.Except(seen.Select(s => s.Key)).ToList())
        {
            into.Markers.Remove(Markers[gone]);
            Markers.Remove(gone);
        }
        foreach (var s in seen)
        {
            if (!Markers.TryGetValue(s.Key, out var marker))
            {
                marker = new GPSMarker();
                Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<AntennaDefinition>().Select(a => a.HUDMarker).First(m => m != null)!.Apply(marker);
                Markers[s.Key] = marker;
                into.Markers.Add(marker);
            }
            if (marker.Name != s.Name)
                marker.Name = s.Name;
            marker.Color = Sides.ColorOf(s.Side);
            marker.Position = s.Position;
            // Close up one sees the thing itself, and an icon on top would only be in the way.
            marker.Hidden = (s.Position - camera).Length() < s.Hide;
        }
    }

    /// <summary>True if there is already an icon for the grid this antenna stands on.</summary>
    public static bool Covers(Vector3D antenna)
    {
        if (!_on)
            return false;
        foreach (var s in _seen)
            if ((s.Position - antenna).Length() <= s.Radius + 5)
                return true;
        return false;
    }
}