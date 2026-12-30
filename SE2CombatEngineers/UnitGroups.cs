namespace SE2CombatEngineers;

/// <summary>How a group stands when it gets where it was sent. Column: two beside each other, file: one behind the other, line: all side by side.</summary>
public enum Formation { Block, Spread, Wedge, Column, File, Line }

/// <summary>Units the player has put together, so they can be selected at once. Everybody is in one group at most. Any thread.</summary>
public static class UnitGroups
{
    public sealed record Group(int Number, IReadOnlyList<int> Units, Formation Shape = Formation.Block);

    private static readonly object Gate = new();
    private static Group[] _all = Array.Empty<Group>(); // replaced as a whole

    public static IReadOnlyList<Group> All => Volatile.Read(ref _all);

    /// <summary>The group these units are, or null when they are none, or only a part of one.</summary>
    public static Group? Of(IReadOnlyCollection<int> units) => units.Count == 0 ? null : All.FirstOrDefault(g => g.Units.Count == units.Count && g.Units.All(units.Contains));

    /// <summary>What many units are doing, in a line: the same thing counted once, the most common first, and what they carry added up.</summary>
    public static string Doing(IEnumerable<string> what)
    {
        const string carry = ". They carry ";
        int carried = 0;
        bool any = false;
        var kinds = new List<string>();
        foreach (string one in what.Where(w => w != ""))
        {
            int at = one.IndexOf(carry, StringComparison.Ordinal);
            if (at >= 0 && int.TryParse(one[(at + carry.Length)..], out int some))
                (carried, any) = (carried + some, true);
            kinds.Add(at < 0 ? one : one[..at]);
        }
        var groups = kinds.GroupBy(k => k).OrderByDescending(g => g.Count()).ToArray();
        return string.Join(", ", groups.Take(MostDoings).Select(g => g.Count() == 1 ? g.Key : $"{g.Count()} x {g.Key}"))
            + (groups.Length > MostDoings ? $" and {groups.Length - MostDoings} other things" : "") + (any ? $"{carry}{carried} together" : "");
    }

    private const int MostDoings = 4;

    /// <summary>What is selected after one more was picked with Shift or Ctrl: with it, or without it if it was selected already.</summary>
    public static IReadOnlyList<int> Switched(IReadOnlyList<int> selected, int unit) => selected.Contains(unit) ? selected.Where(u => u != unit).ToArray() : selected.Append(unit).ToArray();

    /// <summary>Makes a group with the lowest free number. They leave the ones they were in.</summary>
    public static Group Make(IReadOnlyCollection<int> units)
    {
        lock (Gate)
        {
            var left = _all.Select(g => g with { Units = g.Units.Except(units).ToArray() }).Where(g => g.Units.Count > 1).ToList();
            var made = new Group(Enumerable.Range(1, left.Count + 1).First(n => left.All(g => g.Number != n)), units.ToArray());
            Volatile.Write(ref _all, left.Append(made).OrderBy(g => g.Number).ToArray());
            return made;
        }
    }

    public static void Form(int number, Formation shape)
    {
        lock (Gate) Volatile.Write(ref _all, _all.Select(g => g.Number == number ? g with { Shape = shape } : g).ToArray());
    }

    public static void Dissolve(int number)
    {
        lock (Gate) Volatile.Write(ref _all, _all.Where(g => g.Number != number).ToArray());
    }

    /// <summary>Takes out those who are gone.</summary>
    public static void Keep(Func<int, bool> lives)
    {
        lock (Gate)
            if (_all.Any(g => !g.Units.All(lives)))
                Volatile.Write(ref _all, _all.Select(g => g with { Units = g.Units.Where(lives).ToArray() }).Where(g => g.Units.Count > 0).ToArray());
    }

    public static void Clear()
    {
        lock (Gate) Volatile.Write(ref _all, Array.Empty<Group>());
    }

    // ------------------------------------------------------------------ the buttons at the left edge

    public const double Width = 190, High = 32, Gap = 6, Left = 24, Above = 12, ShapeWidth = 100;
    public static readonly IReadOnlyList<Formation> Shapes = Enum.GetValues<Formation>();

    /// <summary>The first one makes or dissolves a group and is only there when there is something to do; then one for each group.</summary>
    public static (string? Action, IReadOnlyList<(Group Group, bool On)> Groups) Buttons(IReadOnlyCollection<int> selected)
    {
        var own = Of(selected);
        string? action = own != null ? $"Dissolve group {own.Number}" : selected.Count > 1 ? $"Make a group ({selected.Count})" : null;
        return (action, All.Select(g => (g, ReferenceEquals(g, own))).ToArray());
    }

    /// <summary>Boxes for this many buttons, one above the other, the last just above the bar, and then those for the formations in a second row beside them.</summary>
    public static IReadOnlyList<Box> Layout(double barTop, int count, int shapes = 0) =>
        Stack(Left, Width, count, barTop).Concat(Stack(Left + Width + Gap, ShapeWidth, shapes, barTop)).ToArray();

    private static IEnumerable<Box> Stack(double x, double wide, int count, double barTop) =>
        Enumerable.Range(0, count).Select(i => new Box(x, barTop - Above - (count - i) * (High + Gap) + Gap, wide, High));
}

/// <summary>Dragging a box over the view with the left button. In the units of the overlay.</summary>
public sealed class DragBox
{
    /// <summary>Less than this is a click with a shaky hand.</summary>
    public const double Least = 10;
    private (double X, double Y)? _from;

    /// <summary>The box so far, or null while it is none yet.</summary>
    public Box? Now { get; private set; }

    /// <param name="start">The button went down on the view just now.</param>
    /// <param name="down">It is still down.</param>
    /// <returns>The finished box when the button was let go, else null.</returns>
    public Box? Update(bool start, bool down, double x, double y)
    {
        if (start)
            (_from, Now) = ((x, y), null);
        if (_from is not { } from)
            return null;
        if (!down)
        {
            var done = Now;
            Cancel();
            return done;
        }
        if (Now != null || Math.Abs(x - from.X) > Least || Math.Abs(y - from.Y) > Least)
            Now = new Box(Math.Min(x, from.X), Math.Min(y, from.Y), Math.Abs(x - from.X), Math.Abs(y - from.Y));
        return null;
    }

    public void Cancel() => (_from, Now) = (null, null);
}
