using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>A cable between the tips of two power connectors, in the world.</summary>
public readonly record struct Cable(Vector3D A, Vector3D B)
{
    /// <summary>Two ends this close are the same connector. The game moves grids a little when it loads them.</summary>
    public const double Same = 0.5;

    public bool Joins(Vector3D a, Vector3D b) => Near(A, a) && Near(B, b) || Near(A, b) && Near(B, a);

    public static bool Near(Vector3D a, Vector3D b) => (a - b).LengthSquared() < Same * Same;

    /// <summary>The points of a cable that hangs between its ends. <paramref name="up"/> is away from the ground.</summary>
    public Vector3D[] Hang(Vector3 up, int pieces)
    {
        double sag = Math.Clamp((B - A).Length() * 0.03, 0.05, 2);
        var points = new Vector3D[pieces + 1];
        for (int i = 0; i <= pieces; i++)
        {
            double t = i / (double)pieces;
            points[i] = A + (B - A) * t - (Vector3D)up * (sag * 4 * t * (1 - t));
        }
        return points;
    }

    /// <summary>How many cables end at one of these connectors.</summary>
    public static int At(IReadOnlyList<Cable> cables, IReadOnlyList<Vector3D> tips) => cables.Count(c => tips.Any(t => Near(c.A, t) || Near(c.B, t)));

    /// <summary>The list with this cable added, or without it if it was there.</summary>
    public static (Cable[] Cables, bool Connected) Switch(IReadOnlyList<Cable> cables, Vector3D a, Vector3D b)
    {
        var without = cables.Where(c => !c.Joins(a, b)).ToArray();
        return without.Length < cables.Count ? (without, false) : (without.Append(new Cable(a, b)).ToArray(), true);
    }
}
