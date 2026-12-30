using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Cells of a block where others can be attached, and the side they face.</summary>
public readonly record struct Mount(BoundingBoxI Cells, Vector3I Out);

/// <summary>A block in the editor: the grid cells it fills. All boxes include their Max cell.</summary>
public sealed record Piece(object Source, IReadOnlyList<BoundingBoxI> Cells, IReadOnlyList<Mount> Mounts)
{
    public BoundingBoxI Bounds { get; } = Around(Cells);

    public Piece Moved(Vector3I by) => new(Source, Cells.Select(c => Shift(c, by)).ToArray(), Mounts.Select(m => new Mount(Shift(m.Cells, by), m.Out)).ToArray());

    public static BoundingBoxI Shift(BoundingBoxI box, Vector3I by) => new(box.Min + by, box.Max + by);

    private static BoundingBoxI Around(IReadOnlyList<BoundingBoxI> boxes)
    {
        var all = boxes[0];
        foreach (var b in boxes)
            all = new BoundingBoxI(
                new Vector3I(Math.Min(all.Min.X, b.Min.X), Math.Min(all.Min.Y, b.Min.Y), Math.Min(all.Min.Z, b.Min.Z)),
                new Vector3I(Math.Max(all.Max.X, b.Max.X), Math.Max(all.Max.Y, b.Max.Y), Math.Max(all.Max.Z, b.Max.Z)));
        return all;
    }
}

/// <summary>What the mouse points at: a block (or -1 for the floor), the cell that was hit and the side of it.</summary>
public readonly record struct BoardHit(int Index, Vector3I Cell, Vector3I Out, double Distance);

/// <summary>
/// Geometry of the editor, in grid cells: cell c fills c to c+1 on each axis. What the mouse hits, where a
/// new block lands, whether it fits and which blocks hang loose.
/// </summary>
public static class EditorBoard
{
    public static BoardHit? Ray(IReadOnlyList<Piece> pieces, Vector3D origin, Vector3D direction)
    {
        BoardHit? best = null;
        for (int i = 0; i < pieces.Count; i++)
        {
            if (Enter(pieces[i].Bounds, origin, direction) is not { } whole || whole.Distance >= (best?.Distance ?? double.PositiveInfinity))
                continue;
            foreach (var box in pieces[i].Cells)
                if (Enter(box, origin, direction) is { } hit && hit.Distance < (best?.Distance ?? double.PositiveInfinity))
                    best = hit with { Index = i };
        }
        return best;
    }

    /// <summary>The floor of the editor, the level below cell 0. Only from above.</summary>
    public static BoardHit? Floor(Vector3D origin, Vector3D direction, int reach)
    {
        if (origin.Y <= 0 || direction.Y >= -1e-6)
            return null;
        double t = -origin.Y / direction.Y;
        Vector3D at = origin + direction * t;
        if (Math.Abs(at.X) > reach || Math.Abs(at.Z) > reach)
            return null;
        return new BoardHit(-1, new Vector3I((int)Math.Floor(at.X), -1, (int)Math.Floor(at.Z)), new Vector3I(0, 1, 0), t);
    }

    private static BoardHit? Enter(BoundingBoxI box, Vector3D origin, Vector3D direction)
    {
        double near = 0, far = double.PositiveInfinity;
        int axis = -1;
        for (int a = 0; a < 3; a++)
        {
            double o = Of(origin, a), d = Of(direction, a), min = At(box.Min, a), max = At(box.Max, a) + 1;
            if (Math.Abs(d) < 1e-12)
            {
                if (o < min || o > max)
                    return null;
                continue;
            }
            double t1 = (min - o) / d, t2 = (max - o) / d;
            if (t1 > t2)
                (t1, t2) = (t2, t1);
            if (t1 > near)
                (near, axis) = (t1, a);
            far = Math.Min(far, t2);
        }
        if (axis < 0 || near > far)
            return null; // missed, or started inside
        Vector3D at = origin + direction * near;
        int sign = Of(direction, axis) > 0 ? -1 : 1;
        var cell = new int[3];
        var side = new int[3];
        for (int a = 0; a < 3; a++)
            cell[a] = a == axis ? (sign < 0 ? At(box.Min, a) : At(box.Max, a)) : Math.Clamp((int)Math.Floor(Of(at, a)), At(box.Min, a), At(box.Max, a));
        side[axis] = sign;
        return new BoardHit(-1, new Vector3I(cell[0], cell[1], cell[2]), new Vector3I(side[0], side[1], side[2]), near);
    }

    /// <summary>
    /// How far to move a piece so it sits against the side that was hit. Sideways it lines up with the block
    /// it is put on, in steps of the smaller of the two, or in steps of <paramref name="cells"/> counted from <paramref name="zero"/> if that is not 0.
    /// </summary>
    public static Vector3I Snap(BoundingBoxI piece, BoardHit hit, BoundingBoxI? target, int cells, Vector3I zero = default)
    {
        var move = new int[3];
        for (int a = 0; a < 3; a++)
        {
            int min = At(piece.Min, a), size = At(piece.Max, a) - min + 1, cell = At(hit.Cell, a), side = At(hit.Out, a);
            if (side != 0)
            {
                move[a] = side > 0 ? cell + 1 - min : cell - size - min;
                continue;
            }
            int origin = cells > 0 ? At(zero, a) : target is { } t ? At(t.Min, a) : 0, other = target is { } t2 ? At(t2.Max, a) - origin + 1 : size;
            int step = cells > 0 ? cells : Math.Max(1, Math.Min(size, other));
            // The piece's middle goes as close to the cell under the mouse as the steps allow.
            double corner = cell + 0.5 - size / 2.0;
            move[a] = origin + (int)Math.Round((corner - origin) / step, MidpointRounding.AwayFromZero) * step - min;
        }
        return new Vector3I(move[0], move[1], move[2]);
    }

    /// <summary>The same for several at once, with <paramref name="around"/> the box around them all.</summary>
    public static bool Fits(IReadOnlyList<Piece> pieces, IReadOnlyList<Piece> group, BoundingBoxI around)
    {
        var near = pieces.Where(p => Meet(p.Bounds, around)).ToArray();
        return near.Length == 0 || group.All(g => Fits(near, g));
    }

    public static BoundingBoxI Around(IReadOnlyList<Piece> pieces) =>
        new Piece("", pieces.Select(p => p.Bounds).ToArray(), Array.Empty<Mount>()).Bounds;

    /// <summary>
    /// The blocks whose middle lies in a frame drawn on screen, however far away and also behind others.
    /// <paramref name="corners"/>: directions from the eye through the four corners, going around.
    /// </summary>
    public static IReadOnlyList<int> InFrame(IReadOnlyList<Piece> pieces, Vector3D eye, IReadOnlyList<Vector3D> corners)
    {
        Vector3D middle = corners[0] + corners[1] + corners[2] + corners[3];
        var sides = new Vector3D[4];
        for (int i = 0; i < 4; i++)
        {
            sides[i] = Vector3D.Cross(corners[i], corners[(i + 1) % 4]);
            if (Vector3D.Dot(sides[i], middle) < 0)
                sides[i] = -sides[i];
        }
        var found = new List<int>();
        for (int i = 0; i < pieces.Count; i++)
        {
            var b = pieces[i].Bounds;
            var at = new Vector3D((b.Min.X + b.Max.X + 1) / 2.0, (b.Min.Y + b.Max.Y + 1) / 2.0, (b.Min.Z + b.Max.Z + 1) / 2.0) - eye;
            if (Vector3D.Dot(at, middle) > 0 && sides.All(s => Vector3D.Dot(at, s) >= 0))
                found.Add(i);
        }
        return found;
    }

    public static bool Fits(IReadOnlyList<Piece> pieces, Piece piece)
    {
        foreach (var other in pieces)
        {
            if (!Meet(other.Bounds, piece.Bounds))
                continue;
            foreach (var a in other.Cells)
                foreach (var b in piece.Cells)
                    if (Meet(a, b))
                        return false;
        }
        return true;
    }

    /// <summary>Two blocks hold together where a mount of one faces a mount of the other.</summary>
    public static bool Attached(Piece a, Piece b)
    {
        foreach (var m in a.Mounts)
        {
            var reach = Piece.Shift(m.Cells, m.Out);
            if (!Meet(reach, b.Bounds))
                continue;
            foreach (var n in b.Mounts)
                if (n.Out == -m.Out && Meet(reach, n.Cells))
                    return true;
        }
        return false;
    }

    /// <summary>Blocks not held by the biggest connected part. The game would let them fall off.</summary>
    public static IReadOnlyList<int> Loose(IReadOnlyList<Piece> pieces)
    {
        const int Bucket = 10;
        var buckets = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < pieces.Count; i++)
            Each(pieces[i].Bounds, 0, key =>
            {
                if (!buckets.TryGetValue(key, out var list))
                    buckets[key] = list = new List<int>();
                list.Add(i);
            });

        var part = new int[pieces.Count];
        var sizes = new List<int> { 0 }; // part 0: not visited
        var open = new Stack<int>();
        for (int start = 0; start < pieces.Count; start++)
        {
            if (part[start] != 0)
                continue;
            int id = sizes.Count;
            sizes.Add(0);
            part[start] = id;
            open.Push(start);
            while (open.TryPop(out int i))
            {
                sizes[id]++;
                Each(pieces[i].Bounds, 1, key =>
                {
                    if (!buckets.TryGetValue(key, out var near))
                        return;
                    foreach (int j in near)
                        if (part[j] == 0 && Attached(pieces[i], pieces[j]))
                        {
                            part[j] = id;
                            open.Push(j);
                        }
                });
            }
        }
        if (sizes.Count <= 2)
            return Array.Empty<int>();
        int biggest = sizes.IndexOf(sizes.Max());
        return Enumerable.Range(0, pieces.Count).Where(i => part[i] != biggest).ToArray();

        static void Each(BoundingBoxI box, int grow, Action<(int, int, int)> visit)
        {
            int Low(int v) => (int)Math.Floor((v - grow) / (double)Bucket);
            int High(int v) => (int)Math.Floor((v + grow) / (double)Bucket);
            for (int x = Low(box.Min.X); x <= High(box.Max.X); x++)
                for (int y = Low(box.Min.Y); y <= High(box.Max.Y); y++)
                    for (int z = Low(box.Min.Z); z <= High(box.Max.Z); z++)
                        visit((x, y, z));
        }
    }

    private static bool Meet(BoundingBoxI a, BoundingBoxI b) =>
        a.Min.X <= b.Max.X && b.Min.X <= a.Max.X && a.Min.Y <= b.Max.Y && b.Min.Y <= a.Max.Y && a.Min.Z <= b.Max.Z && b.Min.Z <= a.Max.Z;

    private static int At(Vector3I v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    private static double Of(Vector3D v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
}

/// <summary>Finds the blocks near a place without looking at all of them.</summary>
public sealed class PieceMap
{
    private const int Bucket = 10;
    private readonly Dictionary<(int, int, int), List<Piece>> _buckets = new();

    public PieceMap(IEnumerable<Piece> pieces)
    {
        foreach (var piece in pieces)
            Add(piece);
    }

    public void Add(Piece piece)
    {
        foreach (var key in Keys(piece.Bounds))
        {
            if (!_buckets.TryGetValue(key, out var list))
                _buckets[key] = list = new();
            list.Add(piece);
        }
    }

    /// <summary>All that touch the box, and some around it. One can come several times.</summary>
    public IEnumerable<Piece> Near(BoundingBoxI box) => Keys(box).SelectMany(k => _buckets.TryGetValue(k, out var list) ? list : Enumerable.Empty<Piece>());

    public bool Fits(Piece piece) => EditorBoard.Fits(Near(piece.Bounds).Distinct(ReferenceEqualityComparer.Instance).Cast<Piece>().ToArray(), piece);

    private static IEnumerable<(int, int, int)> Keys(BoundingBoxI box)
    {
        static int Of(int cell) => (int)Math.Floor(cell / (double)Bucket);
        for (int x = Of(box.Min.X); x <= Of(box.Max.X); x++)
            for (int y = Of(box.Min.Y); y <= Of(box.Max.Y); y++)
                for (int z = Of(box.Min.Z); z <= Of(box.Max.Z); z++)
                    yield return (x, y, z);
    }
}

/// <summary>Name field and buttons at the top of the editor. Drawing and clicks both use this, like BarLayout.</summary>
public sealed record EditorLayout(Box Panel, Box Name, IReadOnlyList<Box> Buttons)
{
    public const double Height = 34, NameWidth = 280, Gap = 6, Padding = 8;

    /// <param name="widths">Of the buttons: each only as wide as its text needs.</param>
    public static EditorLayout Of(double screenWidth, IReadOnlyList<double> widths)
    {
        double width = 2 * Padding + NameWidth + widths.Sum(w => w + Gap);
        var panel = new Box((screenWidth - width) / 2, 16, width, Height + 2 * Padding);
        double y = panel.Y + Padding, x = panel.X + Padding;
        double next = x + NameWidth + Gap;
        var buttons = new Box[widths.Count];
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i] = new Box(next, y, widths[i], Height);
            next += widths[i] + Gap;
        }
        return new EditorLayout(panel, new Box(x, y, NameWidth, Height), buttons);
    }
}