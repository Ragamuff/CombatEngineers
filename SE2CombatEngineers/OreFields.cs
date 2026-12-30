using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>What a deposit becomes in our world.</summary>
/// <param name="Top">From the ground down to its top, in metres; a little below 0 when it shows at the surface.</param>
/// <param name="Kind">"Coal", "Oil", "Water", or null to stay what it was.</param>
public readonly record struct OreField(double Top, double Radius, string? Kind);

/// <summary>A deposit of the starting area.</summary>
/// <param name="Bearing">Direction from the start, in degrees.</param>
public readonly record struct StartOre(string Name, double Bearing, double Away, double Radius);

/// <summary>
/// Where ore lies in our world. Around the start there are a few patches that show at the surface, enough to begin
/// with. Further out deposits are fewer than in the normal game but bigger, and the further the deeper.
/// </summary>
public static class OreFields
{
    /// <summary>Nothing but the starting patches is closer than this, in metres.</summary>
    public const double StartArea = 500;
    /// <summary>No ore lies deeper, in metres.</summary>
    public const double Deepest = 200;
    /// <summary>How many of the game's deposits stay: a few near the start, more where they are deep and big.</summary>
    private const double KeepNear = 0.08, KeepFar = 0.2;
    private const double TopAtStart = -1.5;

    public static readonly StartOre[] Start =
    {
        new("Iron", 0, 130, 10), new("Coal", 51, 170, 8.5), new("Water", 103, 160, 8.5), new("Nickel", 154, 190, 6.5),
        new("Silicon", 206, 170, 7), new("Copper", 257, 200, 6.5), new("Oil", 309, 180, 7.5),
        // Only a little of these.
        new("Magnesium", 26, 230, 4), new("Gold", 180, 280, 4), new("Chromium", 77, 300, 4), new("Cobalt", 129, 260, 4), new("Silver", 232, 240, 4), new("Lead", 283, 240, 4), new("Titanium", 206, 260, 4),
        // What reactors burn, a little further out.
        new("Uranium", 335, 320, 5),
    };

    public static double StartTop => TopAtStart;

    /// <summary>Null: no deposit here. The same place always gives the same answer, so a saved world stays as it was.</summary>
    /// <param name="away">From the start, along the ground.</param>
    /// <param name="far">Where deposits are as big and deep as they get.</param>
    public static OreField? At(double away, double far, int seed, Vector3 place)
    {
        if (away < StartArea)
            return null;
        var random = new Random(HashCode(seed, place));
        double f = Math.Clamp((away - StartArea) / Math.Max(far - StartArea, 1), 0, 1);
        if (random.NextDouble() >= KeepNear + (KeepFar - KeepNear) * f)
            return null;
        double radius = (9 + 13 * f) * (0.75 + 0.5 * random.NextDouble());
        double top = (10 + 90 * f) * (0.6 + 0.8 * random.NextDouble());
        top = Math.Min(top, Deepest - 2 * radius);
        double kind = random.NextDouble();
        return new OreField(top, radius, kind < 0.12 ? "Coal" : kind < 0.22 ? "Oil" : kind < 0.32 ? "Water" : null);
    }

    /// <summary>Directions to the starting patches, seen from the middle of the planet.</summary>
    public static IEnumerable<(StartOre Ore, Vector3D Direction)> Around(Vector3D home, double planetRadius)
    {
        Vector3D up = Vector3D.Normalize(home);
        Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0)));
        Vector3D front = Vector3D.Cross(side, up);
        foreach (var ore in Start)
        {
            double turn = ore.Bearing * Math.PI / 180;
            yield return (ore, Vector3D.Normalize(up * planetRadius + (front * Math.Cos(turn) + side * Math.Sin(turn)) * ore.Away));
        }
    }

    /// <summary>Directions the opponent's start could lie in, all as far from the player's, seen from the middle of the planet.</summary>
    public static IEnumerable<Vector3D> Opposite(Vector3D home, double planetRadius, double away)
    {
        for (int i = 0; i < 24; i++)
            yield return Aside(home, planetRadius, i * 15, away);
    }

    /// <summary>The direction to a place so far away along the ground.</summary>
    private static Vector3D Aside(Vector3D home, double planetRadius, double bearing, double away)
    {
        Vector3D up = Vector3D.Normalize(home);
        Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0)));
        Vector3D front = Vector3D.Cross(side, up);
        double turn = bearing * Math.PI / 180, round = away / planetRadius;
        return up * Math.Cos(round) + (front * Math.Cos(turn) + side * Math.Sin(turn)) * Math.Sin(round);
    }

    /// <summary>The flattest of some places for a base with its patches, dry ones first.</summary>
    /// <param name="height">Of the ground in a direction, from the middle of the planet. <paramref name="sea"/>: the same of the water.</param>
    public static Vector3D? Flattest(IEnumerable<Vector3D> places, double planetRadius, Func<Vector3D, double?> height, double sea)
    {
        Vector3D? best = null;
        (bool Wet, double Rough) least = (true, double.PositiveInfinity);
        foreach (var place in places)
        {
            var heights = new List<double>();
            foreach (double away in new[] { 0.0, 60, 120, 200 })
                for (int i = 0; i < (away == 0 ? 1 : 8); i++)
                    if (height(Aside(place, planetRadius, i * 45, away)) is { } ground)
                        heights.Add(ground);
            if (heights.Count < 25)
                continue;
            var now = (Wet: heights.Min() < sea + 3, Rough: heights.Max() - heights.Min());
            if (now.CompareTo(least) < 0)
                (best, least) = (place, now);
        }
        return best;
    }

    /// <summary>Along the ground between two places, both seen from the middle of the planet.</summary>
    public static double Distance(Vector3D a, Vector3D b, double planetRadius)
    {
        Vector3D x = Vector3D.Normalize(a), y = Vector3D.Normalize(b);
        return 2 * Math.Asin(Math.Min(1, (x - y).Length() / 2)) * planetRadius;
    }

    /// <summary>System.HashCode differs between runs of the game, this doesn't.</summary>
    private static int HashCode(int seed, Vector3 place)
    {
        unchecked
        {
            uint h = (uint)seed * 2654435761;
            foreach (float part in new[] { place.X, place.Y, place.Z })
            {
                h ^= (uint)(int)Math.Round(part);
                h = (h ^ h >> 15) * 2246822519;
                h = (h ^ h >> 13) * 3266489917;
            }
            return (int)(h ^ h >> 16);
        }
    }
}
