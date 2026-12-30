using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>
/// One deposit that is being dug up by a station or a person. Ore comes out at an even rate, but the ground is
/// taken away in bites: what a bite gave waits in the bank until it is due.
/// </summary>
public sealed class Dig
{
    /// <summary>The deposit as it was when the digging began. What is left of it is always found inside of that.</summary>
    public required string Name { get; init; }
    public required Vector3D Center { get; init; }
    public required double Reach { get; init; }

    /// <summary>What can still be got at, or null when nothing is left or the ground was not looked at yet.</summary>
    public OreBody? Rest { get; set; }

    /// <summary>The holes to make next, all in the same piece of ore.</summary>
    public Queue<Vector3D> Bites { get; } = new();

    /// <summary>Dug up already but not brought up, and what should have come up by now.</summary>
    public double Bank { get; set; }
    public double Owed { get; set; }

    /// <summary>How far down the shaft to the ore goes.</summary>
    public double Shaft { get; set; }

    /// <summary>The holes that could not be made because nobody is near enough for the ground to be there.</summary>
    public Queue<Vector3D> Later { get; } = new();

    /// <summary>What its drills bring up per minute if the ore was at the surface, and how many they are.</summary>
    public double PerMinute { get; set; }
    public int Drills { get; set; }

    /// <summary>The piece of ore the bites are in, and what each of them is worth when nobody can count it.</summary>
    public Vector3D Piece { get; set; }
    public double Worth { get; set; }

    public static Dig Of(OreBody body) => new() { Name = body.Name, Center = body.Center, Reach = body.Reach };

    public bool Holds(OreBody body) => body.Name == Name && (body.Center - Center).Length() <= Reach + 2;

    /// <summary>Time has passed. Never more than a minute's worth is owed, or one long stop would end in a rush.</summary>
    public void Wait(double perMinute, double seconds) => Owed = Math.Min(Owed + perMinute * seconds / 60, Math.Max(perMinute, 1));
}

/// <summary>Which ground to take away for a deposit. Pure geometry, places in the world in metres.</summary>
public static class Mining
{
    /// <summary>One bite, and how far apart they are so nothing is left between them.</summary>
    public const double BiteRadius = 1.6, BiteStep = 1.8;
    /// <summary>A shaft goes down in pieces of this length.</summary>
    public const double ShaftRadius = 1.1, ShaftPiece = 3;
    /// <summary>The ground this close below whoever digs goes last, so they keep something to stand on.</summary>
    public const double Crust = 2.5;

    /// <summary>What is left of a deposit that can be got at from here, in one piece; null when there is nothing.</summary>
    /// <param name="deep">How far below <paramref name="foot"/> one can dig.</param>
    public static OreBody? Rest(Dig dig, IReadOnlyList<OreBody> bodies, Vector3D foot, Vector3D up, double deep)
    {
        var samples = new List<Vector3D>();
        double amount = 0, spacing = 0, depth = double.PositiveInfinity;
        OreBody? any = null;
        foreach (var body in bodies)
        {
            if (!dig.Holds(body))
                continue;
            int before = samples.Count;
            samples.AddRange(body.Samples.Where(s => Vector3D.Dot(foot - s, up) <= deep));
            if (samples.Count == before)
                continue;
            any = body;
            amount += body.Amount * (samples.Count - before) / body.Samples.Length;
            spacing = Math.Max(spacing, body.Spacing);
            depth = Math.Min(depth, body.Depth);
        }
        return any == null ? null : any with { Samples = samples.ToArray(), Amount = amount, Spacing = spacing, Depth = depth };
    }

    /// <summary>The piece of ore to dig up next: from below the middle outwards, what carries <paramref name="foot"/> last.</summary>
    /// <param name="wide">How far around the foot the ground has to stay.</param>
    public static Vector3D? Next(OreBody? rest, Vector3D foot, Vector3D up, double wide)
    {
        Vector3D? best = null;
        double least = double.PositiveInfinity;
        foreach (var sample in rest?.Samples ?? Array.Empty<Vector3D>())
        {
            double below = Vector3D.Dot(foot - sample, up), key = (foot - sample).Length();
            if (below < Crust && Steering.Along(foot, sample, up).Length() < wide)
                key += 1e6;
            if (key < least)
                (least, best) = (key, sample);
        }
        return best;
    }

    /// <summary>The bites that take away a piece of ore as wide as the samples are apart, the nearest first.</summary>
    public static List<Vector3D> Split(Vector3D sample, double spacing, Vector3D foot)
    {
        int n = Math.Max(1, (int)Math.Ceiling(spacing / BiteStep - 0.01));
        var bites = new List<Vector3D>();
        double step = spacing / n, first = (step - spacing) / 2;
        for (int x = 0; x < n; x++)
            for (int y = 0; y < n; y++)
                for (int z = 0; z < n; z++)
                    bites.Add(sample + new Vector3D(first + x * step, first + y * step, first + z * step));
        return bites.OrderBy(b => (b - foot).LengthSquared()).ToList();
    }

    /// <summary>The deposit without a piece that was dug up, or null when that was the last one.</summary>
    public static OreBody? Without(OreBody rest, Vector3D sample)
    {
        var left = rest.Samples.Where(s => (s - sample).LengthSquared() > 1e-4).ToArray();
        return left.Length == 0 ? null : rest with { Samples = left, Amount = rest.Amount * left.Length / rest.Samples.Length };
    }

    /// <summary>The deposit without the ground that carries somebody who is too heavy to climb out of their own hole.</summary>
    public static OreBody? Spare(OreBody? rest, Vector3D foot, Vector3D up, double wide)
    {
        if (rest == null)
            return null;
        var left = rest.Samples.Where(s => Vector3D.Dot(foot - s, up) >= Crust || Steering.Along(foot, s, up).Length() >= wide).ToArray();
        return left.Length == 0 ? null : rest with { Samples = left, Amount = rest.Amount * left.Length / rest.Samples.Length };
    }

    /// <summary>What a drill digs up per minute at the surface.</summary>
    public static double PerMinute(DrillHead drill, OreBody body, double speed) =>
        body.DrillSeconds > 0 && drill.TimeFactor > 0 ? drill.Volume * body.PerCubicMetre * 60 / (body.DrillSeconds * drill.TimeFactor) * speed : 0;

    /// <summary>Gives every drill the deposit it works on: the one below it, or the one it dug its hole into before.</summary>
    /// <returns>The deposits it knows, new ones too. Also those with nothing left: the ground may only not be there yet.</returns>
    public static List<Dig> Assign(IReadOnlyList<DrillHead> drills, List<Dig> known, IReadOnlyList<OreBody> bodies, Vector3D foot, Vector3D up, double speed)
    {
        double deep = drills.Count == 0 ? 0 : drills.Max(d => d.Down - d.Above + d.Radius);
        var digs = new List<Dig>(known);
        foreach (var dig in digs)
        {
            dig.Rest = Rest(dig, bodies, foot, up, deep);
            (dig.PerMinute, dig.Drills) = (0, 0);
        }
        foreach (var drill in drills)
        {
            var below = OreMap.Under(drill, up, bodies);
            var dig = below == null ? digs.Find(d => d.Rest != null && drill.Takes(d.Name)) : digs.Find(d => d.Holds(below) && d.Rest != null);
            if (dig == null && below != null)
            {
                dig = Dig.Of(below);
                if ((dig.Rest = Rest(dig, bodies, foot, up, deep)) == null)
                    continue;
                digs.Add(dig);
            }
            if (dig?.Rest is not { } rest)
                continue;
            dig.PerMinute += PerMinute(drill, rest, speed);
            dig.Drills++;
        }
        return digs;
    }

    /// <summary>What is still in the ground or on its way up, also in the middle of a piece.</summary>
    public static double Left(Dig dig) => dig.Rest is not { } rest ? dig.Bank
        : rest.Amount + dig.Bank - (dig.Bites.Count == 0 ? 0 : Math.Max(0, rest.Amount / rest.Samples.Length - dig.Worth * dig.Bites.Count));

    public static OreRate? RateOf(Dig dig, double halfSpeedDepth) => dig.Rest is { } rest && dig.PerMinute > 0
        ? new OreRate(dig.Name, dig.PerMinute * OreMap.SpeedAt(rest.Depth, halfSpeedDepth), Left(dig), rest.Depth, dig.Drills) : null;
}
