using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>
/// The mirror planes of the editor, for blocks of the main grid. Each number is the sum of two cells that
/// mirror each other, null when that plane is off: odd ones lie between two cells, even ones in the middle of one.
/// </summary>
public readonly record struct Mirror(int? X, int? Y, int? Z)
{
    /// <summary>Half cells a plane moves by: the smallest step, and half a large block.</summary>
    public const int Fine = 1, Coarse = 10;

    public bool On => X != null || Y != null || Z != null;

    public int? this[int axis] => axis == 0 ? X : axis == 1 ? Y : Z;

    public Mirror With(int axis, int? at) => axis == 0 ? this with { X = at } : axis == 1 ? this with { Y = at } : this with { Z = at };

    /// <summary>The planes that are on, through the middle of a box.</summary>
    public Mirror Through(BoundingBoxI box) => new(X == null ? null : box.Min.X + box.Max.X, Y == null ? null : box.Min.Y + box.Max.Y, Z == null ? null : box.Min.Z + box.Max.Z);

    /// <summary>Every image a block gets, with -1 for each axis it is mirrored along: one for one plane, three for two, seven for three.</summary>
    public IEnumerable<Vector3I> Images()
    {
        for (int i = 1; i < 8; i++)
            if (((i & 1) == 0 || X != null) && ((i & 2) == 0 || Y != null) && ((i & 4) == 0 || Z != null))
                yield return new Vector3I((i & 1) != 0 ? -1 : 1, (i & 2) != 0 ? -1 : 1, (i & 4) != 0 ? -1 : 1);
    }

    public BoundingBoxI Flip(BoundingBoxI box, Vector3I image)
    {
        var (x, y, z) = (Side(box.Min.X, box.Max.X, image.X, X), Side(box.Min.Y, box.Max.Y, image.Y, Y), Side(box.Min.Z, box.Max.Z, image.Z, Z));
        return new BoundingBoxI(new Vector3I(x.Min, y.Min, z.Min), new Vector3I(x.Max, y.Max, z.Max));

        static (int Min, int Max) Side(int min, int max, int sign, int? sum) => sign < 0 ? (sum!.Value - max, sum.Value - min) : (min, max);
    }

    /// <summary>The cells a block's image fills. It has the source of the original and no mounts.</summary>
    public Piece Flip(Piece piece, Vector3I image)
    {
        var mirror = this;
        return new Piece(piece.Source, piece.Cells.Select(c => mirror.Flip(c, image)).ToArray(), Array.Empty<Mount>());
    }

    /// <summary>How something turned like this looks turned in the mirror: the axis is mirrored and it turns the other way.</summary>
    public static Quaternion Flip(Quaternion turn, Vector3I image) => new(
        turn.X * image.Y * image.Z, turn.Y * image.X * image.Z, turn.Z * image.X * image.Y, turn.W);

    public static bool Same(BoundingBoxI a, BoundingBoxI b) => a.Min == b.Min && a.Max == b.Max;
}
