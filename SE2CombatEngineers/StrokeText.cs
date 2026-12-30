namespace SE2CombatEngineers;

/// <summary>Capital letters made of straight lines, for the screens of blocks.</summary>
public static class StrokeText
{
    // Points on a field 2 wide and 4 high, seen from the lower left: pairs of digits. A space lifts the pen.
    private static readonly Dictionary<char, string> Letters = new()
    {
        ['A'] = "0003142320 0222", ['B'] = "000414231202 12211000",
        ['C'] = "24040020", ['D'] = "00041423211000", ['E'] = "24040020 0212", ['G'] = "240400202212", ['H'] = "0004 2024 0222", ['I'] = "1014", ['L'] = "040020",
        ['M'] = "0004122420", ['N'] = "00042024", ['O'] = "0004242000", ['R'] = "0004242202 1220", ['S'] = "240402222000", ['T'] = "0424 1410", ['U'] = "04002024",
    };

    /// <summary>The lines of a text of several rows, filling a field around 0 as large as it may be without changing its shape.</summary>
    public static IReadOnlyList<(double X1, double Y1, double X2, double Y2)> Lines(string text, double width, double height)
    {
        var rows = text.Split('\n');
        double wide = rows.Max(r => r.Length) * 3 - 1, high = rows.Length * 5.5 - 1.5, scale = Math.Min(width / wide, height / high);
        var lines = new List<(double, double, double, double)>();
        for (int row = 0; row < rows.Length; row++)
            for (int i = 0; i < rows[row].Length; i++)
            {
                if (!Letters.TryGetValue(rows[row][i], out var strokes))
                    continue;
                double x = i * 3 - (rows[row].Length * 3 - 1) / 2.0, y = high / 2 - 4 - row * 5.5;
                foreach (string stroke in strokes.Split(' '))
                    for (int p = 0; p + 3 < stroke.Length; p += 2)
                        lines.Add(((x + stroke[p] - '0') * scale, (y + stroke[p + 1] - '0') * scale, (x + stroke[p + 2] - '0') * scale, (y + stroke[p + 3] - '0') * scale));
            }
        return lines;
    }
}
