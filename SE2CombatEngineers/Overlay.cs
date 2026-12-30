using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace SE2CombatEngineers;

public readonly record struct KeyHint(string Key, string Text);

/// <summary>The panel of the selected thing: a small line with its own name, then what it is, its health and why. Picks: a click on one of the goods chooses it.</summary>
public sealed record SelectionPanel(string? Name, string Title, string? Subtitle, bool Complete, Health? Health, IReadOnlyList<ReasonLine> Reasons, string? Warning = null, IReadOnlyList<string>? Stats = null, string? Story = null, IReadOnlyList<Goods>? Goods = null, bool? Followed = null, bool Picks = false);

/// <summary>One tile of the bar. Icon: something Overlay.Picture understands, or null. Dim: it can't be made now.</summary>
public sealed record BarItem(string Name, string Title, object? Icon, bool Dim = false);


/// <summary>Name and buttons at the top of the editor, and the menus below them.</summary>
public sealed record EditorTop(string Name, IReadOnlyList<EditorButton> Buttons, IReadOnlyList<double> Widths, TargetState Target);

/// <summary>The tools at the left edge. Out: 0 rolled in, 1 rolled out.</summary>
public sealed record SideState(SideLayout Layout, IReadOnlyList<SideRow> Rows, double Out, bool Open);

/// <summary>A question; with Field, something is typed into it.</summary>
public sealed record AskState(AskLayout Layout, string Text, TextLine? Field, IReadOnlyList<string> Buttons);

/// <summary>Everything of the editor besides the bar. Frame: around what is being selected.</summary>
public sealed record EditorView(EditorTop Top, SideState Side, AskState? Ask, Box? Frame)
{
    /// <summary>The same text as long as it looks the same.</summary>
    public string Key()
    {
        static string List<T>(IEnumerable<T>? items) => items == null ? "" : string.Join(";", items);
        return $"{Top.Name}|{List(Top.Buttons)}|{List(Top.Target.Menus)}|{Top.Target.Open}|{Top.Target.Chosen}|{Side.Out}|{Side.Open}|{Ask?.Text}|{Ask?.Field}|{List(Ask?.Buttons)}|{Frame}|"
            + string.Join("|", Side.Rows.Select(r => $"{r.Text},{r.Value},{r.Fraction},{r.On},{r.Chosen},{List(r.Buttons)},{List(r.Colors)}"));
    }
}

/// <summary>The blueprint bar at the bottom.</summary>
public sealed record BarState(IReadOnlyList<string> Tabs, int Tab, IReadOnlyList<BarItem> Items, int Armed, int Page, int Pages, string? Note, string? Hint = null, BarTip? Tip = null)
{
    /// <summary>0 slid down, 1 all there; and where it is going.</summary>
    public double Out { get; init; } = 1;
    public bool Open { get; init; } = true;
}

/// <summary>What is written above a tile of the bar while the mouse is on it.</summary>
public sealed record BarTip(int Tile, string Name, string Category, params string?[] Notes)
{
    public override string ToString() => $"{Tile},{Name},{Category},{string.Join(",", Notes)}";
}

/// <summary>Everything the overlay shows, published as one immutable value from the engine thread.</summary>
public sealed record OverlayState(string? Title, IReadOnlyList<KeyHint> Hints, double HintsOpacity, SelectionPanel? Selected, BarState? Bar, EditorView? Editor = null, IReadOnlyList<TotalTile>? Totals = null, IReadOnlyList<SideRow>? Debug = null, int HoveredTotal = -1, IReadOnlyList<SideButton>? Groups = null, ListView? List = null, IReadOnlyList<SideButton>? Actions = null, int Shapes = 0, IReadOnlyList<Chapter>? Guide = null, int Page = 0);

/// <summary>
/// Key hints (top left) and the "why this category" list (right). Every control is created and
/// changed on the UI thread only, and the panels never take mouse input.
/// </summary>
public static class Overlay
{
    public static Action<string>? Error;

    private static OverlayState? _pending;
    private static int _posted;

    // UI thread only.
    private static Canvas? _layer;
    private static Border? _hints, _reasons;
    private static Canvas? _bar, _top, _tools, _totals, _debug, _groups, _list, _actions, _guide;
    private const double PanelTop = 120;
    private static Box[]? _panelBox, _eyeBox; // replaced as a whole
    private static (Box Box, int Resource)[] _switchBoxes = Array.Empty<(Box, int)>(); // replaced as a whole
    private static (Box Box, Guid Item)[] _goodBoxes = Array.Empty<(Box, Guid)>(); // replaced as a whole
    private static readonly List<(int Line, StackPanel? Beside, int Column, int Row, Guid Item)> Picked = new(); // the goods in that window one can choose
    private static StackPanel? _lines;                                  // of that window, and which of them have a switch
    private static readonly List<(int Line, int Resource)> Switches = new();
    private const double SwitchWide = 30, SwitchHigh = 16, EdgeX = 14, EdgeY = 10;
    private const double EyeWide = 30, EyeHigh = 22, EyeEdge = 8;
    private static Border? _drag;
    private static Box[]? _dragAt; // replaced as a whole
    private static readonly Dictionary<object, Bitmap?> Icons = new();
    private static readonly List<WeakReference<ContentControl>> Huds = new();
    private static readonly Dictionary<Control, IDisposable?[]> HiddenHuds = new();
    private static bool _hudHidden;
    private static (double, double)[] _size = { (0, 0) }; // replaced as a whole, read from any thread
    private static bool _failed;

    /// <summary>Any thread. Size of the area the overlay draws in; 0 until it was shown once.</summary>
    public static (double Width, double Height) Size => Volatile.Read(ref _size)[0];

    /// <summary>Any thread. Where the window of the selected unit is while it has buttons below it, else null.</summary>
    /// <summary>The eye in the corner of that window, while there is one.</summary>
    public static Box? EyeBox => Volatile.Read(ref _eyeBox) is { } box ? box[0] : null;
    /// <summary>Any thread. The resource whose switch is at a place in that window, or null.</summary>
    public static int? SwitchAt(double x, double y)
    {
        foreach (var (box, resource) in Volatile.Read(ref _switchBoxes))
            if (box.Contains(x, y))
                return resource;
        return null;
    }
    /// <summary>Any thread. What one chooses with a click there: an item, Guid.Empty for everything, or null for nothing.</summary>
    public static Guid? GoodAt(double x, double y)
    {
        foreach (var (box, item) in Volatile.Read(ref _goodBoxes))
            if (box.Contains(x, y))
                return item;
        return null;
    }
    public static Box? PanelBox => Volatile.Read(ref _panelBox) is { } box ? box[0] : null;

    /// <summary>Any thread. Null hides everything.</summary>
    public static void Show(OverlayState? state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _posted, 1) == 0)
            Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>Turns an icon into a picture. Called on the UI thread. The game can't decode image files for us, so this goes through its own loader.</summary>
    public static Func<object, Bitmap?>? Picture;

    /// <summary>Any thread. One has changed: read them again when they are next shown.</summary>
    public static void ForgetPictures() => Dispatcher.UIThread.Post(Icons.Clear);

    /// <summary>UI thread. The game has opened a part of its HUD, for the first time or again.</summary>
    public static void AddHud(object screen)
    {
        if (screen is not ContentControl c)
            return;
        Huds.RemoveAll(h => !h.TryGetTarget(out var other) || ReferenceEquals(other, c));
        Huds.Add(new WeakReference<ContentControl>(c));
        if (_hudHidden)
            Hide(c);
    }

    /// <summary>The game resets the screen itself each time it opens it, so what is inside gets hidden. On top of the game's own values, which stay.</summary>
    private static void Hide(ContentControl screen)
    {
        if (screen.Content is Control c && !HiddenHuds.ContainsKey(c))
            HiddenHuds[c] = new[]
            {
                c.SetValue(Visual.OpacityProperty, 0.0, Avalonia.Data.BindingPriority.Animation),
                c.SetValue(Avalonia.Input.InputElement.IsHitTestVisibleProperty, false, Avalonia.Data.BindingPriority.Animation),
            };
    }

    /// <summary>Any thread.</summary>
    public static void HideHud(bool hide) => Dispatcher.UIThread.Post(() =>
    {
        _hudHidden = hide;
        if (!hide)
        {
            foreach (var value in HiddenHuds.Values.SelectMany(v => v))
                value?.Dispose();
            HiddenHuds.Clear();
            return;
        }
        foreach (var hud in Huds)
            if (hud.TryGetTarget(out var c))
                Hide(c);
    });

    /// <summary>UI thread. Makes a game control take no room. The game still decides its IsVisible, so that is left alone.</summary>
    public static void Collapse(object? control)
    {
        if (control is not Control c)
            return;
        c.MaxHeight = 0;
        c.Opacity = 0;
        c.IsHitTestVisible = false;
    }

    private static void Apply()
    {
        Interlocked.Exchange(ref _posted, 0);
        if (_failed)
            return;
        try { Render(Volatile.Read(ref _pending)); }
        catch (Exception ex)
        {
            _failed = true;
            Error?.Invoke($"Overlay stopped: {ex}");
        }
    }

    private static void Render(OverlayState? state)
    {
        if (state == null)
        {
            if (_hints != null) _hints.IsVisible = false;
            if (_reasons != null) _reasons.IsVisible = false;
            if (_bar != null) _bar.IsVisible = false;
            if (_top != null) _top.IsVisible = false;
            if (_tools != null) _tools.IsVisible = false;
            if (_totals != null) _totals.IsVisible = false;
            if (_debug != null) _debug.IsVisible = false;
            if (_groups != null) _groups.IsVisible = false;
            if (_list != null) _list.IsVisible = false;
            if (_actions != null) _actions.IsVisible = false;
            if (_guide != null) _guide.IsVisible = false;
            Volatile.Write(ref _panelBox, null);
            Volatile.Write(ref _eyeBox, null);
            Volatile.Write(ref _switchBoxes, Array.Empty<(Box, int)>());
            return;
        }

        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var layer = window == null ? null : OverlayLayer.GetOverlayLayer(window);
        if (layer == null)
            return;
        if (!ReferenceEquals(layer, _layer) || _hints == null || _reasons == null || _bar == null || _top == null || _tools == null || _totals == null || _debug == null || _groups == null || _list == null || _actions == null || _guide == null)
        {
            _layer = layer;
            _hints = NewPanel();
            _reasons = NewPanel();
            Canvas.SetLeft(_hints, 24);
            Canvas.SetTop(_hints, 24);
            Canvas.SetTop(_reasons, PanelTop);
            layer.Children.Add(_hints);
            layer.Children.Add(_reasons);
            _bar = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_bar);
            _top = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_top);
            _tools = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_tools);
            _totals = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_totals);
            _debug = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_debug);
            _groups = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_groups);
            _list = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_list);
            _actions = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_actions);
            _drag = new Border { IsHitTestVisible = false, IsVisible = false, Background = Fill(Color.FromArgb(40, 110, 225, 120)), BorderBrush = Fill(Green), BorderThickness = new Thickness(1.5) };
            layer.Children.Add(_drag);
            _guide = new Canvas { IsHitTestVisible = false }; // over everything else
            layer.Children.Add(_guide);
        }
        if (layer.Bounds.Width > 0 && Size != (layer.Bounds.Width, layer.Bounds.Height))
            Volatile.Write(ref _size, new[] { (layer.Bounds.Width, layer.Bounds.Height) });

        _hints.IsVisible = state.Hints.Count > 0 || state.Title != null;
        _hints.Opacity = state.HintsOpacity;
        if (_hints.IsVisible)
            _hints.Child = BuildHints(state);
        double beside = state.List == null ? 24 : 8 + ListLayout.Takes(state.List.Out);
        Canvas.SetRight(_reasons, beside);
        _reasons.IsVisible = state.Selected != null;
        if (state.Selected != null)
            _reasons.Child = BuildReasons(state.Selected);
        _actions.IsVisible = state.Selected != null && state.Actions is { Count: > 0 } && Size.Width > 0;
        _reasons.MinWidth = _actions.IsVisible ? UnitButtons.Width : 0;
        bool eye = state.Selected?.Followed != null && Size.Width > 0;
        bool switches = state.Selected != null && Switches.Count > 0 && Size.Width > 0;
        bool picks = state.Selected is { Picks: true } && Size.Width > 0;
        if (_actions.IsVisible || eye || switches || picks)
            _reasons.Measure(Avalonia.Size.Infinity); // how big the window gets is only known by measuring it
        Volatile.Write(ref _eyeBox, eye ? new[] { new Box(Size.Width - beside - EyeEdge - EyeWide, PanelTop + EyeEdge, EyeWide, EyeHigh) } : null);
        Volatile.Write(ref _switchBoxes, switches ? SwitchBoxes(Size.Width - beside - _reasons.DesiredSize.Width) : Array.Empty<(Box, int)>());
        Volatile.Write(ref _goodBoxes, picks ? GoodBoxes(Size.Width - beside - _reasons.DesiredSize.Width) : Array.Empty<(Box, Guid)>());
        if (_actions.IsVisible)
        {
            // The buttons hang right below.
            var window_ = new Box(Size.Width - beside - _reasons.DesiredSize.Width, PanelTop, _reasons.DesiredSize.Width, _reasons.DesiredSize.Height);
            var (panel, places) = UnitButtons.Layout(window_, state.Actions!.Count);
            _actions.Children.Clear();
            Put(_actions, panel, new Border { Background = Fill(Color.FromArgb(170, 12, 16, 22)) });
            for (int i = 0; i < places.Count; i++)
                PutButton(_actions, places[i], state.Actions[i].Text, state.Actions[i].On, true);
            Volatile.Write(ref _panelBox, new[] { window_ });
        }
        else
            Volatile.Write(ref _panelBox, null);
        _bar.IsVisible = state.Bar != null && Size.Width > 0;
        if (_bar.IsVisible)
            BuildBar(_bar, state.Bar!);
        _top.IsVisible = state.Editor != null && Size.Width > 0;
        if (_top.IsVisible)
            BuildTop(_top, state.Editor!.Top);
        _tools.IsVisible = _top.IsVisible;
        if (_tools.IsVisible)
            BuildTools(_tools, state.Editor!);
        _totals.IsVisible = state.Totals != null && Size.Width > 0;
        if (_totals.IsVisible)
            BuildTotals(_totals, state.Totals!, state.HoveredTotal);
        _debug.IsVisible = state.Debug != null && Size.Width > 0;
        if (_debug.IsVisible)
            BuildDebug(_debug, state.Debug!);
        _guide.IsVisible = state.Guide is { Count: > 0 } && Size.Width > 0;
        if (_guide.IsVisible)
            BuildGuide(_guide, state.Guide!, Math.Clamp(state.Page, 0, state.Guide!.Count - 1));
        _list.IsVisible = state.List != null && Size.Width > 0;
        if (_list.IsVisible)
            BuildList(_list, state.List!, BarLayout.TopOf(Size.Height, state.Bar?.Out ?? 1));
        _groups.IsVisible = state.Groups is { Count: > 0 } && Size.Width > 0;
        if (_groups.IsVisible)
        {
            _groups.Children.Clear();
            var places = UnitGroups.Layout(BarLayout.TopOf(Size.Height, state.Bar?.Out ?? 1), state.Groups!.Count - state.Shapes, state.Shapes);
            for (int i = 0; i < places.Count; i++)
                PutButton(_groups, places[i], state.Groups[i].Text, state.Groups[i].On, true);
        }
    }

    /// <summary>Any thread. The box that is being dragged. Apart from everything else, which would all be built again with every move of the mouse.</summary>
    public static void ShowDrag(Box? box)
    {
        var last = Volatile.Read(ref _dragAt);
        if (box == null ? last == null : last != null && last[0] == box)
            return;
        Volatile.Write(ref _dragAt, box is { } at ? new[] { at } : null);
        Dispatcher.UIThread.Post(() =>
        {
            if (_drag == null)
                return;
            var now = Volatile.Read(ref _dragAt);
            _drag.IsVisible = now != null;
            if (now == null)
                return;
            (_drag.Width, _drag.Height) = (now[0].Width, now[0].Height);
            Canvas.SetLeft(_drag, now[0].X);
            Canvas.SetTop(_drag, now[0].Y);
        });
    }

    /// <summary>The line at the top: what the player's side has.</summary>
    private static void BuildTotals(Canvas canvas, IReadOnlyList<TotalTile> totals, int hovered)
    {
        canvas.Children.Clear();
        var boxes = TotalsLayout.Of(Size.Width, totals.Count);
        Put(canvas, new Box(boxes[0].X, TotalsLayout.Top, TotalsLayout.Cell * totals.Count, TotalsLayout.High), new Border { Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4) });
        for (int i = 0; i < totals.Count; i++)
        {
            if (i == hovered)
                Put(canvas, boxes[i], new Border { Background = Fill(Color.FromArgb(255, 36, 44, 54)), CornerRadius = new CornerRadius(4) });
            var name = Text(totals[i].Name, 12, Grey);
            name.TextAlignment = TextAlignment.Center;
            Put(canvas, new Box(boxes[i].X, boxes[i].Y + 5, boxes[i].Width, 17), name);
            var value = totals[i].Free is { } free ? Row(Text(free, 16, Green, bold: true), Text($"/ {totals[i].Value}", 16, Amber, bold: true)) : Row(Text(totals[i].Value, 16, Colors.White, bold: true));
            if (totals[i].Change is { } change)
                ((StackPanel)value).Children.Add(Text($"({change})", 16, totals[i].Good ? Green : Red, bold: true));
            Put(canvas, new Box(boxes[i].X, boxes[i].Y + 22, boxes[i].Width, 24), new Border { Child = new Border { HorizontalAlignment = HorizontalAlignment.Center, Child = value } });
        }
        if (hovered < 0 || hovered >= totals.Count || totals[hovered].Details.Count == 0)
            return;
        if (totals[hovered].Table is { Rows.Count: > 0 } table)
        {
            BuildTable(canvas, table, totals[hovered].Details, boxes[hovered].X + TotalsLayout.Cell / 2);
            return;
        }
        var stack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
        foreach (string line in totals[hovered].Details)
            stack.Children.Add(Text(line, 14, Colors.White));
        double wide = Math.Max(TotalsLayout.Cell, totals[hovered].Details.Max(l => l.Length) * 7.8 + 28), x = boxes[hovered].X + (TotalsLayout.Cell - wide) / 2;
        Put(canvas, new Box(Math.Clamp(x, 10, Math.Max(10, Size.Width - wide - 10)), TotalsLayout.Top + TotalsLayout.High + 6, wide, totals[hovered].Details.Count * 22 + 16),
            new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), BorderBrush = Fill(Amber), Child = stack });
    }

    /// <summary>Names at the left, numbers below each other at the right, and below all that some lines.</summary>
    private static void BuildTable(Canvas canvas, InfoTable table, IReadOnlyList<string> lines, double middle)
    {
        const double Line = 20, Cell = 118, Edge = 14;
        double names = Math.Max(210, table.Rows.Max(r => r.Name.Length) * 7.8), wide = Math.Min(Size.Width - 20, Math.Max(names + table.Columns.Count * Cell, lines.Max(l => l.Length) * 7.2) + 2 * Edge);
        double top = TotalsLayout.Top + TotalsLayout.High + 6, x = Math.Clamp(middle - wide / 2, 10, Math.Max(10, Size.Width - wide - 10)), y = top + 8;
        Put(canvas, new Box(x, top, wide, (table.Rows.Count + 1 + lines.Count) * Line + 24), new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), BorderBrush = Fill(Amber) });
        Cells(table.Columns, Grey);
        foreach (var (name, cells) in table.Rows)
        {
            Put(canvas, new Box(x + Edge, y, wide - 2 * Edge, Line), Text(name, 14, cells.Count == 0 ? Amber : Colors.White, bold: cells.Count == 0));
            Cells(cells, Colors.White);
        }
        y += 8;
        foreach (string line in lines)
        {
            var text = Text(line, 13, Grey);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            Put(canvas, new Box(x + Edge, y, wide - 2 * Edge, Line), text);
            y += Line;
        }

        void Cells(IReadOnlyList<string> cells, Color color)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                var text = Text(cells[i], 14, i == cells.Count - 1 ? Green : color);
                text.TextAlignment = TextAlignment.Right;
                Put(canvas, new Box(x + Edge + names + i * Cell, y, Cell - 8, Line), text);
            }
            y += Line;
        }
    }

    private static void BuildDebug(Canvas canvas, IReadOnlyList<SideRow> rows)
    {
        canvas.Children.Clear();
        var (panel, boxes) = DebugMenu.Layout(Size.Width, Size.Height);
        Put(canvas, panel, new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = Fill(Amber) });
        Put(canvas, new Box(panel.X + DebugMenu.Padding, panel.Y + DebugMenu.Padding, panel.Width - 2 * DebugMenu.Padding, DebugMenu.Heading), Text("DEBUG MENU", 16, Amber, bold: true));
        for (int i = 0; i < rows.Count; i++)
            BuildRow(canvas, rows[i], boxes[i], Array.Empty<Box>());
    }

    private static void BuildGuide(Canvas canvas, IReadOnlyList<Chapter> chapters, int page)
    {
        canvas.Children.Clear();
        var layout = TutorialLayout.Of(Size.Width, Size.Height, chapters.Count);
        Put(canvas, layout.Panel, new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = Fill(Amber) });
        Put(canvas, new Box(layout.Panel.X + TutorialLayout.Padding, layout.Panel.Y + TutorialLayout.Padding - 4, layout.Panel.Width - 2 * TutorialLayout.Padding, TutorialLayout.Heading), Text("HOW TO PLAY", 18, Amber, bold: true));
        for (int i = 0; i < chapters.Count; i++)
            PutButton(canvas, layout.Chapters[i], chapters[i].Title, i == page, true);
        Put(canvas, layout.Text, new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = PageOf(chapters[page], layout.Text.Width) });
        PutButton(canvas, layout.Back, "Back", false, page > 0);
        PutButton(canvas, layout.Next, "Next", false, page < chapters.Count - 1);
        PutButton(canvas, layout.Close, "Close", false, true);
    }

    /// <summary>UI thread. The text of one chapter, also for the lobby.</summary>
    public static Control PageOf(Chapter chapter, double width)
    {
        var page = new StackPanel { Width = width, Spacing = 9 };
        page.Children.Add(Text(chapter.Title, 22, Colors.White, bold: true));
        foreach (string line in chapter.Lines)
        {
            string? point = Chapter.PointOf(line);
            var text = Text(point ?? line, 16, Colors.White);
            text.TextWrapping = TextWrapping.Wrap;
            if (point == null)
            {
                page.Children.Add(text);
                continue;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*") };
            row.Children.Add(Text("\u2022", 16, Amber, bold: true));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            page.Children.Add(row);
        }
        return page;
    }

    private static readonly Color Green = Color.FromRgb(110, 225, 120), Red = Color.FromRgb(255, 105, 95), Amber = Color.FromRgb(255, 190, 70), Grey = Color.FromRgb(200, 208, 216), Edge = Color.FromArgb(255, 60, 70, 82), Idle = Color.FromArgb(255, 45, 55, 68);

    private static void BuildTools(Canvas canvas, EditorView view)
    {
        canvas.Children.Clear();
        var layout = view.Side.Layout;
        if (view.Frame is { } frame)
            Put(canvas, frame, new Border { Background = Fill(Color.FromArgb(40, 90, 200, 255)), BorderBrush = Fill(Color.FromRgb(90, 200, 255)), BorderThickness = new Thickness(1.5) });

        // The arrow: points out while rolled in, back in while rolled out.
        double tip = view.Side.Open ? 7 : layout.Handle.Width - 7, back = layout.Handle.Width - tip, middle = layout.Handle.Height / 2;
        Put(canvas, layout.Handle, new Border
        {
            Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(0, 4, 4, 0),
            Child = new Avalonia.Controls.Shapes.Polygon { Points = new List<Point> { new(tip, middle), new(back, middle - 11), new(back, middle + 11) }, Fill = Fill(Amber) },
        });
        if (view.Side.Out > 0)
        {
            Put(canvas, layout.Panel, new Border { Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(0, 4, 4, 0) });
            for (int i = 0; i < view.Side.Rows.Count; i++)
                BuildRow(canvas, view.Side.Rows[i], layout.Rows[i], layout.Parts[i]);
        }

        if (view.Ask is not { } ask)
            return;
        Put(canvas, ask.Layout.Panel, new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = Fill(Amber) });
        var text = Text(ask.Text, 16, Colors.White, bold: true);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextAlignment = TextAlignment.Center;
        Put(canvas, new Box(ask.Layout.Panel.X + AskLayout.Padding, ask.Layout.Panel.Y + AskLayout.Padding, ask.Layout.Panel.Width - 2 * AskLayout.Padding, AskLayout.Line), text);
        if (ask.Field is { } line)
        {
            var field = Text(line.Shown, 15, Colors.White, bold: true);
            field.VerticalAlignment = VerticalAlignment.Center;
            field.Margin = new Thickness(8, 0, 8, 0);
            Put(canvas, ask.Layout.Field, new Border { Background = Fill(Color.FromArgb(255, 28, 35, 44)), BorderThickness = new Thickness(2), BorderBrush = Fill(Amber), Child = field, ClipToBounds = true });
            FindEdges(field, ask.Layout.Field.X + 10);
        }
        else
            Volatile.Write(ref _edges, null);
        for (int i = 0; i < ask.Layout.Buttons.Count; i++)
            PutButton(canvas, ask.Layout.Buttons[i], ask.Buttons[i], on: i == 0, enabled: true);
    }

    /// <summary>All units, at the right edge.</summary>
    private static void BuildList(Canvas canvas, ListView list, double barTop)
    {
        canvas.Children.Clear();
        var layout = ListLayout.Of(Size.Width, barTop, list.Out, list.Filters.Count, list.Rows.Count);
        var dark = Color.FromArgb(235, 12, 16, 22);
        double tip = list.Open ? layout.Handle.Width - 7 : 7, back = layout.Handle.Width - tip, middle = layout.Handle.Height / 2;
        Put(canvas, layout.Handle, new Border
        {
            Background = Fill(dark), CornerRadius = new CornerRadius(4, 0, 0, 4),
            Child = new Avalonia.Controls.Shapes.Polygon { Points = new List<Point> { new(tip, middle), new(back, middle - 11), new(back, middle + 11) }, Fill = Fill(Amber) },
        });
        if (list.Out <= 0)
            return;
        Put(canvas, layout.Panel, new Border { Background = Fill(dark), CornerRadius = new CornerRadius(4, 0, 0, 4) });
        bool empty = list.Search == "";
        var field = Text(empty ? "Search by name" : list.Search, 14, empty ? Color.FromRgb(120, 128, 138) : Colors.White, bold: !empty);
        field.VerticalAlignment = VerticalAlignment.Center;
        field.Margin = new Thickness(8, 0, 8, 0);
        Put(canvas, layout.Search, new Border { Background = Fill(Color.FromArgb(255, 28, 35, 44)), BorderThickness = new Thickness(list.Typing ? 2 : 1), BorderBrush = Fill(list.Typing ? Amber : Edge), Child = field, ClipToBounds = true });
        if (list.Typing)
            FindEdges(field, layout.Search.X + 10);
        for (int i = 0; i < layout.Filters.Count; i++)
            PutButton(canvas, layout.Filters[i], list.Filters[i], i == list.Filter, true);
        for (int i = 0; i < layout.Rows.Count; i++)
        {
            var (unit, on) = list.Rows[i];
            var name = Text(unit.Name, 13, on ? Amber : Colors.White, bold: true);
            var detail = Text(unit.Detail, 12, Grey);
            name.TextTrimming = detail.TextTrimming = TextTrimming.CharacterEllipsis;
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
            stack.Children.Add(name);
            stack.Children.Add(detail);
            Put(canvas, layout.Rows[i], new Border { Background = Fill(i == list.Hovered ? Idle : Color.FromArgb(255, 28, 35, 44)), BorderThickness = new Thickness(on ? 2 : 1), BorderBrush = Fill(on ? Amber : Edge), Child = stack, ClipToBounds = true });
        }
        var foot = Text(list.Foot, 12, Color.FromRgb(150, 158, 168));
        foot.TextAlignment = TextAlignment.Center;
        Put(canvas, layout.Foot, foot);
    }

    private static double[]? _edges; // replaced as a whole

    /// <summary>Any thread. Where the letters of the field one types in are on screen, for TextLine.Clicked.</summary>
    public static IReadOnlyList<double>? FieldEdges => Volatile.Read(ref _edges);

    private static void FindEdges(TextBlock field, double left)
    {
        try
        {
            field.Measure(Avalonia.Size.Infinity);
            var text = field.TextLayout;
            Volatile.Write(ref _edges, Enumerable.Range(0, field.Text!.Length + 1).Select(i => left + text.HitTestTextPosition(i).X).ToArray());
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _edges, null); // a click then goes to the end
            Error?.Invoke($"Field not measured: {ex.Message}");
        }
    }

    private static void BuildRow(Canvas canvas, SideRow row, Box at, IReadOnlyList<Box> parts)
    {
        if (row.Colors is { } colors)
        {
            for (int i = 0; i < parts.Count; i++)
                Put(canvas, parts[i], new Border
                {
                    Background = Fill(Color.FromRgb(colors[i].R, colors[i].G, colors[i].B)), CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(i == row.Chosen ? 3 : 1), BorderBrush = Fill(i == row.Chosen ? Colors.White : Edge),
                });
            return;
        }
        if (row.Buttons is { } buttons)
        {
            for (int i = 0; i < parts.Count; i++)
                PutButton(canvas, parts[i], buttons[i].Text, buttons[i].On, buttons[i].Enabled);
            return;
        }
        var text = Text(row.Text ?? "", row.Heading ? 16 : 13, row.Heading ? Amber : row.Fraction != null || row.On != null ? Colors.White : Grey, bold: row.Heading);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        if (row.Fraction is { } full)
        {
            Put(canvas, at with { Height = 20 }, text);
            var value = Text(row.Value ?? "", 13, Amber, bold: true);
            value.TextAlignment = TextAlignment.Right;
            Put(canvas, at with { Height = 20 }, value);
            PutButton(canvas, parts[0], "-", false, true);
            PutButton(canvas, parts[2], "+", false, true);
            Put(canvas, parts[1], new Border
            {
                Background = Fill(Color.FromArgb(255, 28, 35, 44)), BorderThickness = new Thickness(1), BorderBrush = Fill(Edge),
                Child = new Border { Width = Math.Max(0, (parts[1].Width - 2) * full), HorizontalAlignment = HorizontalAlignment.Left, Background = Fill(Amber) },
            });
            return;
        }
        if (row.On is { } on)
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(8, 0, 50, 0);
            Put(canvas, at, new Border { Background = Fill(Color.FromArgb(255, 28, 35, 44)), Child = text });
            PutButton(canvas, new Box(at.X + at.Width - 48, at.Y + 4, 44, at.Height - 8), on ? "On" : "Off", on, true);
            return;
        }
        Put(canvas, at, text);
    }

    private static void PutButton(Canvas canvas, Box at, string text, bool on, bool enabled)
    {
        var label = Text(text, 13, !enabled ? Color.FromRgb(110, 118, 128) : on ? Colors.Black : Colors.White, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(canvas, at, new Border { Background = Fill(!enabled ? Color.FromArgb(255, 28, 35, 44) : on ? Amber : Idle), Child = label, ClipToBounds = true });
    }

    private static SolidColorBrush Fill(Color color) => new(color);

    private static void BuildTop(Canvas canvas, EditorTop top)
    {
        Color amber = Amber;
        var layout = EditorLayout.Of(Size.Width, top.Widths);
        canvas.Children.Clear();
        Put(canvas, layout.Panel, new Border { Background = new SolidColorBrush(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4) });
        var name = Text(top.Name, 16, Colors.White, bold: true);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(8, 0, 8, 0);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(canvas, layout.Name, new Border { Child = name });
        for (int i = 0; i < layout.Buttons.Count; i++)
        {
            var label = Text(top.Buttons[i].Text, 14, top.Buttons[i].On ? Colors.Black : Colors.White, bold: true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            Put(canvas, layout.Buttons[i], new Border { Background = new SolidColorBrush(top.Buttons[i].On ? amber : Color.FromArgb(255, 45, 55, 68)), Child = label });
        }

        var menus = top.Target;
        var row = TargetLayout.Of(Size.Width, menus.Menus.Count, menus.Open, menus.Options.Count);
        Put(canvas, row.Panel, new Border { Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4) });
        var what = Text("Targeted category", 13, menus.Menus.Any(m => m.On) ? amber : Grey);
        what.VerticalAlignment = VerticalAlignment.Center;
        what.Margin = new Thickness(6, 0, 0, 0);
        Put(canvas, row.Label, new Border { Child = what });
        for (int i = 0; i < row.Menus.Count; i++)
        {
            var (text, on) = (menus.Menus[i].Text, menus.Menus[i].On);
            PutButton(canvas, row.Menus[i] with { Width = row.Menus[i].Width - 18 }, text, on, true);
            Put(canvas, new Box(row.Menus[i].X + row.Menus[i].Width - 18, row.Menus[i].Y, 18, row.Menus[i].Height), new Border
            {
                Background = Fill(on ? amber : Idle),
                Child = new Avalonia.Controls.Shapes.Polygon { Points = new List<Point> { new(3, 11), new(13, 11), new(8, 18) }, Fill = Fill(on ? Colors.Black : amber) },
            });
        }
        if (row.Options.Count == 0)
            return;
        Put(canvas, row.List, new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), BorderBrush = Fill(amber) });
        for (int i = 0; i < row.Options.Count; i++)
        {
            bool chosen = i == menus.Chosen;
            var option = Text(menus.Options[i], 14, chosen ? Colors.Black : Colors.White, bold: chosen);
            option.VerticalAlignment = VerticalAlignment.Center;
            option.Margin = new Thickness(8, 0, 4, 0);
            Put(canvas, row.Options[i], new Border { Background = Fill(chosen ? amber : Colors.Transparent), Child = option });
        }
    }

    private static void Put(Canvas canvas, Box at, Control control)
    {
        control.Width = at.Width;
        control.Height = at.Height;
        Canvas.SetLeft(control, at.X);
        Canvas.SetTop(control, at.Y);
        canvas.Children.Add(control);
    }

    private static void BuildBar(Canvas canvas, BarState bar)
    {
        Color amber = Color.FromRgb(255, 190, 70), grey = Color.FromRgb(200, 208, 216);
        var layout = BarLayout.Of(Size.Width, Size.Height, bar.Tabs.Count, bar.Items.Count, bar.Pages, bar.Out);
        canvas.Children.Clear();
        // Points down while the bar is there, up while it is away.
        double point = bar.Open ? layout.Handle.Height - 7 : 7, flat = layout.Handle.Height - point, centre = layout.Handle.Width / 2;
        Add(layout.Handle, new Border
        {
            Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4, 4, 0, 0),
            Child = new Avalonia.Controls.Shapes.Polygon { Points = new List<Point> { new(centre, point), new(centre - 11, flat), new(centre + 11, flat) }, Fill = Fill(Amber) },
        });
        if (bar.Out <= 0)
        {
            // What has to be said is still said.
            if (bar.Note == null)
                return;
            var said = Text(bar.Note, 14, amber);
            said.TextAlignment = TextAlignment.Center;
            said.VerticalAlignment = VerticalAlignment.Center;
            double width = Math.Min(bar.Note.Length * 8.2 + 28, Size.Width - 20);
            Add(new Box((Size.Width - width) / 2, Size.Height - BarLayout.HandleHeight - 36, width, 30), new Border { Background = Fill(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4), Child = said });
            return;
        }
        Add(layout.Panel, new Border { Background = new SolidColorBrush(Color.FromArgb(235, 12, 16, 22)), CornerRadius = new CornerRadius(4) });
        for (int i = 0; i < layout.Tabs.Count; i++)
        {
            bool open = i == bar.Tab;
            var label = Text(bar.Tabs[i], 13, open ? Colors.Black : grey, bold: open);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            Add(layout.Tabs[i], new Border { Background = new SolidColorBrush(open ? amber : Color.FromArgb(255, 36, 44, 54)), Child = label });
        }
        for (int i = 0; i < layout.Tiles.Count; i++)
        {
            var item = bar.Items[i];
            bool armed = i == bar.Armed;
            var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto"), Margin = new Thickness(5, 4, 5, 4), ClipToBounds = true };
            if (IconOf(item.Icon) is { } picture)
                content.Children.Add(new Image { Source = picture, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3), Opacity = item.Dim ? 0.35 : 1 });
            if (i < 9) // as many as there are number keys
                content.Children.Add(Text((i + 1).ToString(), 14, amber, bold: true));
            var name = Text(item.Name, 12, item.Dim ? grey : Colors.White, bold: true);
            var title = Text(item.Title, 11, grey);
            name.TextTrimming = title.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(name, 1);
            Grid.SetRow(title, 2);
            content.Children.Add(name);
            content.Children.Add(title);
            Add(layout.Tiles[i], new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 28, 35, 44)), Child = content, ClipToBounds = true,
                BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(armed ? amber : Color.FromArgb(255, 60, 70, 82)),
            });
        }
        Arrow(layout.Left, -1, bar.Page > 0);
        Arrow(layout.Right, 1, bar.Page < bar.Pages - 1);
        string page = bar.Pages > 1 ? $"Page {bar.Page + 1} of {bar.Pages} - arrows or mouse wheel for more" : "";
        string line = bar.Note ?? (bar.Hint == null ? page == "" ? "Click a design or press its number" : page : page == "" ? bar.Hint : $"{bar.Hint}  -  {page}");
        var note = Text(line, 13, bar.Note != null ? amber : Color.FromRgb(150, 158, 168));
        note.TextAlignment = TextAlignment.Center;
        note.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(new Box(layout.Panel.X + 8, layout.Panel.Y + layout.Panel.Height - BarLayout.NoteHeight - 6, layout.Panel.Width - 16, BarLayout.NoteHeight), note);

        if (bar.Tip is { } tip && tip.Tile < layout.Tiles.Count)
        {
            var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var lines = new List<TextBlock> { Text(tip.Name, 16, Colors.White, bold: true), Text(tip.Category, 14, grey) };
            var notes = tip.Notes.OfType<string>().SelectMany(n => n.Split('\n')).ToList();
            lines.AddRange(notes.Select(n => Text(n, 13, amber)));
            foreach (var text in lines)
            {
                text.TextAlignment = TextAlignment.Center;
                stack.Children.Add(text);
            }
            // No way to ask for the width before it is on screen, so it is reckoned from the letters.
            double wide = Math.Min(Math.Max(Math.Max(tip.Name.Length * 10.0, tip.Category.Length * 8.2), notes.Select(n => n.Length).DefaultIfEmpty(0).Max() * 7.6) + 28, Size.Width - 20), high = 22 * lines.Count + 16;
            var tile = layout.Tiles[tip.Tile];
            Add(new Box(Math.Clamp(tile.X + tile.Width / 2 - wide / 2, 10, Math.Max(10, Size.Width - wide - 10)), layout.Panel.Y - high - 6, wide, high),
                new Border { Background = Fill(Color.FromArgb(250, 16, 21, 28)), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), BorderBrush = Fill(Amber), Child = stack });
        }

        void Add(Box at, Control control) => Put(canvas, at, control);

        // Always there, dark when there is nothing more on that side.
        void Arrow(Box at, int side, bool more)
        {
            double tip = side < 0 ? 9 : at.Width - 9, back = at.Width - tip, middle = at.Height / 2;
            Add(at, new Border
            {
                Background = new SolidColorBrush(more ? Color.FromArgb(255, 36, 44, 54) : Color.FromArgb(255, 20, 25, 32)),
                Child = new Avalonia.Controls.Shapes.Polygon
                {
                    Points = new List<Point> { new(tip, middle), new(back, middle - 18), new(back, middle + 18) },
                    Fill = new SolidColorBrush(more ? amber : Color.FromRgb(58, 66, 76)),
                },
            });
        }
    }

    private static Bitmap? IconOf(object? icon)
    {
        if (icon == null)
            return null;
        if (Icons.TryGetValue(icon, out var known))
            return known;
        try
        {
            return Icons[icon] = Picture?.Invoke(icon);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Picture {icon} not shown: {ex.Message}");
            return Icons[icon] = null;
        }
    }

    private static Control BuildHints(OverlayState state)
    {
        var stack = new StackPanel { Spacing = 3 };
        if (state.Title != null)
            stack.Children.Add(Text(state.Title, 18, Color.FromRgb(255, 190, 70), bold: true));
        foreach (var h in state.Hints)
            stack.Children.Add(Row(Text(h.Key, 14, Colors.White, bold: true, width: 130), Text(h.Text, 14, Color.FromRgb(200, 208, 216))));
        return stack;
    }

    private const double MostWide = 460;

    /// <summary>Where the switches are, after the window was measured: a bit more than one sees, so they are easy to hit.</summary>
    private static (Box, int)[] SwitchBoxes(double left)
    {
        var boxes = new List<(Box, int)>();
        double y = PanelTop + EdgeY;
        for (int i = 0; _lines != null && i < _lines.Children.Count; i++)
        {
            double high = _lines.Children[i].DesiredSize.Height;
            foreach (var (line, resource) in Switches)
                if (line == i)
                    boxes.Add((new Box(left + EdgeX - 4, y - 2, SwitchWide + 8, high + 4), resource));
            y += high + _lines.Spacing;
        }
        return boxes.ToArray();
    }

    /// <summary>Where the goods are that one can choose, worked out like the switches.</summary>
    private static (Box, Guid)[] GoodBoxes(double left)
    {
        var boxes = new List<(Box, Guid)>();
        if (_lines == null)
            return Array.Empty<(Box, Guid)>();
        foreach (var (line, beside, column, row, item) in Picked)
        {
            double x = left + EdgeX, y = PanelTop + EdgeY + _lines.Children.Take(line).Sum(c => c.DesiredSize.Height + _lines.Spacing);
            Control cell = _lines.Children[line];
            if (beside != null)
            {
                x += beside.Children.Take(column).Sum(c => c.DesiredSize.Width + beside.Spacing);
                var rows = (StackPanel)beside.Children[column];
                y += rows.Children.Take(row).Sum(c => c.DesiredSize.Height + rows.Spacing);
                cell = rows.Children[row];
            }
            boxes.Add((new Box(x, y - 1, cell.DesiredSize.Width, cell.DesiredSize.Height + 2), item));
        }
        return boxes.ToArray();
    }

    /// <summary>A line one can click.</summary>
    private static Control Choice(Control line) => new Border { Background = Fill(Color.FromRgb(36, 52, 66)), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 2), Child = line };

    /// <summary>On: green with its knob on the right.</summary>
    private static Control SwitchOf(bool on) => new Border
    {
        Width = SwitchWide, Height = SwitchHigh, CornerRadius = new CornerRadius(SwitchHigh / 2), Background = Fill(on ? Color.FromRgb(50, 130, 62) : Color.FromRgb(70, 76, 84)), VerticalAlignment = VerticalAlignment.Center,
        Child = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, Fill = Fill(on ? Colors.White : Color.FromRgb(160, 168, 176)), HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(2, 0) },
    };

    private static Control BuildReasons(SelectionPanel c)
    {
        var stack = _lines = new StackPanel { Spacing = 4 };
        Switches.Clear();
        Picked.Clear();
        if (!string.IsNullOrWhiteSpace(c.Name))
            stack.Children.Add(Text(c.Name, 13, Color.FromRgb(160, 168, 176)));
        stack.Children.Add(Text(c.Title, 20, c.Complete ? Colors.White : Color.FromRgb(255, 170, 80), bold: true));
        if (c.Subtitle != null)
            stack.Children.Add(Text(c.Subtitle, 13, Color.FromRgb(160, 168, 176)));
        if (c.Story != null)
        {
            // Two short lines rather than a long one that makes the window wide.
            var story = Text(c.Story, 14, Amber, width: 330);
            story.TextWrapping = TextWrapping.Wrap;
            story.FontStyle = FontStyle.Italic;
            stack.Children.Add(story);
        }
        if (c.Health != null)
            stack.Children.Add(HealthBar(c.Health));
        foreach (string line in c.Stats ?? Array.Empty<string>())
        {
            // A long line goes on below, or the window would reach across the screen.
            var stat = Text(line, 16, Colors.White, bold: true);
            (stat.TextWrapping, stat.MaxWidth) = (TextWrapping.Wrap, MostWide);
            stack.Children.Add(stat);
        }
        if (c.Warning != null)
            stack.Children.Add(Text(c.Warning, 13, Color.FromRgb(255, 105, 95)));
        foreach (var r in c.Reasons)
        {
            Color color = r.State switch
            {
                LineState.Counts => Color.FromRgb(110, 225, 120),
                LineState.Missing or LineState.Wrong => Color.FromRgb(255, 105, 95),
                _ => Color.FromRgb(200, 208, 216),
            };
            // Some, but too few, or none at all.
            string block = r.State == LineState.Missing ? r.Count > 0 ? $"{r.Block} x{r.Count}" : $"No {char.ToLowerInvariant(r.Block[0])}{r.Block[1..]}" : r.Count > 1 ? $"{r.Block} x{r.Count}" : r.Block;
            if (r.Switch is { } resource)
            {
                Switches.Add((stack.Children.Count, resource));
                stack.Children.Add(Row(SwitchOf(!r.Off), Text(block, 14, r.Off ? Color.FromRgb(130, 138, 146) : color, width: 140), Text(r.Role, 14, Color.FromRgb(200, 208, 216))));
            }
            else if (r.Role == "")
                stack.Children.Add(Text(block, 14, color));
            else
                stack.Children.Add(Row(Text(block, 14, color, width: 170), Text(r.Role, 14, Color.FromRgb(200, 208, 216))));
        }
        // Everything is shown: side by side when it is too much for one column, with the buttons still below it.
        var all = c.Goods ?? Array.Empty<Goods>();
        if (c.Picks && all.Any(g => g.Items.Any(i => i.Id != default)))
        {
            Picked.Add((stack.Children.Count, null, 0, 0, Guid.Empty));
            stack.Children.Add(Choice(Text("Everything", 14, Colors.White, bold: true)));
        }
        int columns = Goods.Columns(all.Select(g => g.Lines().Count), (int)((Size.Height - PanelTop - 260 - 24 * (stack.Children.Count + 2 * all.Count)) / (c.Picks ? 28 : 23)));
        foreach (var goods in all)
        {
            stack.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(120, 90, 98, 108)), Margin = new Thickness(0, 4, 0, 2) });
            stack.Children.Add(Text(goods.Heading, 15, Amber, bold: true));
            var lines = goods.Lines();
            int high = (lines.Count + columns - 1) / columns;
            var beside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
            for (int from = 0; from < lines.Count; from += high)
            {
                var column = new StackPanel { Spacing = stack.Spacing };
                for (int i = from; i < Math.Min(from + high, lines.Count); i++)
                {
                    var line = Row(Text(lines[i].Name, 14, Color.FromRgb(200, 208, 216), width: 220), Text(lines[i].Amount, 14, Colors.White, bold: true));
                    if (c.Picks && i < goods.Items.Count && goods.Items[i].Id is var item && item != default)
                    {
                        Picked.Add((stack.Children.Count, beside, beside.Children.Count, column.Children.Count, item));
                        line = Choice(line);
                    }
                    column.Children.Add(line);
                }
                beside.Children.Add(column);
            }
            stack.Children.Add(beside);
        }
        if (c.Followed is not { } followed)
            return stack;
        foreach (var line in stack.Children.OfType<TextBlock>().Take(3))
            line.Margin = new Thickness(0, 0, EyeWide + 8, 0); // room for the eye
        var both = new Grid();
        both.Children.Add(stack);
        both.Children.Add(Eye(followed));
        return both;
    }

    /// <summary>The camera follows this one, or not. The window's own edge is 14 and 10 wide.</summary>
    private static Control Eye(bool on)
    {
        var color = Fill(on ? Green : Colors.White);
        var box = new Canvas { Width = EyeWide - 2, Height = EyeHigh - 2 };
        var lids = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 4,10 Q 14,0 24,10 Q 14,20 4,10 Z"), Stroke = color, StrokeThickness = 1.8 };
        var pupil = new Avalonia.Controls.Shapes.Ellipse { Width = 6, Height = 6, Fill = color };
        Canvas.SetLeft(pupil, 11);
        Canvas.SetTop(pupil, 7);
        box.Children.Add(lids);
        box.Children.Add(pupil);
        return new Border
        {
            Width = EyeWide, Height = EyeHigh, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, EyeEdge - 10, EyeEdge - 14, 0),
            Background = Fill(Color.FromArgb(255, 36, 44, 54)), BorderBrush = Fill(on ? Green : Grey), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = box,
        };
    }

    private static Control HealthBar(Health health)
    {
        const double Width = 170;
        Color color = health.Fraction > 0.6f ? Color.FromRgb(110, 225, 120) : health.Fraction > 0.3f ? Color.FromRgb(255, 190, 70) : Color.FromRgb(255, 105, 95);
        var bar = new Border
        {
            Width = Width, Height = 8, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(120, 90, 98, 108)),
            Child = new Border { Width = Width * health.Fraction, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(color) },
        };
        return Row(bar, Text(health.Text, 14, Colors.White));
    }

    private static Control Row(params Control[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var p in parts)
            row.Children.Add(p);
        return row;
    }

    private static TextBlock Text(string text, double size, Color color, bool bold = false, double width = double.NaN) => new()
    {
        Text = text, FontSize = size, Width = width, Foreground = new SolidColorBrush(color),
        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
    };

    private static Border NewPanel() => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(170, 12, 16, 22)),
        Padding = new Thickness(14, 10, 14, 10),
        IsHitTestVisible = false,
        IsVisible = false,
    };
}
