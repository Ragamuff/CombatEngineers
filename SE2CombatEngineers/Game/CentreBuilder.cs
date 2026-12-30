using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Puts up the bigger building when a population centre has outgrown its own. That takes a design of the new
/// stage and room for it; until both are there the old building stays and the window says why.
/// </summary>
internal static class CentreBuilder
{
    private const double SecondsBetweenLooks = 3;
    private static double _next;
    private static volatile bool _busy;
    private static volatile IReadOnlyList<(Vector3D At, string Why)> _why = Array.Empty<(Vector3D, string)>();

    /// <summary>Why the centre that stands here still has its old building, or null.</summary>
    public static string? Why(Vector3D at) => _why.FirstOrDefault(w => Cable.Near(w.At, at)).Why;

    /// <summary>World step of the command view.</summary>
    public static void World(Session client, Commander? commander, RuleSettings rules)
    {
        if (_busy || CentreLife.Swapping || RtsView.Now < _next)
            return;
        _next = RtsView.Now + SecondsBetweenLooks;
        var why = new List<(Vector3D, string)>();
        foreach (var centre in WorldState.Centres)
        {
            if (!centre.Running || centre.Stage <= centre.Built)
                continue;
            if (Array.Find(GridScanner.Grids, g => GridScanner.Alive(g.Entity) && GridRules.People(g.Blocks) > 0 && Cable.Near(ConveyorTool.StandsOf(g.Entity).At, centre.At)) is not { } old)
                continue; // the view is elsewhere
            var design = Designs.All.Where(d => !d.Renegade && d.AsBuilding && d.Category.Complete && d.Group == DesignGroups.Population && GridRules.StageOf(d.Blocks, rules) is var stage && stage > centre.Built && stage <= centre.Stage)
                .OrderByDescending(d => GridRules.StageOf(d.Blocks, rules)).ThenByDescending(d => d.Own).FirstOrDefault();
            if (design == null)
            {
                why.Add((centre.At, $"Its building stays: there is no finished design of a {GridRules.Centre(centre.Stage)} yet."));
                continue;
            }
            var place = PlaceFor(old, design, out int fit, out int docked);
            if (InTheWay(old, design, place, commander) is { } thing)
            {
                why.Add((centre.At, $"No room for \"{design.Name}\": {thing} is in the way."));
                continue;
            }
            _busy = true;
            Log.Write($"Growing: \"{design.Name}\" takes over {fit} of {docked} docked connectors.");
            _ = GrowAsync(client, old, design, place, centre);
            break;
        }
        _why = why;
    }

    /// <summary>Turned the same way, with its connectors where those of the old one are docked; otherwise on the same spot and level.</summary>
    private static WorldTransform PlaceFor(ScannedGrid old, Design design, out int fit, out int docked)
    {
        var stands = ConveyorTool.StandsOf(old.Entity);
        Vector3 up = RtsView.UpAt(stands.At);
        var box = GridScanner.LocalBox(old.Entity)!.Value;
        Vector3D middle = stands.Point((Vector3D)(box.Min + box.Max) / 2);
        double lowest = 0;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            lowest = Math.Min(lowest, Vector3D.Dot(stands.Point(corner) - middle, (Vector3D)up));
        }
        // A building that stands upright keeps its exact heading, so it stays in line with its neighbours.
        bool upright = Vector3D.Dot(stands.Direction(new Vector3D(0, 1, 0)), (Vector3D)up) > 0.98;
        var turn = upright ? stands.Turn : SitePlanner.Upright((Vector3)stands.Direction(new Vector3D(0, 0, -1)), up, 0);
        (var at, fit, docked) = GridSnap.Over(SitePlanner.Origin(middle + (Vector3D)up * lowest, turn, design.Bounds), turn, design.Ports, old.Ports.Select(p => p.On(stands)).ToArray());
        return new WorldTransform(at, turn);
    }

    /// <summary>Conveyors are never in the way: they have to lead up to the building.</summary>
    private static string? InTheWay(ScannedGrid old, Design design, WorldTransform place, Commander? commander)
    {
        var box = new BoundingBoxD((Vector3D)design.Bounds.Min, (Vector3D)design.Bounds.Max);
        var body = WorldTransform.TransformOriented(in box, place);
        body.HalfExtent = new Vector3D(Math.Max(body.HalfExtent.X - 0.25, 0.1), Math.Max(body.HalfExtent.Y - 0.25, 0.1), Math.Max(body.HalfExtent.Z - 0.25, 0.1));
        foreach (var grid in GridScanner.Grids)
            if (!ReferenceEquals(grid.Entity, old.Entity) && !grid.Category.Line && GridScanner.Bounds(grid.Entity) is { } other && body.Intersects(in other))
                return $"\"{grid.Name}\"";
        if (Construction.Blocks(body) is { } site)
            return $"the building site of \"{site}\"";
        return commander != null && GridScanner.Bounds(commander.Entity) is { } person && body.Intersects(in person) ? "your commander" : null;
    }

    private static async System.Threading.Tasks.Task GrowAsync(Session client, ScannedGrid old, Design design, WorldTransform place, Centre centre)
    {
        bool begun = false, placed = false;
        try
        {
            var bundle = await System.Threading.Tasks.Task.Run(design.Load);
            if (bundle == null)
            {
                Log.Write($"Growing: \"{design.Name}\" can't be loaded.");
                return;
            }
            CentreLife.BeginSwap(new CentreLife.Swap(centre.At, old.Blocks.Sum(b => b.Count), place.Position, design.Blocks.Sum(b => b.Count), RtsView.Now + 30));
            begun = true;
            var pasted = bundle.CloneBundle();
            OwnershipSessionComponent.ChangeOwnership(pasted, client.Get<ClientPlayersSessionComponent>().LocalPlayerIdentity);
            using var ours = FactoryWorld.Placing();
            var result = await BlockPlacerNetworkStories.PlaceStandalone(client, new BlockPlacerNetworkStories.NewGridArgs { Transform = place, Static = true }, pasted,
                Vector3I.Zero, Vector3I.Zero, new MatrixI(IntegerOrientation.Identity), null, default);
            placed = result is { BlocksBuilt: > 0 };
            if (!placed)
            {
                Log.Write($"Growing: the game did not place \"{design.Name}\".");
                return;
            }
            BuildTool.OnGrown(place.Position, RtsView.IsSelected(old.Entity));
            BuildTool.Say($"\"{old.Name}\" has grown into a {GridRules.Centre(GridRules.StageOf(design.Blocks, RtsView.Rules))}.", 8);
            Log.Write($"Growing: \"{old.Name}\" replaced by \"{design.Name}\".");
        }
        catch (Exception ex) { Log.Write($"Growing failed: {ex}"); }
        finally
        {
            if (begun)
                CentreLife.EndSwap(placed);
            if (!placed)
                _next = RtsView.Now + 30; // not over and over
            _busy = false;
        }
    }
}
