using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Somebody or something that looks out for enemies.</summary>
/// <param name="Reach">How far it sees, as long as nothing is in between.</param>
/// <param name="Radar">How far its radar finds things, also behind hills. 0 without one.</param>
public readonly record struct Lookout(Vector3D At, double Reach, double Radar);

/// <summary>Who is close enough to see something. Whether a hill is in between is for the game to say.</summary>
public static class Sight
{
    /// <summary>What was seen stays on the screen for so long, so nothing blinks at the edge of a wall.</summary>
    public const double Remembered = 3;

    /// <param name="wide">From the middle of the target to its sides: a big one is seen from further away.</param>
    public static bool OnRadar(Vector3D target, double wide, IReadOnlyList<Lookout> lookouts)
    {
        foreach (var l in lookouts)
            if (l.Radar > 0 && (l.At - target).Length() <= l.Radar + wide)
                return true;
        return false;
    }

    /// <summary>Numbers of the lookouts it is in reach of, the closest first.</summary>
    public static IReadOnlyList<int> Nearest(Vector3D target, double wide, IReadOnlyList<Lookout> lookouts, int most) =>
        Enumerable.Range(0, lookouts.Count).Select(i => (Index: i, Away: (lookouts[i].At - target).Length())).Where(l => l.Away <= lookouts[l.Index].Reach + wide)
            .OrderBy(l => l.Away).Take(most).Select(l => l.Index).ToArray();

    /// <summary>Way up from ground that leans, from nine heights in rows of three: first along one side, then the other.</summary>
    /// <param name="step">Metres between two of them.</param>
    public static Vector3D Leaning(IReadOnlyList<double> heights, double step, Vector3D up, Vector3D side, Vector3D front)
    {
        double along = 0, across = 0;
        for (int i = 0; i < 9; i++)
        {
            along += (i / 3 - 1) * heights[i];
            across += (i % 3 - 1) * heights[i];
        }
        return Vector3D.Normalize(up - side * (along / (6 * step)) - front * (across / (6 * step)));
    }
}
