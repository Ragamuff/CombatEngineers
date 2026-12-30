using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

public enum LinePart { Connector, Straight, Short, Slice, Curve }

/// <summary>One block of a conveyor line. <paramref name="At"/>: as the game stores it on a grid.</summary>
public readonly record struct LineBlock(LinePart Part, Place At);

/// <summary>A straight stretch from one corner to the next, or to the face of the connector at the end.</summary>
public readonly record struct Leg(Vector3D Along, double Length);

/// <summary>
/// Lays a conveyor from the face of one connector to that of another. It starts and ends with a connector of
/// its own. Everything is seen from the grid it starts at and fits its cells.
/// </summary>
public static class ConveyorLine
{
    /// <summary>Measures of the game's blocks, in metres. Openings are at (0.125, 0.125) seen along the conveyor.</summary>
    /// <param name="Connector">Length of a connector, <paramref name="Face"/>: where its face is along its own Z.</param>
    /// <param name="Bend">From an opening of the curve to its corner; the corner is at <paramref name="CornerY"/>, <paramref name="CornerZ"/>.</param>
    /// <param name="Straights">Longest first. Back: where the rear opening is along its own Z.</param>
    public sealed record Measures(double Width, double Connector, double Face, double Bend, double CornerY, double CornerZ, (LinePart Part, double Length, double Back)[] Straights);

    public static readonly Measures Large = new(1.5, 1, -0.375, 1.25, -0.125, 0.375, new[] { (LinePart.Straight, 2.5, 1.375), (LinePart.Short, 0.5, 0.375), (LinePart.Slice, 0.25, 0.125) });
    public static readonly Measures Small = new(0.5, 0.5, -0.125, 0.25, 0.125, 0.125, new[] { (LinePart.Straight, 0.5, 0.375), (LinePart.Slice, 0.25, 0.125) });

    /// <summary>The way from a connector to another one, or null if there isn't one with few bends.</summary>
    /// <param name="by">From face to face.</param>
    /// <param name="start">Where the first connector faces, <paramref name="end"/> the other one.</param>
    /// <param name="large">Of large blocks: two bends need more room.</param>
    public static IReadOnlyList<Leg>? Route(Vector3D by, Vector3D start, Vector3D end, bool large = true)
    {
        double ahead = Vector3D.Dot(by, start), step = 2 * (large ? Large : Small).Bend;
        bool through = Vector3D.Dot(start, end) < -0.99, around = Math.Abs(Vector3D.Dot(start, end)) < 0.01;
        if (Vector3D.Dot(start, end) > 0.99)
            return Back(by, start, large ? Large : Small);
        if (!through && !around)
            return null;
        var sides = new List<Leg>();
        foreach (var axis in GridSnap.Axes)
            if (Vector3D.Dot((Vector3D)axis, by) is > 0.01 and var length && Math.Abs(Vector3D.Dot((Vector3D)axis, start)) < 0.5 && (through || Math.Abs(Vector3D.Dot((Vector3D)axis, end)) < 0.5))
            {
                if (length >= step - 1e-6)
                    sides.Add(new Leg((Vector3D)axis, length));
                else
                {
                    // Too little to step aside by just that: further out, and back again.
                    sides.Add(new Leg((Vector3D)axis, length + step));
                    sides.Add(new Leg(-(Vector3D)axis, step));
                }
            }
        // Every step aside splits the way ahead.
        var legs = new List<Leg>();
        double each = GridSnap.Lattice(ahead / (sides.Count + 1));
        foreach (var side in sides)
        {
            legs.Add(new Leg(start, each));
            legs.Add(side);
        }
        legs.Add(new Leg(start, ahead - each * sides.Count));
        if (around)
            legs.Add(new Leg(-end, -Vector3D.Dot(by, end)));
        return legs;
    }

    /// <summary>Both connectors face the same way: out past the one further ahead, aside, and back into the other.</summary>
    /// <returns>Null when one is right in front of the other, or they are too close side by side for two bends.</returns>
    private static IReadOnlyList<Leg>? Back(Vector3D by, Vector3D start, Measures size)
    {
        double ahead = Vector3D.Dot(by, start), step = 2 * size.Bend, reach = size.Connector + size.Bend;
        var sides = new List<Leg>();
        foreach (var axis in GridSnap.Axes)
            if (Math.Abs(Vector3D.Dot((Vector3D)axis, start)) < 0.5 && Vector3D.Dot((Vector3D)axis, by) is > 0.01 and var length)
            {
                if (length < step - 1e-6)
                    return null;
                sides.Add(new Leg((Vector3D)axis, length));
            }
        if (sides.Count == 0)
            return null;
        double out_ = Math.Ceiling((Math.Max(ahead, 0) + reach) / GridSnap.Cell - 1e-6) * GridSnap.Cell;
        var legs = new List<Leg> { new(start, out_) };
        legs.AddRange(sides);
        legs.Add(new Leg(-start, out_ - ahead));
        return legs;
    }

    /// <summary>The blocks of a line, or null if a stretch is too short for its bends.</summary>
    public static IReadOnlyList<LineBlock>? Build(Vector3D start, IReadOnlyList<Leg> legs, bool large)
    {
        var size = large ? Large : Small;
        var blocks = new List<LineBlock>();
        Vector3D at = start;
        for (int i = 0; i < legs.Count; i++)
        {
            var (along, length) = legs[i];
            bool first = i == 0, last = i == legs.Count - 1;
            double room = length - (first ? size.Connector : size.Bend) - (last ? size.Connector : size.Bend);
            if (room < -1e-6)
                return null;
            if (first)
            {
                Put(LinePart.Connector, -along, Beside(along), size.Face);
                at += along * size.Connector;
            }
            foreach (var (part, each, back) in size.Straights)
                for (; room > each - 1e-6; room -= each)
                {
                    Put(part, along, Beside(along), back);
                    at += along * each;
                }
            if (room > 1e-3)
                return null; // not in whole cells
            if (last)
            {
                // Its rear opening is at the line, it faces on.
                Put(LinePart.Connector, along, Beside(along), size.Face + size.Connector);
                at += along * size.Connector;
                continue;
            }
            Vector3D next = legs[i + 1].Along;
            Put(LinePart.Curve, -along, next, size.CornerZ - size.Bend, size.CornerY);
            at += along * size.Bend + next * size.Bend;
        }
        return blocks;

        // The opening at (0.125, y, z) of the block goes to where the line has got to.
        void Put(LinePart part, Vector3D forward, Vector3D up, double z, double y = 0.125)
        {
            var turn = new Place(Vector3D.Zero, Quaternion.CreateFromForwardUp((Vector3)forward, (Vector3)up));
            Vector3D origin = at - turn.Direction(new Vector3D(0.125, y, z));
            blocks.Add(new LineBlock(part, new Place(new Vector3D(GridSnap.Lattice(origin.X), GridSnap.Lattice(origin.Y), GridSnap.Lattice(origin.Z)), turn.Turn)));
        }
    }

    private static Vector3D Beside(Vector3D along) => Math.Abs(along.Y) > 0.5 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
}
