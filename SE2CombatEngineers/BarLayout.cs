namespace SE2CombatEngineers;

public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
}

/// <summary>
/// Where the parts of the blueprint bar are on screen. The drawing and the mouse clicks both use this,
/// so they can't disagree. The bar never takes mouse input itself; clicks are looked up here.
/// </summary>
/// <param name="Left">Arrow to the page before, <paramref name="Right"/> to the next one.</param>
/// <param name="Handle">The arrow on top of it that slides it down and up.</param>
public sealed record BarLayout(Box Panel, IReadOnlyList<Box> Tabs, IReadOnlyList<Box> Tiles, Box Left, Box Right, Box Handle)
{
    public const double Height = 2 * Padding + TabHeight + Gap + TileHeight + Gap + NoteHeight, Bottom = 12, HandleWidth = 84, HandleHeight = 26;

    /// <summary>Where its upper edge is.</summary>
    /// <param name="out">0 slid down, 1 all there.</param>
    public static double TopOf(double screenHeight, double @out) => screenHeight - (Height + Bottom) * @out;

    public bool Covers(double x, double y) => Panel.Contains(x, y) || Handle.Contains(x, y);

    /// <summary>A tab that is alone has room for a long name.</summary>
    public const double LoneTabWidth = 280;

    public const double TileWidth = 136, TileHeight = 112, TabWidth = 118, TabHeight = 28, Gap = 6, Padding = 10, NoteHeight = 22, ArrowWidth = 34;

    /// <summary>Tiles per page: as many as fit. Only the first nine have a number key.</summary>
    public static int PageSize(double screenWidth) =>
        (int)Math.Max(1, Math.Floor((screenWidth - 2 * (Padding + ArrowWidth + Gap) - 20 + Gap) / (TileWidth + Gap)));

    public static int Pages(int designs, int pageSize) => Math.Max(1, (designs + pageSize - 1) / pageSize);

    /// <param name="pages">With more than one, the last page is as wide as the others, so the arrows stay under the mouse.</param>
    public static BarLayout Of(double screenWidth, double screenHeight, int tabs, int tiles, int pages, double @out = 1)
    {
        int places = pages > 1 ? PageSize(screenWidth) : tiles;
        double tabWidth = tabs == 1 ? LoneTabWidth : TabWidth, tabsWidth = tabs * (tabWidth + Gap) - Gap, tilesWidth = Math.Max(0, places * (TileWidth + Gap) - Gap);
        // Many tabs on a narrow screen: squeeze them instead of running off it.
        double room = screenWidth - 2 * Padding - 20;
        if (tabs > 0 && tabsWidth > room)
        {
            tabWidth = Math.Max(20, (room + Gap) / tabs - Gap);
            tabsWidth = tabs * (tabWidth + Gap) - Gap;
        }
        double width = Math.Max(Math.Max(tabsWidth, tilesWidth + 2 * (ArrowWidth + Gap)), 560) + 2 * Padding;
        var panel = new Box((screenWidth - width) / 2, TopOf(screenHeight, @out), width, Height);
        double tabX = panel.X + (width - tabsWidth) / 2, tileX = panel.X + (width - tilesWidth) / 2;
        double tileY = panel.Y + Padding + TabHeight + Gap;
        return new BarLayout(panel,
            Enumerable.Range(0, tabs).Select(i => new Box(tabX + i * (tabWidth + Gap), panel.Y + Padding, tabWidth, TabHeight)).ToArray(),
            Enumerable.Range(0, tiles).Select(i => new Box(tileX + i * (TileWidth + Gap), tileY, TileWidth, TileHeight)).ToArray(),
            new Box(panel.X + Padding, tileY, ArrowWidth, TileHeight), new Box(panel.X + width - Padding - ArrowWidth, tileY, ArrowWidth, TileHeight),
            new Box(panel.X + width - HandleWidth - 24, panel.Y - HandleHeight, HandleWidth, HandleHeight));
    }

    /// <summary>-1 on the left arrow, 1 on the right one, else 0.</summary>
    public int ArrowAt(double x, double y) => Left.Contains(x, y) ? -1 : Right.Contains(x, y) ? 1 : 0;

    public static int At(IReadOnlyList<Box> boxes, double x, double y)
    {
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i].Contains(x, y))
                return i;
        return -1;
    }
}