using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

internal static class GridTreeTests
{
    public static void Run(Action<string, bool> check)
    {
        bool Near(Vector3D a, Vector3D b) => (a - b).Length() < 1e-4;
        Quaternion About(Vector3 axis, double degrees) => Quaternion.CreateFromAxisAngle(axis, (float)(degrees * Math.PI / 180));
        var up = new Vector3(0, 1, 0);

        var a = new Place(new Vector3D(10, 2, -3), About(up, 90));
        var b = new Place(new Vector3D(0, 5, 1), About(new Vector3(1, 0, 0), 30));
        check("place: rotates like the game does", Near(a.Direction(new Vector3D(1, 2, 3)), (Vector3D)(a.Turn * new Vector3(1, 2, 3))));
        check("place: one after the other", Near((a * b).Point(new Vector3D(1, 2, 3)), a.Point(b.Point(new Vector3D(1, 2, 3)))));
        check("place: there and back", (a * b * b.Inverse * a.Inverse).IsNear(Place.Same) && !a.IsNear(b));

        // Main - piston (on main) - arm - rotor (on arm) - head; a spare one on its own.
        Guid main = Guid.Empty, arm = Guid.NewGuid(), head = Guid.NewGuid(), spare = Guid.NewGuid(), piston = Guid.NewGuid(), rod = Guid.NewGuid(), rotor = Guid.NewGuid(), disc = Guid.NewGuid();
        GridLink[] links = [new(piston, main, arm), new(rod, arm, main), new(rotor, arm, head), new(disc, head, arm)];
        check("grids: all that hang together, nearest first", GridTree.Reach(main, links).SequenceEqual(new[] { main, arm, head }));
        check("grids: not through a blocked one", GridTree.Reach(head, links, not: arm) is [var only] && only == head);
        check("grids: the spare one hangs on nothing", !GridTree.Reach(main, links).Contains(spare));

        var pivot = new Place(new Vector3D(0, 1, 0), About(new Vector3(1, 0, 0), -90)); // pushes up
        check("piston: pushes along its pivot", Near(GridTree.Extended(pivot, 3).At, new Vector3D(0, 4, 0)));
        for (int d = -170; d <= 170; d += 34)
            check($"hinge: {d} degrees are read back", Math.Abs(GridTree.AngleOf(pivot, GridTree.Turned(pivot, 0.2, d * MathF.PI / 180)) - d * Math.PI / 180) < 1e-3);

        var moved = GridTree.Move(main, main, arm, links, new HashSet<Guid> { piston, rod }, GridTree.Extended(pivot, 0), GridTree.Extended(pivot, 3));
        check("joint: what hangs on it moves along", moved is { } m && m.Grids.SequenceEqual(new[] { arm, head }) && Near(m.By.Point(Vector3D.Zero), new Vector3D(0, 3, 0)));
        // A rotor that stands on the far side: main hangs on its head, so the far side moves, the other way.
        GridLink[] far = [new(rotor, arm, main), new(disc, main, arm), new(piston, arm, head)];
        var turned = GridTree.Move(main, arm, main, far, new HashSet<Guid> { rotor, disc }, GridTree.Turned(pivot, 0, 0), GridTree.Turned(pivot, 0, 0.5f));
        check("joint: the main grid never moves", turned is { } t && t.Grids.Contains(arm) && t.Grids.Contains(head) && !t.Grids.Contains(main));
        if (turned is { } w)
        {
            // Head (main) as seen from the base has to end up in the new pose.
            var seen = w.By.Inverse * GridTree.Turned(pivot, 0, 0);
            check("joint: turned by the right angle", Math.Abs(GridTree.AngleOf(pivot, seen) - 0.5) < 1e-3);
        }
        check("joint: held in two ways doesn't move", GridTree.Move(main, main, arm, [.. links, new(spare, main, head)], new HashSet<Guid> { piston, rod }, pivot, pivot) == null);

        var cells = new BoundingBoxI(new Vector3I(-5, 0, -5), new Vector3I(4, 9, 4));
        check("grids: box of one is its own", GridTree.Around([(Place.Same, cells)], 0.25) is var same && same.Min == cells.Min && same.Max == cells.Max);
        var both = GridTree.Around([(Place.Same, cells), (new Place(new Vector3D(0, 5, 0), About(up, 45)), cells)], 0.25);
        check("grids: box around a turned one too", both.Max.Y == 29 && both.Min.Y == 0 && both.Max.X is >= 6 and <= 7);
    }
}
