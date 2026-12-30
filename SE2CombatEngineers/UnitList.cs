namespace SE2CombatEngineers;

/// <summary>What the list can be filtered by.</summary>
public enum UnitKind { Building, Soldier, Vehicle, Aircraft, IonCraft, Spacecraft }

/// <summary>One thing the player has.</summary>
/// <param name="Detail">What it is and what it is doing.</param>
public sealed record ListedUnit(int Id, string Name, string Detail, UnitKind Kind);

/// <summary>What the overlay draws of the list at the right edge.</summary>
/// <param name="Out">0 slid away, 1 all there.</param>
public sealed record ListView(double Out, bool Open, string Search, bool Typing, int Filter, IReadOnlyList<string> Filters, IReadOnlyList<(ListedUnit Unit, bool On)> Rows, int Hovered, string Foot)
{
    public string Key() => $"{Out}|{Open}|{Search}|{Typing}|{Filter}|{string.Join(";", Filters)}|{string.Join(";", Rows)}|{Hovered}|{Foot}";
}

/// <summary>Where its parts are. Drawing and clicks both use this, like BarLayout.</summary>
public sealed record ListLayout(Box Panel, Box Handle, Box Search, IReadOnlyList<Box> Filters, IReadOnlyList<Box> Rows, Box Foot)
{
    public const double Width = 310, Top = 120, Padding = 10, Gap = 5, SearchHeight = 30, FilterHeight = 26, RowHeight = 40, FootHeight = 20, HandleWidth = 26, HandleHeight = 84, AboveBar = 44;
    private const int FiltersPerLine = 3;

    /// <summary>How many lines fit between the top and the bar.</summary>
    public static int Fits(double barTop, int filters) =>
        Math.Max(1, (int)((barTop - AboveBar - Top - 2 * Padding - Above(filters) - FootHeight + Gap) / (RowHeight + Gap)));

    private static double Above(int filters) => SearchHeight + Gap + (filters + FiltersPerLine - 1) / FiltersPerLine * (FilterHeight + Gap);

    public static ListLayout Of(double screenWidth, double barTop, double @out, int filters, int rows)
    {
        double height = 2 * Padding + Above(filters) + Fits(barTop, filters) * (RowHeight + Gap) + FootHeight, x = screenWidth - Width * @out;
        double left = x + Padding, inner = Width - 2 * Padding, each = (inner - (FiltersPerLine - 1) * Gap) / FiltersPerLine, top = Top + Padding;
        return new ListLayout(new Box(x, Top, Width, height), new Box(x - HandleWidth, Top + (height - HandleHeight) / 2, HandleWidth, HandleHeight), new Box(left, top, inner, SearchHeight),
            Enumerable.Range(0, filters).Select(i => new Box(left + i % FiltersPerLine * (each + Gap), top + SearchHeight + Gap + i / FiltersPerLine * (FilterHeight + Gap), each, FilterHeight)).ToArray(),
            Enumerable.Range(0, rows).Select(i => new Box(left, top + Above(filters) + i * (RowHeight + Gap), inner, RowHeight)).ToArray(),
            new Box(left, Top + height - Padding - FootHeight, inner, FootHeight));
    }

    /// <summary>How far other things at the right edge have to move away from it.</summary>
    public static double Takes(double @out) => HandleWidth + Width * @out;

    public bool Covers(double x, double y) => Panel.Contains(x, y) || Handle.Contains(x, y);
}

/// <summary>What a click in the list means.</summary>
public enum ListPick
{
    /// <summary>Only this one.</summary>
    One,
    /// <summary>Shift: all from the one clicked before to this one.</summary>
    Range,
    /// <summary>Ctrl: this one too, or no longer.</summary>
    Switch,
}

/// <param name="Units">Who it is about, in the order of the list.</param>
/// <param name="Twice">A double click.</param>
public sealed record ListClick(IReadOnlyList<int> Units, ListPick How, bool Twice);

/// <summary>The list of all units at the right edge: its search, its filter and what was clicked. Input step only.</summary>
public sealed class UnitList
{
    private static readonly (string Text, UnitKind? Kind)[] Kinds =
    {
        ("All", null), ("Buildings", UnitKind.Building), ("Soldiers", UnitKind.Soldier), ("Vehicles", UnitKind.Vehicle), ("Aircraft", UnitKind.Aircraft), ("Ion craft", UnitKind.IonCraft), ("Spacecraft", UnitKind.Spacecraft),
    };
    private const double DoubleClickSeconds = 0.4;

    private readonly BarSlide _slide = new();
    private int _filter, _first, _clicked;
    private int? _from; // where a range starts: the last one picked without Shift
    private double _clickedAt = double.NegativeInfinity;

    public TextLine Search { get; set; } = TextLine.Of("");
    /// <summary>Keys go into the search field.</summary>
    public bool Typing { get; private set; }

    public void StopTyping() => Typing = false;

    /// <summary>Back to how it starts in a new world.</summary>
    public void Clear() => (Search, Typing, _filter, _first, _from) = (TextLine.Of(""), false, 0, 0, null);

    /// <summary>Those who pass the search and the filter, in the order of the filters. Every word has to be in the name or in what it is.</summary>
    public static IReadOnlyList<ListedUnit> Found(IEnumerable<ListedUnit> all, string search, UnitKind? kind)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return all.Where(u => (kind == null || u.Kind == kind) && words.All(w => u.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || u.Detail.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(u => u.Kind).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Id).ToArray();
    }

    private (IReadOnlyList<ListedUnit> Shown, int Found, int First, ListLayout Layout) Now(IReadOnlyList<ListedUnit> all, double screenWidth, double barTop)
    {
        var found = Found(all, Search.Text, Kinds[_filter].Kind);
        int fits = ListLayout.Fits(barTop, Kinds.Length);
        _first = Math.Clamp(_first, 0, Math.Max(0, found.Count - fits));
        var shown = found.Skip(_first).Take(fits).ToArray();
        return (shown, found.Count, _first, ListLayout.Of(screenWidth, barTop, _slide.Out, Kinds.Length, shown.Length));
    }

    /// <summary>What to draw.</summary>
    public ListView View(IReadOnlyList<ListedUnit> all, Func<int, bool> selected, double screenWidth, double barTop, (double X, double Y) mouse, double now)
    {
        double @out = _slide.Update(now);
        var (shown, count, first, layout) = Now(all, screenWidth, barTop);
        string foot = count == 0 ? all.Count == 0 ? "Nothing here yet" : "Nothing matches"
            : count > shown.Count ? $"{first + 1} - {first + shown.Count} of {count}, mouse wheel for more" : $"{count} {(count == 1 ? "unit" : "units")}. Shift / Ctrl: select several";
        return new ListView(@out, _slide.Open, Typing ? Search.Shown : Search.Text, Typing, _filter,
            Kinds.Select(k => $"{k.Text} {(k.Kind == null ? all.Count : all.Count(u => u.Kind == k.Kind))}").ToArray(),
            shown.Select(u => (u, selected(u.Id))).ToArray(), BarLayout.At(layout.Rows, mouse.X, mouse.Y), foot);
    }

    public bool Covers(IReadOnlyList<ListedUnit> all, double screenWidth, double barTop, double x, double y) => Now(all, screenWidth, barTop).Layout.Covers(x, y);

    /// <summary>A click anywhere on the screen; one beside the field ends typing.</summary>
    /// <param name="edges">Of the letters in the field, see TextLine.Clicked.</param>
    /// <param name="how">What the keys that are held make of it.</param>
    /// <param name="from">The only one that is selected, if it is one: a range starts there.</param>
    public ListClick? Click(IReadOnlyList<ListedUnit> all, double screenWidth, double barTop, double x, double y, double now, IReadOnlyList<double>? edges = null, ListPick how = ListPick.One, int? from = null)
    {
        var (shown, _, _, layout) = Now(all, screenWidth, barTop);
        bool typed = Typing;
        Typing = layout.Search.Contains(x, y) && _slide.Out >= 1;
        if (layout.Handle.Contains(x, y))
            _slide.Switch();
        else if (Typing)
            Search = typed ? Search.Clicked(x, edges) : TextLine.Of(Search.Text);
        else if (BarLayout.At(layout.Filters, x, y) is >= 0 and var filter)
            (_filter, _first) = (filter, 0);
        else if (BarLayout.At(layout.Rows, x, y) is >= 0 and var row)
        {
            bool twice = how == ListPick.One && shown[row].Id == _clicked && now - _clickedAt < DoubleClickSeconds;
            (_clicked, _clickedAt) = (shown[row].Id, how == ListPick.One ? now : double.NegativeInfinity);
            if (how == ListPick.Range)
            {
                // Also what has been scrolled out of sight. The start stays, so the next Shift click can make it longer or shorter.
                var found = Found(all, Search.Text, Kinds[_filter].Kind).Select(u => u.Id).ToList();
                int end = found.IndexOf(_clicked);
                if (from is { } one && found.Contains(one))
                    _from = one;
                else if (!found.Contains(_from ?? 0))
                    _from = _clicked;
                int start = found.IndexOf(_from ?? _clicked);
                return new(found.GetRange(Math.Min(start, end), Math.Abs(end - start) + 1), start == end ? ListPick.One : how, false);
            }
            _from = _clicked;
            return new(new[] { _clicked }, how, twice);
        }
        return null;
    }

    public void Scroll(int by) => _first = Math.Max(0, _first + by);
}
