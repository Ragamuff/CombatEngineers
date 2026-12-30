namespace SE2CombatEngineers;

/// <summary>What a unit does now and what comes after that, one order at a time. Not for several threads.</summary>
/// <param name="repeats">Orders that come back to the end of the line when they are done: a patrol, or loading and unloading over and over.</param>
public sealed class Route<T>(Func<T, bool> repeats) where T : class
{
    private readonly List<T> _next = new();
    private T[] _shown = Array.Empty<T>();

    public T? Now { get; private set; }
    /// <summary>What comes after it. The list is never changed, only replaced.</summary>
    public IReadOnlyList<T> Next => _shown;

    /// <summary>Forgets everything else. Null: nothing to do.</summary>
    public void Set(T? order, params T[] then)
    {
        _next.Clear();
        _next.AddRange(then);
        Now = order;
        _shown = _next.ToArray();
    }

    /// <summary>Puts it at the end of the line.</summary>
    /// <returns>True when there was nothing else to do, so it starts right now.</returns>
    public bool Add(T order)
    {
        if (Now == null)
        {
            Now = order;
            return true;
        }
        _next.Add(order);
        _shown = _next.ToArray();
        return false;
    }

    /// <summary>Takes an order as the player gave it. The first point of a patrol also needs one to come back to: where the way there starts.</summary>
    /// <param name="order">Null: stop.</param>
    /// <param name="back">The same order, but for the place where the unit is (null), or where the given order leads to. Returns null when none is needed.</param>
    /// <returns>True when what it does now has changed.</returns>
    public bool Take(T? order, bool queued, Func<T?, T?> back)
    {
        if (order == null)
        {
            Set(null);
            return true;
        }
        if (!queued)
            Set(null);
        bool first = repeats(order) && (Now == null || !repeats(Now)) && !_next.Any(repeats);
        var before = _next.Count > 0 ? _next[^1] : Now;
        bool starts = Add(order);
        if (first && back(before) is { } home)
            Add(home);
        return starts;
    }

    /// <summary>The order now is done. Returns the one after it, or null when that was the last.</summary>
    public T? Done()
    {
        if (Now is { } done && repeats(done))
            _next.Add(done);
        Now = _next.Count > 0 ? _next[0] : null;
        if (Now != null)
            _next.RemoveAt(0);
        _shown = _next.ToArray();
        return Now;
    }
}
