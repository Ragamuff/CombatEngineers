using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Finds the grids one sees for those Fleet knows on the server side. Client scene, while the command view is on.</summary>
internal static class Crafts
{
    private const double Near = 12, SecondsBetweenLooks = 0.3;
    private static volatile IReadOnlyDictionary<Entity, int> _ids = new Dictionary<Entity, int>(); // replaced as a whole
    private static double _next;

    public static void Clear() => _ids = new Dictionary<Entity, int>();

    /// <summary>Any thread. What Fleet knows about a grid one sees.</summary>
    public static Ship? ShipOf(Entity grid) => _ids.TryGetValue(grid, out int id) ? Fleet.Ships.FirstOrDefault(s => s.Id == id) : null;

    /// <summary>The grid one sees, or null when it is too far from the view.</summary>
    public static ScannedGrid? Seen(int id) => Array.Find(GridScanner.Grids, g => GridScanner.Alive(g.Entity) && _ids.TryGetValue(g.Entity, out int own) && own == id);

    public static void Step()
    {
        if (RtsView.Now < _next)
            return;
        _next = RtsView.Now + SecondsBetweenLooks;
        var ships = Fleet.Ships;
        var known = _ids.Where(k => GridScanner.Alive(k.Key) && ships.Any(s => s.Id == k.Value)).ToDictionary(k => k.Key, k => k.Value);
        var free = ships.Where(s => !known.ContainsValue(s.Id)).ToList();
        foreach (var grid in GridScanner.Grids)
        {
            if (free.Count == 0)
                break;
            if (known.ContainsKey(grid.Entity) || !GridScanner.Alive(grid.Entity))
                continue;
            Vector3D at = grid.Entity.Data.GetWorldTransform().Position;
            if (free.Where(s => s.Name == grid.Name && (s.At - at).Length() < Near).MinBy(s => (s.At - at).LengthSquared()) is not { } ship)
                continue;
            known[grid.Entity] = ship.Id;
            free.Remove(ship);
        }
        _ids = known;
    }
}
