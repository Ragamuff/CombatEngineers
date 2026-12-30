using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>The face of a connector.</summary>
/// <param name="At">The middle of the face.</param>
/// <param name="Out">Where it faces.</param>
/// <param name="Size">Only two of the same size dock.</param>
/// <param name="Free">Nothing is docked to it.</param>
public readonly record struct Port(Vector3D At, Vector3D Out, Guid Size, bool Free = true)
{
    /// <summary>The same one, seen from where the thing it belongs to stands.</summary>
    public Port On(Place place) => this with { At = place.Point(At), Out = place.Direction(Out) };
}

/// <summary>Lines a building up with one that is already there: turned the same way, on the same level, connectors opposite each other.</summary>
public static class GridSnap
{
    public const double Cell = 0.25, Step = 2.5;

    /// <summary>How far a connector is drawn to another, sideways and along. Conveyors have nothing else to line up, so they jump further.</summary>
    public const double Reach = 2.5, LineReach = 6;

    /// <summary>How far away a building looks for a connector opposite its own, and how far it moves aside for it.</summary>
    private const double Opposite = 80, Aside = 1.9;

    public readonly record struct Result(Place At, bool Docked, bool Opposite);

    /// <summary>How far one press of a key turns a design, in radians.</summary>
    /// <param name="inLine">It stands squarely to another grid, so less than a quarter would not show.</param>
    public static float Turn(bool inLine) => inLine ? MathF.PI / 2 : MathF.PI / 12;

    /// <summary>With no building near: turned in quarters to the same directions everywhere around here, on the ground.</summary>
    public static Quaternion Level(Quaternion turn, Vector3 up)
    {
        var frame = Frame(up);
        return Quaternion.Normalize(frame * Square(turn, frame));
    }

    /// <summary>With no building near: a place on cells of <see cref="Step"/> that are the same everywhere around here. Not up or down.</summary>
    public static Vector3D OnLattice(Vector3D at, Vector3 up)
    {
        var frame = Frame(up);
        Vector3D east = (Vector3D)(frame * new Vector3(1, 0, 0)), north = (Vector3D)(frame * new Vector3(0, 0, -1));
        double x = Vector3D.Dot(at, east), z = Vector3D.Dot(at, north);
        return at + east * (Math.Round(x / Step) * Step - x) + north * (Math.Round(z / Step) * Step - z);
    }

    /// <summary>Up, and forward as close to one fixed direction as up allows.</summary>
    public static Quaternion Frame(Vector3 up)
    {
        up = Vector3.Normalize(up);
        Vector3 pole = Math.Abs(up.Z) < 0.9f ? new Vector3(0, 0, -1) : new Vector3(1, 0, 0);
        return Quaternion.CreateFromForwardUp(Vector3.Normalize(pole - up * Vector3.Dot(pole, up)), up);
    }

    /// <summary>The nearest of the 24 ways to stand squarely to another grid, seen from that grid.</summary>
    public static Quaternion Square(Quaternion turn, Quaternion to)
    {
        var seen = Quaternion.Inverse(to) * turn;
        Vector3 forward = Axis(seen * new Vector3(0, 0, -1), default), up = Axis(seen * new Vector3(0, 1, 0), forward);
        return Quaternion.CreateFromForwardUp(forward, up);
    }

    /// <summary>The axis a direction is closest to, other than <paramref name="not"/>.</summary>
    private static Vector3 Axis(Vector3 v, Vector3 not)
    {
        Vector3 best = default;
        float most = float.MinValue;
        foreach (var axis in Axes)
            if (Math.Abs(Vector3.Dot(axis, not)) < 0.5f && Vector3.Dot(axis, v) is var along && along > most)
                (best, most) = (axis, along);
        return best;
    }

    public static readonly Vector3[] Axes = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };

    /// <param name="foot">Where the middle of the underside would go without snapping.</param>
    /// <param name="turn">How it would be turned without snapping.</param>
    /// <param name="box">Around the design, in its own space. The same for <paramref name="otherBox"/>.</param>
    /// <param name="line">It is a piece of conveyor and not a building.</param>
    public static Result Fit(Vector3D foot, Quaternion turn, BoundingBox box, IReadOnlyList<Port> ports, Vector3 up, Place other, BoundingBox otherBox, IReadOnlyList<Port> otherPorts, bool line)
    {
        // All of it seen from the other grid.
        var square = Square(turn, other.Turn);
        var mine = SitePlanner.Tipped(box, square);
        Vector3D f = other.Inverse.Point(foot);
        Vector3 top = Axis((Vector3)other.Inverse.Direction((Vector3D)up), default);
        Vector3D at = default;
        for (int i = 0; i < 3; i++)
        {
            double min = Of(mine.Min, i), max = Of(mine.Max, i), otherMin = Of(otherBox.Min, i), otherMax = Of(otherBox.Max, i), where = Of(f, i), sign = Of(top, i);
            double to;
            if (Math.Abs(sign) < 0.5)
                to = otherMin + Math.Round((where - (max - min) / 2 - otherMin) / Step) * Step - min;
            else
            {
                // On the level of the other, or whole steps from it. Rather into the ground than above it.
                double level = sign > 0 ? otherMin : -otherMax;
                level += Math.Floor((sign * where - level + 0.5) / Step) * Step;
                to = sign > 0 ? level - min : -level - max;
            }
            Set(ref at, i, Lattice(to));
        }

        Vector3D? dock = null, aside = null;
        double nearest = line ? LineReach : Reach, least = Aside;
        foreach (var port in ports)
        {
            var own = port.On(new Place(at, square));
            foreach (var their in otherPorts)
            {
                if (!their.Free || their.Size != own.Size || Vector3D.Dot(own.Out, their.Out) > -0.99)
                    continue;
                Vector3D by = their.At - own.At;
                double rise = Vector3D.Dot(by, (Vector3D)top);
                if (line ? Math.Abs(rise) > 20 : rise is > 0.5 or < -2.6)
                    continue;
                double flat = (by - (Vector3D)top * rise).Length(), along = Vector3D.Dot(by, own.Out);
                Vector3D across = by - own.Out * along;
                double off = (across - (Vector3D)top * Vector3D.Dot(across, (Vector3D)top)).Length();
                if (flat <= nearest)
                    (nearest, dock) = (flat, by);
                if (along is > 0 and < Opposite && off <= least)
                    (least, aside) = (off, across);
            }
        }
        if ((dock ?? aside) is { } move)
            at = new Vector3D(Lattice(at.X + move.X), Lattice(at.Y + move.Y), Lattice(at.Z + move.Z));
        return new Result(other * new Place(at, square), dock != null, aside != null);
    }

    /// <summary>Where a building has to stand so that its connectors come where those of the one it replaces are docked: as many as possible, then as near as possible.</summary>
    /// <param name="at">Where its origin would be otherwise.</param>
    /// <param name="ports">Of the new building, seen from itself. <paramref name="old"/>: of the old one, in the world.</param>
    /// <returns>The place, how many docked ones it takes over, and of how many.</returns>
    public static (Vector3D At, int Fit, int Docked) Over(Vector3D at, Quaternion turn, IReadOnlyList<Port> ports, IReadOnlyList<Port> old)
    {
        var docked = old.Where(p => !p.Free).ToArray();
        var mine = ports.Select(p => p.On(new Place(Vector3D.Zero, turn))).ToArray();
        bool Alike(Port a, Port b) => a.Size == b.Size && Vector3D.Dot(a.Out, b.Out) > 0.99;
        var best = (At: at, Fit: 0, Far: 0.0);
        foreach (var their in docked)
            foreach (var own in mine.Where(o => Alike(o, their)))
            {
                Vector3D to = their.At - own.At;
                int fit = docked.Count(d => mine.Any(m => Alike(m, d) && (to + m.At - d.At).LengthSquared() < 0.01));
                double far = (to - at).Length();
                if (fit > best.Fit || fit == best.Fit && far < best.Far - 1e-6)
                    best = (to, fit, far);
            }
        return (best.At, best.Fit, docked.Length);
    }

    public static double Lattice(double v) => Math.Round(v / Cell) * Cell;

    private static double Of(Vector3D v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    private static double Of(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static void Set(ref Vector3D v, int axis, double to)
    {
        if (axis == 0) v.X = to;
        else if (axis == 1) v.Y = to;
        else v.Z = to;
    }

    /// <summary>The face of a connector in whole cells. The game's pivots stick out a little, so that two of them touch.</summary>
    public static Vector3D Face(Vector3D pivot, Vector3D outward)
    {
        double along = Vector3D.Dot(pivot, outward), face = Math.Round((along - Cell / 2) / Cell) * Cell + Cell / 2;
        return pivot + outward * (face - along);
    }
}
