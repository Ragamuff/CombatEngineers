namespace SE2CombatEngineers;

/// <summary>Whether a bar at the bottom is there or slid down, and how far it has got.</summary>
public sealed class BarSlide
{
    private const double Seconds = 0.18;
    private double _out = 1, _at;

    public bool Open { get; private set; } = true;

    /// <summary>0 slid down, 1 all there.</summary>
    public double Out => _out;

    public void Switch() => Open = !Open;

    public double Update(double now)
    {
        double step = Math.Max(0, now - _at) / Seconds;
        _at = now;
        return _out = Math.Clamp(_out + (Open ? step : -step), 0, 1);
    }
}

/// <summary>A line of text with a place in it where typing goes on.</summary>
public readonly record struct TextLine(string Text, int Caret)
{
    public const int Most = 40;

    public static TextLine Of(string text) => new(text, text.Length);

    /// <summary>With the caret drawn into it.</summary>
    public string Shown => Text.Insert(Caret, "|");

    public TextLine Typed(char c) => Text.Length >= Most ? this : new(Text.Insert(Caret, c.ToString()), Caret + 1);
    public TextLine Back() => Caret == 0 ? this : new(Text.Remove(Caret - 1, 1), Caret - 1);
    public TextLine Delete() => Caret == Text.Length ? this : new(Text.Remove(Caret, 1), Caret);
    public TextLine Moved(int by) => this with { Caret = Math.Clamp(Caret + by, 0, Text.Length) };

    /// <summary>Puts the caret where it was clicked.</summary>
    /// <param name="edges">Where each letter of the shown text begins, and at the end where the last one ends. Null if not known.</param>
    public TextLine Clicked(double x, IReadOnlyList<double>? edges)
    {
        // The caret itself is one of the letters that are shown.
        if (edges == null || edges.Count != Text.Length + 2)
            return this with { Caret = Text.Length };
        int best = 0;
        double nearest = double.MaxValue;
        for (int i = 0; i <= Text.Length; i++)
            if (Math.Abs(edges[i > Caret ? i + 1 : i] - x) is var off && off < nearest)
                (nearest, best) = (off, i);
        return this with { Caret = best };
    }
}

/// <summary>One number at the top of the command view.</summary>
/// <param name="Change">What it is changing by, shown in brackets; <paramref name="Good"/>: whether that is welcome.</param>
/// <param name="Details">Shown below while the mouse is on it.</param>
public sealed record TotalTile(string Name, string Value, string? Change, bool Good, IReadOnlyList<string> Details)
{
    /// <summary>The part of <see cref="Value"/> that is free, shown in green before it.</summary>
    public string? Free { get; init; }
    /// <summary>Shown above the details.</summary>
    public InfoTable? Table { get; init; }
}

public static class TotalsLayout
{
    public const double Cell = 230, Top = 12, High = 50;

    public static IReadOnlyList<Box> Of(double screenWidth, int count) =>
        Enumerable.Range(0, count).Select(i => new Box((screenWidth - Cell * count) / 2 + i * Cell, Top, Cell, High)).ToArray();
}

/// <summary>A button of the editor.</summary>
public readonly record struct EditorButton(string Text, bool On);

/// <summary>The row of menus below the buttons of the editor. Open: which menu is rolled down, -1 for none.</summary>
/// <param name="Menus">The text on each, and whether something in it is chosen.</param>
/// <param name="Options">What the open one offers, <paramref name="Chosen"/>: which of it applies.</param>
public sealed record TargetState(IReadOnlyList<EditorButton> Menus, int Open, IReadOnlyList<string> Options, int Chosen);

/// <summary>Where that row is. Drawing and clicks both use this.</summary>
public sealed record TargetLayout(Box Panel, Box Label, IReadOnlyList<Box> Menus, Box List, IReadOnlyList<Box> Options)
{
    public const double Y = 70, Height = 28, Padding = 8, Gap = 6, LabelWidth = 126, MenuWidth = 136, OptionWidth = 190, OptionHeight = 28;

    public static TargetLayout Of(double screenWidth, int menus, int open, int options)
    {
        // On a narrow screen the menus share what there is.
        double each = Math.Min(MenuWidth, (screenWidth - 20 - 2 * Padding - LabelWidth - menus * Gap) / Math.Max(1, menus));
        double width = 2 * Padding + LabelWidth + menus * (each + Gap);
        var panel = new Box((screenWidth - width) / 2, Y, width, Height + 2 * Padding);
        double y = panel.Y + Padding, x = panel.X + Padding;
        var boxes = Enumerable.Range(0, menus).Select(i => new Box(x + LabelWidth + Gap + i * (each + Gap), y, each, Height)).ToArray();
        if (open < 0 || open >= menus || options == 0)
            return new TargetLayout(panel, new Box(x, y, LabelWidth, Height), boxes, default, Array.Empty<Box>());
        var list = new Box(Math.Min(boxes[open].X, screenWidth - OptionWidth - 10), y + Height + 2, OptionWidth, options * OptionHeight + 8);
        return new TargetLayout(panel, new Box(x, y, LabelWidth, Height), boxes, list,
            Enumerable.Range(0, options).Select(i => new Box(list.X + 4, list.Y + 4 + i * OptionHeight, OptionWidth - 8, OptionHeight)).ToArray());
    }

    public bool Covers(double x, double y) => Panel.Contains(x, y) || List.Contains(x, y);
}
