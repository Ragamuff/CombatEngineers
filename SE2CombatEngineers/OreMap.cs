using System.Globalization;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>One ore deposit. Places are in the world, in metres.</summary>
/// <param name="Samples">Points spread evenly through the ore, <paramref name="Spacing"/> apart.</param>
/// <param name="Depth">From the ground down to its top, 0 if it shows.</param>
/// <param name="Amount">How much ore digging all of it gives.</param>
/// <param name="PerCubicMetre">Ore given by a cubic metre.</param>
/// <param name="DrillSeconds">How long a drill of normal speed takes for one bite.</param>
public sealed record OreBody(string Name, Vector3D Center, double Reach, Vector3D[] Samples, double Spacing, double Depth, double Amount, double PerCubicMetre, double DrillSeconds)
{
    public string Label => LabelWith(0);
    /// <param name="loose">What was broken out of it but not picked up yet, so the number goes down piece by piece and not hole by hole.</param>
    public string LabelWith(double loose) => Told(OreMap.Exact(Amount + loose));
    /// <summary>The same with a round number, which stays the same while somebody digs.</summary>
    public string Rough => Told(OreMap.Round(Amount));
    private string Told(string amount) => $"{Name}, {(Depth < 1 ? "at the surface" : $"{Math.Round(Depth)} m deep")}, {amount}";
}

/// <summary>A drill: the middle of what it bites off, how wide and how much (m3), and its share of the normal time.</summary>
/// <param name="Down">How far it can be lowered from there, in metres.</param>
/// <param name="Pump">Gets only water and oil, which a drill does not.</param>
/// <param name="Any">People by hand: they get everything.</param>
public readonly record struct DrillHead(Vector3D At, double Radius, double Volume, double TimeFactor, double Down = 0, bool Pump = false, bool Any = false)
{
    /// <summary>Whether it can get this ore at all.</summary>
    public bool Takes(string ore) => Any || OreMap.Liquid(ore) == Pump;

    /// <summary>The same drill, with its reach counted from the ground it stands on. One that hangs high above it would else only get down to the surface.</summary>
    public DrillHead FromGround(Vector3D foot, Vector3D up) => this with { Down = Down + Math.Max(0, Vector3D.Dot(At - foot, up)), Above = Math.Max(0, Vector3D.Dot(At - foot, up)) };

    /// <summary>How much of that only leads down to the ground.</summary>
    public double Above { get; init; }

    /// <summary>People with shovels below the middle of a station.</summary>
    public static DrillHead ByHand(Vector3D foot, RuleSettings rules) => new(foot, 2, 33 * rules.ManualMiningDrills, 0.5, rules.ManualMiningMetres, Any: true);
}

/// <summary>What a station's drills bring up from one kind of ore.</summary>
public readonly record struct OreRate(string Name, double PerMinute, double Amount, double Depth, int Drills)
{
    public double Minutes => Amount / PerMinute;
}

public static class OreMap
{
    /// <summary>How deep a station will dig, for the editor. Its drills can hang anywhere: they get down to the ground first.</summary>
    /// <param name="lowered">Metres all pistons together lower them.</param>
    /// <param name="dug">Metres they dig without any piston.</param>
    public static string Reach(IReadOnlyList<DrillHead> drills, double lowered, int pistons, double dug = 0)
    {
        double by = drills.Max(d => d.Radius + d.Down) + dug;
        bool pump = drills.All(d => d.Pump), hand = drills.All(d => d.Any);
        string tool = hand ? "by hand" : pump ? "the pump" : "the drill";
        return $"{(pump ? "Pumps from" : "Digs")} {Math.Round(by + lowered)} m down"
            + (hand ? $", {tool}" : pistons == 0 ? $". Pistons that lower {tool} get it deeper" : FormattableString.Invariant($": {by:0.#} m {tool} itself, {lowered:0.#} m {(pistons == 1 ? "the piston" : $"{pistons} pistons")}"));
    }

    /// <summary>Only a pump gets it.</summary>
    public static bool Liquid(string ore) => ore is "Water" or "Oil";

    /// <summary>The lowest corner of a box that stands somewhere.</summary>
    public static Vector3D Lowest(Place stands, BoundingBox box, Vector3D up) => Enumerable.Range(0, 8)
        .Select(i => stands.Point(new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z)))
        .MinBy(c => Vector3D.Dot(c, up));

    /// <summary>The nearest ore straight below a drill that it can be lowered to, or null.</summary>
    public static OreBody? Under(DrillHead drill, Vector3D up, IReadOnlyList<OreBody> bodies)
    {
        OreBody? best = null;
        double nearest = double.PositiveInfinity;
        foreach (var body in bodies)
        {
            if (!drill.Takes(body.Name))
                continue;
            double wide = drill.Radius + body.Spacing / 2;
            if (Aside(drill.At - body.Center, out _) > body.Reach + wide)
                continue;
            foreach (var sample in body.Samples)
                if (Aside(drill.At - sample, out double below) <= wide && below >= -wide && below <= wide + drill.Down && below < nearest)
                    (nearest, best) = (below, body);
        }
        return best;

        double Aside(Vector3D to, out double along)
        {
            along = Vector3D.Dot(to, up);
            return (to - up * along).Length();
        }
    }

    /// <summary>The share of the full speed at a depth: it takes time to bring ore up.</summary>
    public static double SpeedAt(double depth, double halfSpeedDepth) => 1 / (1 + Math.Max(depth, 0) / Math.Max(halfSpeedDepth, 1));

    /// <summary>What the drills get per minute, each from the first ore below it. Deep ore takes longer.</summary>
    /// <param name="speed">How fast a station mines at the surface compared to the bare drill.</param>
    public static List<OreRate> Rates(IEnumerable<DrillHead> drills, Vector3D up, IReadOnlyList<OreBody> bodies, double speed, double halfSpeedDepth) => drills
        .Select(d => (Drill: d, Body: Under(d, up, bodies))).Where(x => x.Body is { DrillSeconds: > 0 } && x.Drill.TimeFactor > 0)
        .GroupBy(x => x.Body!.Name)
        .Select(g => new OreRate(g.Key, g.Sum(x => x.Drill.Volume * x.Body!.PerCubicMetre * 60 / (x.Body.DrillSeconds * x.Drill.TimeFactor) * speed * SpeedAt(x.Body.Depth, halfSpeedDepth)),
            g.Select(x => x.Body!).Distinct().Sum(b => b.Amount), g.Min(x => x.Body!.Depth), g.Count()))
        .OrderByDescending(r => r.PerMinute).ToList();

    public static string Text(OreRate rate) =>
        $"{rate.Name}: {Round(rate.PerMinute)} per minute, {(rate.Minutes < 1 ? "gone in less than a minute" : $"lasts about {Time(rate.Minutes)}")}";

    /// <summary>What to tell about a station: in short, and in full for the window. Nothing if it has no drills.</summary>
    public static (string[] Short, string[] Full) Report(IReadOnlyList<DrillHead> drills, Vector3D up, IReadOnlyList<OreBody> bodies, double speed, double halfSpeedDepth)
    {
        if (drills.Count == 0)
            return (Array.Empty<string>(), Array.Empty<string>());
        string reach = $"{Math.Round(drills.Max(d => d.Down - d.Above + d.Radius))} m";
        var rates = Rates(drills, up, bodies, speed, halfSpeedDepth);
        if (rates.Count > 0)
            return (rates.Select(Text).ToArray(), rates.SelectMany(Lines).Append($"Digs {reach} down").ToArray());
        // Maybe there is some that more pistons would get to.
        var deeper = drills.Select(d => Under(d with { Down = double.PositiveInfinity }, up, bodies)).OfType<OreBody>().MinBy(b => b.Depth);
        if (deeper == null)
            return (new[] { "No ore below it." }, new[] { "No ore below it." });
        return (new[] { $"{deeper.Name} is {Math.Round(deeper.Depth)} m deep, it only digs {reach} down." }, new[]
        {
            Left(deeper.Name, deeper.Amount, deeper.Depth), $"Out of reach: it only digs {reach} down, more pistons get it deeper",
        });
    }

    /// <summary>The same in full, for the window in the top left corner: a line for how much and one for how fast.</summary>
    public static IEnumerable<string> Lines(OreRate rate)
    {
        yield return Left(rate.Name, rate.Amount, rate.Depth);
        yield return $"{Round(rate.PerMinute)} per minute, {(rate.Minutes < 1 ? "gone in less than a minute" : $"lasts about {Time(rate.Minutes)}")}";
    }

    private static string Left(string name, double amount, double depth) => $"{name}: {Exact(amount)} left, {(depth < 1 ? "at the surface" : $"{Math.Round(depth)} m deep")}";

    private static string Time(double minutes) => minutes < 120 ? $"{Math.Round(minutes)} min" : minutes < 48 * 60 ? $"{Math.Round(minutes / 60)} hours" : $"{Math.Round(minutes / 1440)} days";

    /// <summary>To the last piece, so one sees it go down: 73 412.</summary>
    public static string Exact(double amount) => Math.Floor(Math.Max(amount, 0) + 1e-6).ToString("#,0", CultureInfo.InvariantCulture).Replace(',', ' ');

    /// <summary>
    /// How much there is after the ground was measured again. The steps it is measured in are rougher than what was
    /// counted while digging, so a little more than before is not believed: ore doesn't grow.
    /// </summary>
    public static double Settle(double before, double measured) => measured > before && measured < before * 1.05 + 200 ? before : measured;

    /// <summary>Two digits are enough: 23 000, 1.4 million.</summary>
    public static string Round(double amount)
    {
        if (amount >= 999_500)
            return (amount / 1e6).ToString(amount < 9.95e6 ? "0.0" : "0", CultureInfo.InvariantCulture) + " million";
        double step = amount >= 100 ? Math.Pow(10, Math.Floor(Math.Log10(amount)) - 1) : 1;
        return (Math.Round(amount / step) * step).ToString("#,0", CultureInfo.InvariantCulture).Replace(',', ' ');
    }

    /// <summary>Joins boxes that touch or overlap: the game reports one deposit in pieces.</summary>
    public static List<BoundingBoxI> Join(IEnumerable<BoundingBoxI> boxes)
    {
        var joined = new List<BoundingBoxI>();
        foreach (var box in boxes)
        {
            var grown = box;
            for (int i = joined.Count - 1; i >= 0; i--)
                if (Touch(joined[i], grown))
                {
                    grown = new BoundingBoxI(Vector3I.Min(joined[i].Min, grown.Min), Vector3I.Max(joined[i].Max, grown.Max));
                    joined.RemoveAt(i);
                    i = joined.Count; // the bigger one may touch others now
                }
            joined.Add(grown);
        }
        return joined;

        static bool Touch(BoundingBoxI a, BoundingBoxI b) =>
            a.Min.X <= b.Max.X + 1 && b.Min.X <= a.Max.X + 1 && a.Min.Y <= b.Max.Y + 1 && b.Min.Y <= a.Max.Y + 1 && a.Min.Z <= b.Max.Z + 1 && b.Min.Z <= a.Max.Z + 1;
    }
}
