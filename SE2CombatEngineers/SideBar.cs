namespace SE2CombatEngineers;

public readonly record struct Swatch(byte R, byte G, byte B);

/// <summary>A button in the sidebar. Off ones are drawn dark and can't be pressed.</summary>
public readonly record struct SideButton(string Text, bool On = false, bool Enabled = true);

/// <summary>One line of the sidebar. Which kind it is follows from what is filled in.</summary>
/// <param name="Text">Heading, note, or the name of a setting.</param>
/// <param name="Value">Shown at the right end of a setting.</param>
/// <param name="Fraction">A slider: how full it is.</param>
/// <param name="On">A switch.</param>
public sealed record SideRow(string? Text = null, bool Heading = false, string? Value = null, double? Fraction = null, bool? On = null,
    IReadOnlyList<SideButton>? Buttons = null, IReadOnlyList<Swatch>? Colors = null, int Chosen = -1)
{
    public const double ButtonHeight = 32, SliderHeight = 46, SwitchHeight = 30, SwatchSize = 34, HeadingHeight = 28, NoteHeight = 20;
    public const int SwatchesPerLine = 6;

    public double Height => Colors != null ? (Colors.Count + SwatchesPerLine - 1) / SwatchesPerLine * (SwatchSize + SideLayout.Gap) - SideLayout.Gap
        : Buttons != null ? ButtonHeight : Fraction != null ? SliderHeight : On != null ? SwitchHeight : Heading ? HeadingHeight : NoteHeight;
}

/// <summary>What was hit: the line, the part of it (button, colour; for a slider 0 is minus, 1 the track, 2 plus) and how far along the track.</summary>
public readonly record struct SideHit(int Row, int Part, double Fraction);

/// <summary>
/// The tool bar at the left edge of the editor: rolled in, only its arrow shows. Drawing and clicks both use
/// this, like BarLayout.
/// </summary>
/// <param name="Handle">The arrow to roll it out and in.</param>
/// <param name="Parts">Per line, the boxes that can be clicked.</param>
public sealed record SideLayout(Box Panel, Box Handle, IReadOnlyList<Box> Rows, IReadOnlyList<IReadOnlyList<Box>> Parts)
{
    public const double Width = 264, Padding = 12, Gap = 6, HandleWidth = 26, HandleHeight = 84, HandleBottom = 36;

    /// <param name="out">0 rolled in, 1 rolled out, between while it moves.</param>
    /// <param name="bottom">Where it stands on: the top of the bar. It grows upwards, at most to <paramref name="top"/>.</param>
    public static SideLayout Of(double top, double bottom, double @out, IReadOnlyList<SideRow> rows)
    {
        double height = 2 * Padding + rows.Sum(r => r.Height) + Math.Max(0, rows.Count - 1) * Gap;
        double x = (@out - 1) * Width, y = Math.Max(top, bottom - height);
        var panel = new Box(x, y, Width, height);
        // The arrow stays where it is, however many lines there are.
        var handle = new Box(x + Width, bottom - HandleBottom - HandleHeight, HandleWidth, HandleHeight);
        var boxes = new List<Box>();
        var parts = new List<IReadOnlyList<Box>>();
        double at = y + Padding, left = x + Padding, inner = Width - 2 * Padding;
        foreach (var row in rows)
        {
            boxes.Add(new Box(left, at, inner, row.Height));
            parts.Add(PartsOf(row, left, at, inner));
            at += row.Height + Gap;
        }
        return new SideLayout(panel, handle, boxes, parts);
    }

    private static IReadOnlyList<Box> PartsOf(SideRow row, double x, double y, double width)
    {
        if (row.Colors != null)
            return row.Colors.Select((_, i) => new Box(x + i % SideRow.SwatchesPerLine * (SideRow.SwatchSize + Gap), y + i / SideRow.SwatchesPerLine * (SideRow.SwatchSize + Gap), SideRow.SwatchSize, SideRow.SwatchSize)).ToArray();
        if (row.Buttons is { } buttons)
        {
            double each = (width - (buttons.Count - 1) * Gap) / buttons.Count;
            return buttons.Select((_, i) => new Box(x + i * (each + Gap), y, each, SideRow.ButtonHeight)).ToArray();
        }
        if (row.Fraction != null)
        {
            const double Size = 22;
            double line = y + SideRow.SliderHeight - Size;
            return new[] { new Box(x, line, Size, Size), new Box(x + Size + Gap, line, width - 2 * (Size + Gap), Size), new Box(x + width - Size, line, Size, Size) };
        }
        return row.On != null ? new[] { new Box(x, y, width, SideRow.SwitchHeight) } : Array.Empty<Box>();
    }

    public SideHit? At(double x, double y)
    {
        for (int r = 0; r < Parts.Count; r++)
            for (int p = 0; p < Parts[r].Count; p++)
                if (Parts[r][p] is var box && box.Contains(x, y))
                    return new SideHit(r, p, Along(box, x));
        return null;
    }

    public static double Along(Box track, double x) => Math.Clamp((x - track.X) / track.Width, 0, 1);

    public bool Covers(double x, double y) => Panel.Contains(x, y) || Handle.Contains(x, y);
}

/// <summary>The question in the middle of the editor, with an optional field to type in.</summary>
public sealed record AskLayout(Box Panel, Box Field, IReadOnlyList<Box> Buttons)
{
    public const double Width = 520, Padding = 18, Line = 30, ButtonHeight = 36, Gap = 8;

    public static AskLayout Of(double screenWidth, double screenHeight, bool field, int buttons)
    {
        double height = 2 * Padding + Line + Gap + (field ? ButtonHeight + Gap : 0) + ButtonHeight;
        var panel = new Box((screenWidth - Width) / 2, (screenHeight - height) / 2 - 60, Width, height);
        double x = panel.X + Padding, inner = Width - 2 * Padding, y = panel.Y + Padding + Line + Gap;
        var entry = field ? new Box(x, y, inner, ButtonHeight) : default;
        if (field)
            y += ButtonHeight + Gap;
        double each = (inner - (buttons - 1) * Gap) / buttons;
        return new AskLayout(panel, entry, Enumerable.Range(0, buttons).Select(i => new Box(x + i * (each + Gap), y, each, ButtonHeight)).ToArray());
    }
}
