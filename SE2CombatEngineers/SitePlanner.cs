using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Geometry of putting a design down: where the mouse points, how it stands and how deep it sits.</summary>
public static class SitePlanner
{
    /// <summary>How far a building is sunk at least, so the game counts it as anchored in the ground.</summary>
    public const double Sink = 0.4;
    private const int MaxSteps = 160;

    /// <summary>First point along the ray that is on the ground, or null. <paramref name="height"/> is metres above ground.</summary>
    public static Vector3D? GroundAlong(Vector3D origin, Vector3D direction, Func<Vector3D, double?> height, double reach)
    {
        double before = 0;
        double? h = height(origin);
        if (h is not > 0)
            return null;
        double t = 0;
        for (int i = 0; i < MaxSteps && t < reach; i++)
        {
            before = t;
            // Half the height is safe on anything but overhanging cliffs; the minimum keeps grazing rays going.
            t += Math.Max(h.Value * 0.5, 0.5 + t * 0.002);
            h = height(origin + direction * t);
            if (h == null)
                return null;
            if (h > 0)
                continue;
            for (int k = 0; k < 24 && t - before > 0.01; k++)
            {
                double middle = (before + t) / 2;
                if (height(origin + direction * middle) is > 0) before = middle;
                else t = middle;
            }
            return origin + direction * t;
        }
        return null;
    }

    /// <summary>The ways a design can be tipped, in the order the tip key goes through them.</summary>
    public static readonly IReadOnlyList<Quaternion> Tips = new[]
    {
        Quaternion.Identity,
        Quaternion.CreateFromAxisAngle(new Vector3(1, 0, 0), MathF.PI / 2),
        Quaternion.CreateFromAxisAngle(new Vector3(1, 0, 0), MathF.PI),
        Quaternion.CreateFromAxisAngle(new Vector3(1, 0, 0), -MathF.PI / 2),
        Quaternion.CreateFromAxisAngle(new Vector3(0, 0, 1), MathF.PI / 2),
        Quaternion.CreateFromAxisAngle(new Vector3(0, 0, 1), -MathF.PI / 2),
    };

    /// <summary>The box around a box after it has been tipped.</summary>
    public static BoundingBox Tipped(BoundingBox box, Quaternion tip)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            Vector3 c = tip * new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            min = new(Math.Min(min.X, c.X), Math.Min(min.Y, c.Y), Math.Min(min.Z, c.Z));
            max = new(Math.Max(max.X, c.X), Math.Max(max.Y, c.Y), Math.Max(max.Z, c.Z));
        }
        return new BoundingBox(min, max);
    }

    /// <summary>Upright orientation looking along <paramref name="heading"/>, turned by <paramref name="yaw"/> radians.</summary>
    public static Quaternion Upright(Vector3 heading, Vector3 up, float yaw)
    {
        Vector3 flat = heading - up * Vector3.Dot(heading, up);
        if (flat.LengthSquared() < 1e-4f)
        {
            Vector3 any = Math.Abs(up.Y) < 0.9f ? new Vector3(0, 1, 0) : new Vector3(1, 0, 0);
            flat = any - up * Vector3.Dot(any, up);
        }
        return Quaternion.CreateFromAxisAngle(up, yaw) * Quaternion.CreateFromForwardUp(Vector3.Normalize(flat), up);
    }

    /// <summary>How far along a line of sight it enters a box, or null when it passes by. 0 from inside.</summary>
    /// <param name="stands">Where the box is and how it is turned.</param>
    public static double? Enters(Vector3D eye, Vector3D look, Place stands, BoundingBox box)
    {
        Vector3D from = stands.Inverse.Point(eye), along = stands.Inverse.Direction(look);
        double first = 0, last = double.PositiveInfinity;
        foreach (var (at, way, low, high) in new[] { (from.X, along.X, box.Min.X, box.Max.X), (from.Y, along.Y, box.Min.Y, box.Max.Y), (from.Z, along.Z, box.Min.Z, box.Max.Z) })
        {
            if (Math.Abs(way) < 1e-9)
            {
                if (at < low || at > high)
                    return null;
                continue;
            }
            double a = (low - at) / way, b = (high - at) / way;
            (first, last) = (Math.Max(first, Math.Min(a, b)), Math.Min(last, Math.Max(a, b)));
        }
        return first <= last ? first : null;
    }

    /// <summary>The nearest place beside something, straight away from its middle to where somebody is.</summary>
    /// <param name="away">How far a place is from its walls, 0 inside.</param>
    /// <param name="keep">How far to stay away from them, <paramref name="most"/>: from its middle to its farthest corner.</param>
    public static Vector3D Beside(Vector3D at, Vector3D middle, Vector3D up, Func<Vector3D, double> away, double keep, double most)
    {
        Vector3D side = Steering.Along(middle, at, up);
        if (side.Length() < 0.5)
            side = Vector3D.Cross(up, Math.Abs(up.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0));
        side = Vector3D.Normalize(side);
        double far = 0;
        while (far < most + keep && away(middle + side * far) < keep)
            far += 0.5;
        return middle + side * far;
    }

    /// <summary>World position of the grid's own origin when the middle of the tipped box's underside is at <paramref name="foot"/>.</summary>
    public static Vector3D Origin(Vector3D foot, Quaternion upright, BoundingBox tipped) =>
        foot - (Vector3D)(upright * new Vector3((tipped.Min.X + tipped.Max.X) / 2, tipped.Min.Y, (tipped.Min.Z + tipped.Max.Z) / 2));

    /// <summary>
    /// Height of the underside above the point under the mouse, from ground heights under the footprint.
    /// Buildings go into the ground, units stand clear of it. TooSteep only matters for buildings.
    /// </summary>
    public static (double Underside, bool TooSteep) Stand(IReadOnlyList<double> heights, double longestSide, bool building, double maxSlopeDegrees)
    {
        double low = heights.Min(), high = heights.Max();
        return building
            ? (heights.Average() - Sink, high - low > 2.5 + longestSide * Math.Tan(maxSlopeDegrees * Math.PI / 180))
            : (high + 0.3, false);
    }

    /// <summary>
    /// Places footprints in rows with a gap between them. Returns each one's corner and the size of the
    /// whole area, all in grid cells.
    /// </summary>
    public static (IReadOnlyList<(int X, int Z)> Corners, int Width, int Depth) Pack(IReadOnlyList<(int X, int Z)> sizes, int gap)
    {
        double area = sizes.Sum(s => (double)(s.X + gap) * (s.Z + gap));
        int rowLimit = Math.Max((int)Math.Ceiling(Math.Sqrt(area) * 1.15), sizes.Max(s => s.X) + 2 * gap);
        var corners = new (int, int)[sizes.Count];
        int x = gap, z = gap, rowDepth = 0, width = 0;
        // Deep ones first, so a row isn't mostly empty behind small things.
        foreach (int i in Enumerable.Range(0, sizes.Count).OrderByDescending(i => sizes[i].Z))
        {
            if (x > gap && x + sizes[i].X + gap > rowLimit)
            {
                x = gap;
                z += rowDepth + gap;
                rowDepth = 0;
            }
            corners[i] = (x, z);
            x += sizes[i].X + gap;
            width = Math.Max(width, x);
            rowDepth = Math.Max(rowDepth, sizes[i].Z);
        }
        return (corners, width, z + rowDepth + gap);
    }
}