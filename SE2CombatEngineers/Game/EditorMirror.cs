using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The mirror of the editor: while a plane is on, what is placed, removed or painted on the main grid also is
/// on the other side of it. Everything here is under Gate, unless noted.
/// </summary>
internal static partial class Editor
{
    private static Mirror _mirror; // replaced as a whole
    private static object? _mirrorOf; // the frame of the design it was set in

    private static readonly (string Name, ColorSRGB Color)[] Planes =
        { ("Left / right", new(1f, 0.4f, 0.35f, 1f)), ("Up / down", new(0.4f, 0.95f, 0.45f, 1f)), ("Front / back", new(0.35f, 0.65f, 1f, 1f)) };

    private static Piece[] MainOf(EditorSheet sheet) => sheet.Pieces.Where(p => EditorSheet.GridOf(p) == Guid.Empty).ToArray();

    private static void MirrorLines(List<Line> lines, EditorSheet sheet)
    {
        lines.Add(new(new SideRow("Mirror planes", Heading: true)));
        foreach (int axis in new[] { 0, 2, 1 })
        {
            bool on = _mirror[axis] != null;
            lines.Add(new(new SideRow(Planes[axis].Name, On: on), _ => _mirror = _mirror.With(axis, on ? null : Middle(sheet, axis))));
            if (on)
                lines.Add(new(new SideRow(Buttons: new SideButton[] { new("- 1.25"), new("-"), new("+"), new("+ 1.25") }), i =>
                    _mirror = _mirror.With(axis, _mirror[axis] + (i < 2 ? -1 : 1) * (i is 0 or 3 ? Mirror.Coarse : Mirror.Fine))));
        }
        bool any = sheet.Pieces.Count > 0;
        int picked = Picked(sheet).Length;
        if (_mirror.On)
        {
            lines.Add(new(new SideRow(Buttons: new SideButton[] { new("To the middle of the design", Enabled: any) }), _ =>
            {
                foreach (int axis in new[] { 0, 1, 2 })
                    if (_mirror[axis] != null)
                        _mirror = _mirror.With(axis, Middle(sheet, axis));
            }));
            lines.Add(new(new SideRow(Buttons: new SideButton[] { new(picked > 0 ? $"Mirror {Blocks(picked)} now" : "Mirror everything now", Enabled: any) }), _ =>
            {
                var all = sheet.Pieces.Where(p => EditorSheet.GridOf(p) == Guid.Empty && (picked == 0 || _picked.Contains(EditorSheet.IdOf(p)))).ToArray();
                var changed = Reflect(sheet, all, out int added, out int blocked);
                if (added > 0)
                    Change(changed);
                Say((added == 0 ? "Nothing to add, the other side has it all" : $"{Blocks(added)} added") + (blocked > 0 ? $". {Blocks(blocked)} left out: something is in the way." : "."), 4);
            }));
            lines.Add(new(new SideRow("Click a block: through its middle.")));
            lines.Add(new(new SideRow("Placing, removing and painting")));
            lines.Add(new(new SideRow("now happens on both sides.")));
        }
        else
            lines.Add(new(new SideRow("Switch on a plane.")));
    }

    /// <summary>Where a plane starts: through the middle of the design, or of the floor.</summary>
    private static int Middle(EditorSheet sheet, int axis)
    {
        var main = MainOf(sheet);
        Vector3I sum = main.Length == 0 ? sheet.Ground + sheet.Ground - Vector3I.One : EditorBoard.Around(main) is var box ? box.Min + box.Max : default;
        return axis == 0 ? sum.X : axis == 1 ? sum.Y : sum.Z;
    }

    /// <summary>These blocks and those that are their images, if they are of the same kind.</summary>
    private static IReadOnlySet<Guid> WithImages(EditorSheet sheet, IReadOnlySet<Guid> blocks)
    {
        if (!_mirror.On)
            return blocks;
        var main = MainOf(sheet);
        var at = main.ToLookup(p => p.Bounds.Min);
        var all = new HashSet<Guid>(blocks);
        foreach (var piece in main.Where(p => blocks.Contains(EditorSheet.IdOf(p))))
            foreach (var image in _mirror.Images())
            {
                var box = _mirror.Flip(piece.Bounds, image);
                foreach (var twin in at[box.Min])
                    if (Mirror.Same(twin.Bounds, box) && ReferenceEquals(((EditBlock)twin.Source).Cube, ((EditBlock)piece.Source).Cube))
                        all.Add(EditorSheet.IdOf(twin));
            }
        return all;
    }

    /// <summary>The design with the images of some of its blocks. <paramref name="blocked"/>: images there is no room for.</summary>
    private static EditorSheet Reflect(EditorSheet sheet, IReadOnlyList<Piece> pieces, out int added, out int blocked)
    {
        added = blocked = 0;
        var taken = new PieceMap(MainOf(sheet));
        foreach (var image in _mirror.Images())
        {
            var free = new List<Piece>();
            foreach (var piece in pieces)
            {
                var flipped = EditorSheet.ImageOf(piece, _mirror, image);
                // Its other half already, or itself on the plane.
                bool there = taken.Near(flipped.Bounds).Any(p => Mirror.Same(p.Bounds, flipped.Bounds) && ReferenceEquals(((EditBlock)p.Source).Cube, ((EditBlock)piece.Source).Cube));
                if (!there && taken.Fits(flipped))
                {
                    free.Add(piece);
                    taken.Add(flipped);
                }
                else if (!there)
                    blocked++;
            }
            if (free.Count == 0)
                continue;
            sheet = sheet.Add(EditorSheet.Images(free, _mirror, image, sheet), Guid.Empty);
            added += free.Count;
        }
        return sheet;
    }

    /// <summary>What was just put onto a grid, with its images.</summary>
    private static EditorSheet Placed(EditorSheet sheet, EditPart part, Guid grid)
    {
        var whole = sheet.Add(part, grid);
        if (!_mirror.On || grid != Guid.Empty)
            return whole;
        whole = Reflect(whole, part.Own, out _, out int blocked);
        if (blocked > 0)
            Say(blocked == 1 ? "No room for it on the other side of the mirror." : $"No room for {Blocks(blocked)} on the other side of the mirror.", 3);
        return whole;
    }

    // World step.
    private static (EditPart Hand, Vector3I By, IReadOnlyList<Piece> Pieces, Mirror Mirror, (BoundingBoxI Box, bool Fits)[] Boxes)? _images;

    /// <summary>World step. The boxes around the images of what is held.</summary>
    private static (BoundingBoxI Box, bool Fits)[] ImagesOf(EditPart hand, Vector3I by, EditorSheet sheet, Mirror mirror)
    {
        if (!mirror.On)
            return Array.Empty<(BoundingBoxI, bool)>();
        if (_images is { } known && ReferenceEquals(known.Hand, hand) && known.By == by && ReferenceEquals(known.Pieces, sheet.Pieces) && known.Mirror == mirror)
            return known.Boxes;
        var main = MainOf(sheet);
        var own = hand.Own.Select(p => p.Moved(by)).ToArray();
        var around = EditorBoard.Around(own);
        var boxes = mirror.Images().Select(image =>
        {
            var box = mirror.Flip(around, image);
            var flipped = own.Select(p => mirror.Flip(p, image)).ToArray();
            return (Box: box, Fits: EditorBoard.Fits(main, flipped, box) && EditorBoard.Fits(own, flipped, box));
        }).Where(i => !Mirror.Same(i.Box, around)).ToArray();
        _images = (hand, by, sheet.Pieces, mirror, boxes);
        return boxes;
    }

    /// <summary>World step. The planes that are on, a little larger than the design.</summary>
    private static void DrawPlanes(UI3DSessionComponent ui, WorldTransform site, EditorSheet sheet, Mirror mirror)
    {
        if (!mirror.On)
            return;
        const int Room = 8;
        var main = MainOf(sheet);
        var box = main.Length == 0 ? new BoundingBoxI(sheet.Ground - new Vector3I(10, 0, 10), sheet.Ground + new Vector3I(10, 10, 10)) : EditorBoard.Around(main);
        Vector3D min = (new Vector3D(box.Min.X, box.Min.Y, box.Min.Z) - new Vector3D(Room)) * Cell, max = (new Vector3D(box.Max.X, box.Max.Y, box.Max.Z) + new Vector3D(Room)) * Cell;
        Vector3D eye = ui.CameraTransform;
        for (int axis = 0; axis < 3; axis++)
        {
            if (mirror[axis] is not { } sum)
                continue;
            double at = sum * Cell / 2;
            var corners = (axis switch
            {
                0 => new[] { new Vector3D(at, min.Y, min.Z), new Vector3D(at, max.Y, min.Z), new Vector3D(at, max.Y, max.Z), new Vector3D(at, min.Y, max.Z) },
                1 => new[] { new Vector3D(min.X, at, min.Z), new Vector3D(max.X, at, min.Z), new Vector3D(max.X, at, max.Z), new Vector3D(min.X, at, max.Z) },
                _ => new[] { new Vector3D(min.X, min.Y, at), new Vector3D(max.X, min.Y, at), new Vector3D(max.X, max.Y, at), new Vector3D(min.X, max.Y, at) },
            }).Select(c => (Vector3)(OnSite(new Place(c, Quaternion.Identity), sheet, site).Position - eye)).ToArray();
            var color = Planes[axis].Color;
            var glass = color;
            glass.A = 30; // of 255
            ui.DrawQuad(corners[0], corners[1], corners[2], corners[3], glass);
            for (int i = 0; i < 4; i++)
                ui.DrawLine(corners[i], color, corners[(i + 1) % 4], color, 2.5f);
        }
    }
}
