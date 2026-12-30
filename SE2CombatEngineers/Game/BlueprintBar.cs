namespace SE2CombatEngineers.Game;

/// <summary>Which tab, page and design of the blueprint bar is chosen. Input step only.</summary>
internal static class BlueprintBar
{
    private static string? _tab, _units;
    private static Plant? _plant; // the building whose goods the bar shows
    private static int _page;
    private static readonly BarSlide Slide = new();

    private static (List<string> Tabs, int Tab, List<Design> Shown, int Page, int Pages, BarLayout Layout)? Read()
    {
        var (width, height) = Overlay.Size;
        if (width < 100 || height < 100 || Designs.All.Count == 0)
            return null;
        _plant = RtsView.PlantShown;
        IReadOnlyList<Design> all = _plant is { } plant ? Production.Tiles(plant) : ConveyorTool.Tiles.Append(CableTool.Tile).Concat(Barracks.Tiles).Concat(Research.Tiles).Concat(Designs.OfSide.Where(d => d.Own || d.AsBuilding || d.Renegade)).ToArray(); // units only when the player put them there
        // With a garage, population centre or the like selected the bar only holds what it makes, else the buildings.
        string? units = _plant != null ? Production.Tab : RtsView.UnitsOfSelected;
        if (units != _units)
        {
            _units = units;
            _page = 0;
        }
        var tabs = units != null ? new List<string> { units } : DesignGroups.Order.Where(g => DesignGroups.AlwaysShown(g) || all.Any(d => InTab(d, g))).ToList();
        int tab = Math.Max(0, tabs.IndexOf(_tab ?? ""));
        var designs = all.Where(d => InTab(d, tabs[tab])).ToList();
        int size = BarLayout.PageSize(width), pages = BarLayout.Pages(designs.Count, size);
        _page = Math.Clamp(_page, 0, pages - 1);
        var shown = designs.Skip(_page * size).Take(size).ToList();
        return (tabs, tab, shown, _page, pages, BarLayout.Of(width, height, tabs.Count, shown.Count, pages, Slide.Out));
    }

    /// <summary>Unfinished: only what the player saved, the game's own are in the editor. While they place renegades (debug menu), all the game has for those is kept there.</summary>
    private static bool InTab(Design design, string tab) => tab == DesignGroups.Unfinished ? design.Renegade || design.Own && DesignGroups.Shows(tab, design.Category) : DesignGroups.Shows(tab, design.Category);

    /// <summary>0 slid down, 1 all there.</summary>
    public static double Out => Slide.Out;

    /// <summary>What to draw, or null when there is nothing to choose from yet.</summary>
    public static BarState? State(string? note, double now)
    {
        Slide.Update(now);
        if (Read() is not { } bar)
            return null;
        var armed = BuildTool.Armed;
        return new BarState(bar.Tabs, bar.Tab, bar.Shown.Select(d => new BarItem(d.Name, d.Recipe is { } recipe && _plant is { } plant ? Production.Title(plant, recipe) : d.Topic is { } topic ? Research.Title(topic) : d.Soldier != null ? Barracks.Title(d) : (_units != null ? Workshop.Title(d) : Construction.Title(d)) is { } building ? building : !DebugMenu.UnlockAll && Research.Later(d) is { } later ? $"RESEARCH: {later.ToLowerInvariant()}" : BuildTool.UnfinishedLock(d) != null ? "UNFINISHED" : BuildTool.CentreLock(d) != null ? $"LOCKED: {d.Category.Title.ToLowerInvariant()}" : _units == null && Treasury.Lock(d) != null ? "TOO EXPENSIVE" : d.Category.Title, d.Icon, !CanMake(d))).ToArray(),
            armed == null ? bar.Shown.FindIndex(d => d.Topic is { } t && t.Name == Research.Current) : bar.Shown.FindIndex(d => d.Key == armed.Key), bar.Page, bar.Pages, note,
            _plant != null ? "Click: make 1 more. Shift + click: 10, Alt + click: 100, Shift + Alt + click: 1000. Right click: make it all the time, or stop making it"
            : bar.Shown.Count == 0 ? DesignGroups.EmptyNote(bar.Tabs[bar.Tab], RtsView.EditorKey)
            : bar.Tabs[bar.Tab] == DesignGroups.Topics ? "Click a topic to research it with the notes in your containers. Right click: stop"
            : bar.Tabs[bar.Tab] == "Infantry" ? "Click one to train them. They come out in front of the building"
            : bar.Tabs[bar.Tab] == DesignGroups.FromCentre ? "Click somebody to train them. They come out next to the building"
            : _units != null ? "Click a unit to build it. It is put down next to the building. Click the ground to go back to the buildings" : DebugMenu.Renegades ? "RENEGADES: what you place is hostile" : null, Hovered(bar.Layout, bar.Shown)) { Out = Slide.Out, Open = Slide.Open };
    }

    /// <summary>False while something is in the way of it: people, material, or that it comes later.</summary>
    private static bool CanMake(Design d) => d.Recipe != null || (d.Topic is { } topic ? Research.Why(topic) == null : d.Soldier != null ? Barracks.Why(d) == null
        : d.IsTool || (DebugMenu.UnlockAll || Research.Later(d) == null) && BuildTool.UnfinishedLock(d) == null && (_units != null ? Workshop.Why(d) : BuildTool.CentreLock(d) ?? BuildTool.WorkersLock(d) ?? Treasury.Lock(d)) == null);

    /// <summary>The tile under the mouse with its whole name and category.</summary>
    private static BarTip? Hovered(BarLayout layout, List<Design> shown)
    {
        var (x, y) = RtsView.BarPointer;
        if (BarLayout.At(layout.Tiles, x, y) is not (>= 0 and var tile))
            return null;
        var design = shown[tile];
        if (design.Recipe is { } recipe)
            return Production.Tip(tile, recipe);
        if (design.Topic is { } topic)
            return new BarTip(tile, topic.Name, $"Topic - takes {topic.Notes} research notes Mk{topic.Mark}", Research.Why(topic), topic.What);
        if (design.Soldier != null)
            return new BarTip(tile, design.Name, DebugMenu.Renegades ? $"{design.Group} - hostile" : $"{design.Group} - takes one person of your population", Barracks.Why(design), Barracks.About(design));
        var tip = TipOf(design, tile, BuildTool.UnfinishedLock(design) ?? (_units != null && !design.IsTool ? Workshop.Why(design) : BuildTool.CentreLock(design) ?? BuildTool.WorkersLock(design) ?? Treasury.Lock(design)));
        if (!design.IsTool)
            tip = tip with { Notes = Treasury.Lines(design).Concat(tip.Notes).ToArray() };
        return _units != null && !design.IsTool ? tip with { Category = $"{tip.Category}, takes {Workshop.Seconds(design):0} s to build and 1 person" } : tip;
    }

    /// <summary>Also for the editor. <paramref name="locked"/>: why it can't be placed now.</summary>
    public static BarTip TipOf(Design design, int tile, string? locked)
    {
        string what = design.IsTool ? $"{design.Group} - tool: {design.Category.Title.ToLowerInvariant()}" : design.Category.Complete ? $"{design.Group} - {design.Category.Title.ToLowerInvariant()}" : design.Category.Title;
        if (design.AsBuilding && design.Category.Workers > 0)
            what += $" - takes {GridRules.People(design.Category.Workers)}";
        return new BarTip(tile, design.Name, what, locked, Research.Later(design) is { } later ? $"{later} is not researched yet" : null);
    }

    /// <summary>True if the point is on the bar.</summary>
    public static bool Covers(double x, double y) => Read() is { } bar && bar.Layout.Covers(x, y);

    /// <summary>Right click on a tile. Only what a building makes takes notice of it: goods all the time or no more, one unit less.</summary>
    public static void RightClick(double x, double y)
    {
        if (Read() is not { } bar || BarLayout.At(bar.Layout.Tiles, x, y) is not (>= 0 and var tile))
            return;
        var design = bar.Shown[tile];
        if (design.Recipe is { } recipe)
        {
            if (_plant is { } plant)
                Production.Switch(plant, recipe);
        }
        else if (design.Topic is { } topic)
            Research.Stop(topic);
        else if (design.Soldier != null)
            Barracks.Cancel(design);
        else if (_units != null && design is { IsTool: false, AsBuilding: false })
            Workshop.Cancel(design);
    }

    /// <param name="pieces">How many to order, if it is something to make.</param>
    public static void Click(double x, double y, int pieces = 1)
    {
        if (Read() is not { } bar)
            return;
        if (bar.Layout.Handle.Contains(x, y))
            Slide.Switch();
        else if (BarLayout.At(bar.Layout.Tabs, x, y) is >= 0 and var tab)
            Open(bar.Tabs[tab]);
        else if (BarLayout.At(bar.Layout.Tiles, x, y) is >= 0 and var tile)
            Choose(bar.Shown[tile], pieces);
        else
            TurnPage(bar.Layout.ArrowAt(x, y));
    }

    /// <summary>A number key, counted from 0.</summary>
    public static void Key(int index)
    {
        if (Read() is { } bar && index < bar.Shown.Count)
            Choose(bar.Shown[index]);
    }

    public static void NextTab(int by)
    {
        if (Read() is { } bar)
            Open(bar.Tabs[(bar.Tab + by + bar.Tabs.Count) % bar.Tabs.Count]);
    }

    public static void TurnPage(int by) => _page += by; // Read keeps it in range

    /// <summary>Shows the tab of a design whose category has just changed.</summary>
    public static void Open(string tab)
    {
        // A unit has no tab among the buildings: stay where it was picked.
        if (Read() is not { } bar || !bar.Tabs.Contains(tab))
            return;
        _tab = tab;
        _page = 0;
    }

    private static void Choose(Design design, int pieces = 1)
    {
        if (design.Recipe is { } recipe)
        {
            if (_plant is { } plant)
                Production.Make(plant, recipe, pieces);
            return;
        }
        if (design.Topic is { } topic)
        {
            Research.Choose(topic);
            return;
        }
        if (design.Soldier != null)
        {
            Barracks.Order(design);
            return;
        }
        if (_units != null && design is { IsTool: false, AsBuilding: false })
        {
            Workshop.Order(design);
            return;
        }
        Arm(design);
    }

    private static void Arm(Design design) => BuildTool.Arm(BuildTool.Armed?.Key == design.Key ? null : design);
}