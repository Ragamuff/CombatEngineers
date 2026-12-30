using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>Pasting in the editor: the blocks come back where they were copied, and arrows around them move them.</summary>
public static class PasteMove
{
    /// <summary>Cells at a time: one, or a large block's width.</summary>
    public const int Fine = 1, Coarse = 10;

    /// <summary>How far a turned copy has to move so its middle stays where the original's was.</summary>
    public static Vector3I Keep(BoundingBoxI home, BoundingBoxI turned) => new(
        Round((home.Min.X + home.Max.X - turned.Min.X - turned.Max.X) / 2.0),
        Round((home.Min.Y + home.Max.Y - turned.Min.Y - turned.Max.Y) / 2.0),
        Round((home.Min.Z + home.Max.Z - turned.Min.Z - turned.Max.Z) / 2.0));

    private static int Round(double v) => (int)Math.Floor(v + 0.5);

    /// <summary>Six arrows out of the middle of each side of a box of cells, in metres of its grid.</summary>
    public static (Vector3I Dir, Vector3D From, Vector3D To)[] Arrows(BoundingBoxI box, double cell)
    {
        Vector3D min = new Vector3D(box.Min.X, box.Min.Y, box.Min.Z) * cell - new Vector3D(cell / 2), max = new Vector3D(box.Max.X, box.Max.Y, box.Max.Z) * cell + new Vector3D(cell / 2);
        Vector3D middle = (min + max) / 2, half = (max - min) / 2;
        double length = Math.Clamp(Math.Max(half.X, Math.Max(half.Y, half.Z)) * 0.6, 0.5, 3);
        var dirs = new[] { new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 1, 0), new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1) };
        return dirs.Select(d =>
        {
            var dir = new Vector3D(d.X, d.Y, d.Z);
            Vector3D from = middle + dir * (Math.Abs(Vector3D.Dot(half, dir)) + 0.15);
            return (d, from, from + dir * length);
        }).ToArray();
    }

    /// <summary>The shortest distance between a ray and a piece of line.</summary>
    public static double RayToSegment(Vector3D origin, Vector3D direction, Vector3D a, Vector3D b)
    {
        double best = double.PositiveInfinity;
        Vector3D d = Vector3D.Normalize(direction);
        for (int i = 0; i <= 20; i++)
        {
            Vector3D p = a + (b - a) * (i / 20.0);
            double along = Math.Max(0, Vector3D.Dot(p - origin, d));
            best = Math.Min(best, (origin + d * along - p).Length());
        }
        return best;
    }
}
