using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Puts an outpost near the commander when our world is started new. Client scene.</summary>
internal static class StartOutpost
{
    private const double SecondsBefore = 0.5, SecondsBetween = 1.5;
    private const int MostTries = 25;
    private static double _next;
    private static int _left;
    private static volatile bool _busy;
    private static bool _reading;

    /// <summary>A new world was just set up.</summary>
    public static void Begin()
    {
        _reading = false;
        _left = MostTries;
        _next = RtsView.Now + SecondsBefore;
    }

    public static void Forget() => _left = 0;

    public static void Step(Session client, Entity commander)
    {
        if (_left <= 0 || _busy)
            return;
        // The designs can be read already while it waits.
        if (Designs.All.Count == 0 && _left == MostTries && !_reading)
        {
            _reading = true;
            Designs.Refresh(client, RtsView.Rules);
        }
        if (RtsView.Now < _next)
            return;
        _next = RtsView.Now + SecondsBetween;
        _left--;
        var rules = RtsView.Rules;
        if (Designs.All.Count == 0)
        {
            Designs.Refresh(client, rules);
            return;
        }
        var outposts = Designs.All.Where(d => !d.Renegade && d.AsBuilding && GridRules.People(d.Blocks) > 0 && GridRules.StageOf(d.Blocks, rules) == 0).ToList();
        // The player's own first, as long as nothing is missing in it.
        var design = outposts.FirstOrDefault(d => d.Own && d.Group == DesignGroups.Population) ?? outposts.FirstOrDefault(d => d.Group == DesignGroups.Population)
            ?? outposts.FirstOrDefault(d => d.Key.StartsWith("default:", StringComparison.Ordinal));
        if (design == null)
        {
            _left = 0;
            Log.Write("Start: there is no design of an outpost to place.");
            return;
        }
        if (Place(client, design, commander.Data.GetWorldTransform().Position, rules) is not { } at)
        {
            if (_left == 0)
                Log.Write("Start: no place for an outpost was found.");
            return;
        }
        _busy = true;
        _ = PutAsync(client, design, at);
    }

    private static async System.Threading.Tasks.Task PutAsync(Session client, Design design, WorldTransform at)
    {
        try
        {
            var bundle = await System.Threading.Tasks.Task.Run(design.Load);
            if (bundle != null && await BuildTool.PlaceAsync(client, bundle, design, at, byPlayer: false))
            {
                _left = 0;
                Log.Write($"Start: outpost \"{design.Name}\" placed, {(design.Group == DesignGroups.Population ? "complete" : "unfinished")}.");
            }
        }
        catch (Exception ex) { Log.Write($"Start: the outpost was not placed: {ex}"); }
        finally { _busy = false; }
    }

    /// <summary>The flattest spot around, not too close and not on anything.</summary>
    private static WorldTransform? Place(Session client, Design design, Vector3D from, RuleSettings rules)
    {
        var taken = client.GetEntitiesOfType<CubeGridComponent>().Select(GridScanner.Bounds).OfType<OrientedBoundingBoxD>().ToList();
        double half = Math.Max(design.Bounds.Max.X - design.Bounds.Min.X, design.Bounds.Max.Z - design.Bounds.Min.Z) / 2;
        WorldTransform? best = null;
        double flattest = double.PositiveInfinity;
        Vector3 up = RtsView.UpAt(from), side = Vector3.CalculatePerpendicularVector(up), front = Vector3.Cross(up, side);
        foreach (double away in new[] { 45.0, 60, 80, 110 })
        {
            for (int i = 0; i < 12; i++)
            {
                double angle = i * Math.PI / 6;
                Vector3D aim = from + ((Vector3D)side * Math.Cos(angle) + (Vector3D)front * Math.Sin(angle)) * (away + half);
                Vector3 there = RtsView.UpAt(aim);
                if (RtsView.NaturalGround(aim, there) is not { } middle)
                    continue;
                var turn = SitePlanner.Upright((Vector3)(from - middle), there, 0); // its front to the commander
                var heights = new List<double>(9);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        if (RtsView.NaturalGround(middle + (Vector3D)(turn * new Vector3((float)(x * half), 0, (float)(z * half))), there) is { } ground)
                            heights.Add(Vector3D.Dot(ground - middle, (Vector3D)there));
                if (heights.Count < 9)
                    continue;
                (double underside, bool steep) = SitePlanner.Stand(heights, 2 * half, true, rules.MaxSlopeDegrees);
                double rough = heights.Max() - heights.Min();
                if (steep || rough >= flattest)
                    continue;
                var place = new WorldTransform(SitePlanner.Origin(middle + (Vector3D)there * underside, turn, design.Bounds), turn);
                var box = new BoundingBoxD((Vector3D)design.Bounds.Min, (Vector3D)design.Bounds.Max);
                var body = WorldTransform.TransformOriented(in box, place);
                if (taken.Any(t => body.Intersects(in t)))
                    continue;
                (best, flattest) = (place, rough);
            }
            if (best != null && flattest < 2.5)
                break;
        }
        return best;
    }
}
