using System.Text.RegularExpressions;

namespace SE2CombatEngineers;

/// <summary>One page of the tutorial. Points begin with "- ".</summary>
public sealed record Chapter(string Title, IReadOnlyList<string> Lines)
{
    /// <summary>A point of a list, without its dash, or null for plain text.</summary>
    public static string? PointOf(string line) => line.StartsWith("- ", StringComparison.Ordinal) ? line[2..] : null;
}

/// <summary>Where the window of the tutorial is in the command view, and everything one clicks in it.</summary>
public sealed record TutorialLayout(Box Panel, IReadOnlyList<Box> Chapters, Box Text, Box Back, Box Next, Box Close)
{
    public const double Padding = 18, Heading = 34, ListWidth = 200, RowHeight = 36, Gap = 5, ButtonWidth = 110, ButtonHeight = 36;

    public static TutorialLayout Of(double screenWidth, double screenHeight, int chapters)
    {
        double width = Math.Min(1080, screenWidth - 40), height = Math.Min(660, screenHeight - 60);
        var panel = new Box((screenWidth - width) / 2, (screenHeight - height) / 2, width, height);
        double top = panel.Y + Padding + Heading, left = panel.X + Padding + ListWidth + Padding, right = panel.X + width - Padding, foot = panel.Y + height - Padding - ButtonHeight;
        Box Button(int fromRight) => new(right - ButtonWidth - fromRight * (ButtonWidth + 8), foot, ButtonWidth, ButtonHeight);
        return new TutorialLayout(panel, Enumerable.Range(0, chapters).Select(i => new Box(panel.X + Padding, top + i * (RowHeight + Gap), ListWidth, RowHeight)).ToArray(),
            new Box(left, top, right - left, foot - 12 - top), Button(2), Button(1), Button(0));
    }
}

/// <summary>The tutorial: its text, and which page is open in the command view. The lobby shows the same pages by itself.</summary>
public static class Tutorial
{
    private static volatile bool _open;
    private static volatile int _page;
    private static volatile IReadOnlyList<Chapter> _pages = Array.Empty<Chapter>();

    public static bool Open => _open;
    public static int Page => _page;
    public static IReadOnlyList<Chapter> Pages => _pages;

    /// <summary>The same text as long as it looks the same.</summary>
    public static string Key => _open ? $"guide{_page}" : "";

    /// <param name="keyOf">The key the player has for an id of PluginKeys.</param>
    public static void Switch(Func<string, string> keyOf)
    {
        if (!_open && _pages.Count == 0)
            _pages = Read(keyOf);
        _open = !_open && _pages.Count > 0;
    }

    public static void Close() => _open = false;

    /// <summary>A click in the window.</summary>
    /// <returns>False beside it.</returns>
    public static bool Click(double screenWidth, double screenHeight, double x, double y)
    {
        var layout = TutorialLayout.Of(screenWidth, screenHeight, _pages.Count);
        if (!layout.Panel.Contains(x, y))
            return false;
        for (int i = 0; i < layout.Chapters.Count; i++)
            if (layout.Chapters[i].Contains(x, y))
                _page = i;
        if (layout.Close.Contains(x, y))
            _open = false;
        else if (layout.Back.Contains(x, y))
            _page = Math.Max(0, _page - 1);
        else if (layout.Next.Contains(x, y))
            _page = Math.Min(_pages.Count - 1, _page + 1);
        return true;
    }

    /// <summary>The text that was built in, see Tutorial.txt.</summary>
    public static IReadOnlyList<Chapter> Read(Func<string, string> keyOf)
    {
        using var stream = typeof(Tutorial).Assembly.GetManifestResourceStream("Tutorial.txt");
        if (stream == null)
            return Array.Empty<Chapter>();
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), keyOf);
    }

    /// <summary>"# " at the very start of a line begins a chapter, every line is a paragraph, {id} becomes a key. What stands above the first chapter is left out.</summary>
    public static IReadOnlyList<Chapter> Parse(string text, Func<string, string> keyOf)
    {
        var chapters = new List<(string Title, List<string> Lines)>();
        foreach (string line in text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0))
            if (line.StartsWith("# ", StringComparison.Ordinal))
                chapters.Add((line[2..], new List<string>()));
            else if (chapters.Count > 0)
                chapters[^1].Lines.Add(Regex.Replace(line, @"\{([a-z-]+)\}", m => keyOf(m.Groups[1].Value)));
        return chapters.Select(c => new Chapter(c.Title, c.Lines)).ToArray();
    }
}
