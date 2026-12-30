using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Where something stands and which way it is turned, seen from something else. Metres.</summary>
public readonly record struct Place(Vector3D At, Quaternion Turn)
{
    public static readonly Place Same = new(Vector3D.Zero, Quaternion.Identity);

    /// <summary>The right one is seen from the left one: grid * block * pivot.</summary>
    public static Place operator *(Place outer, Place inner) => new(outer.Point(inner.At), Quaternion.Normalize(outer.Turn * inner.Turn));

    public Place Inverse
    {
        get
        {
            var back = new Place(Vector3D.Zero, Quaternion.Inverse(Turn));
            return back with { At = -back.Direction(At) };
        }
    }

    public Vector3D Point(Vector3D p) => At + Direction(p);

    /// <summary>In doubles: the game's own does it in floats, which shows on long arms.</summary>
    public Vector3D Direction(Vector3D v)
    {
        var axis = new Vector3D(Turn.X, Turn.Y, Turn.Z);
        Vector3D t = Vector3D.Cross(axis, v) * 2;
        return v + t * Turn.W + Vector3D.Cross(axis, t);
    }

    public bool IsNear(Place other) => (At - other.At).LengthSquared() < 1e-8 && (Direction(new Vector3D(1, 2, 3)) - other.Direction(new Vector3D(1, 2, 3))).LengthSquared() < 1e-8;
}

/// <summary>Two grids held together by a piston, rotor, hinge or connector. <paramref name="By"/>: the block on <paramref name="From"/>.</summary>
public readonly record struct GridLink(Guid By, Guid From, Guid To);

/// <summary>Grids hanging on each other: what hangs on what, and how a joint moves it.</summary>
public static class GridTree
{
    /// <summary>The axis a hinge or rotor turns about and lifts along, seen from its pivot.</summary>
    public static readonly Vector3 Axis = new(0, 0, -1);

    /// <summary>The direction a piston pushes in, seen from its pivot.</summary>
    public static readonly Vector3 Push = new(0, 0, 1);

    /// <summary>All grids that can be reached, the nearest first. Never steps onto <paramref name="not"/>.</summary>
    public static List<Guid> Reach(Guid start, IReadOnlyCollection<GridLink> links, Guid? not = null)
    {
        var found = new List<Guid> { start };
        var known = new HashSet<Guid>(found);
        for (int i = 0; i < found.Count; i++)
            foreach (var link in links)
            {
                Guid other;
                if (link.From == found[i]) other = link.To;
                else if (link.To == found[i]) other = link.From;
                else continue;
                if (other != not && known.Add(other))
                    found.Add(other);
            }
        return found;
    }

    public static Place Extended(Place pivot, double by) => pivot * new Place((Vector3D)Push * by, Quaternion.Identity);

    public static Place Turned(Place pivot, double lift, float angle) => pivot * new Place((Vector3D)Axis * lift, Quaternion.CreateFromAxisAngle(Axis, angle));

    /// <summary>How far the head is turned about the axis, -pi to pi.</summary>
    public static float AngleOf(Place pivot, Place head)
    {
        Quaternion q = Quaternion.Inverse(pivot.Turn) * head.Turn;
        double along = q.X * Axis.X + q.Y * Axis.Y + q.Z * Axis.Z, angle = 2 * Math.Atan2(along, q.W);
        return (float)(angle > Math.PI ? angle - 2 * Math.PI : angle < -Math.PI ? angle + 2 * Math.PI : angle);
    }

    /// <summary>
    /// Which grids move when a joint on <paramref name="baseGrid"/> goes from one pose to another, and how.
    /// The main grid never moves, so if it hangs on the head it is the side of the base that moves.
    /// Null when both sides also hold together in another way.
    /// </summary>
    public static (IReadOnlyList<Guid> Grids, Place By)? Move(Guid main, Guid baseGrid, Guid headGrid, IReadOnlyCollection<GridLink> links, IReadOnlySet<Guid> joint, Place before, Place after)
    {
        var others = links.Where(l => !joint.Contains(l.By)).ToArray();
        var head = Reach(headGrid, others);
        if (head.Contains(baseGrid))
            return null;
        return head.Contains(main) ? (Reach(baseGrid, others), before * after.Inverse) : (head, after * before.Inverse);
    }

    /// <summary>The box around boxes on several grids, in cells of the main one.</summary>
    public static BoundingBoxI Around(IEnumerable<(Place Grid, BoundingBoxI Cells)> boxes, double cell)
    {
        Vector3D min = new(double.PositiveInfinity), max = new(double.NegativeInfinity);
        foreach (var (grid, b) in boxes)
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3D((c & 1) == 0 ? b.Min.X - 0.5 : b.Max.X + 0.5, (c & 2) == 0 ? b.Min.Y - 0.5 : b.Max.Y + 0.5, (c & 4) == 0 ? b.Min.Z - 0.5 : b.Max.Z + 0.5);
                Vector3D at = grid.Point(corner * cell) / cell;
                min = Vector3D.Min(min, at);
                max = Vector3D.Max(max, at);
            }
        // Half a cell back in, and not a cell more for a tiny error.
        return new BoundingBoxI(new Vector3I((int)Math.Floor(min.X + 0.51), (int)Math.Floor(min.Y + 0.51), (int)Math.Floor(min.Z + 0.51)),
            new Vector3I((int)Math.Ceiling(max.X - 0.51), (int)Math.Ceiling(max.Y - 0.51), (int)Math.Ceiling(max.Z - 0.51)));
    }
}
