namespace SE2CombatEngineers;

/// <summary>How soon somebody may ask the game for a way again: after a moment when it found one, later and later while it finds none.</summary>
public sealed class Retry
{
    public const double AfterFound = 1, MostAfterNone = 4; // seconds
    private double _from;
    private int _refused;

    public bool Ready(double now) => now >= _from;

    public void Asked(double now, bool found)
    {
        _refused = found ? 0 : _refused + 1;
        _from = now + (found ? AfterFound : Math.Min(MostAfterNone, Math.Pow(2, Math.Min(_refused, 10) - 1)));
    }

    /// <summary>A new order is answered at once.</summary>
    public void Reset() => (_from, _refused) = (0, 0);
}

/// <summary>How long parts of the work take, summed up until they are written to the log. Any thread.</summary>
public sealed class Timing
{
    /// <summary>Milliseconds one step of the simulation may take, at 60 a second.</summary>
    public const double Step = 1000.0 / 60;

    private sealed class Part { public int Times, Late; public double Sum, Most; }

    private readonly object _gate = new();
    private readonly Dictionary<string, Part> _parts = new();
    private readonly Dictionary<string, int> _counts = new();

    public void Add(string part, double ms)
    {
        lock (_gate)
        {
            if (!_parts.TryGetValue(part, out var p))
                _parts[part] = p = new Part();
            p.Times++;
            p.Sum += ms;
            p.Most = Math.Max(p.Most, ms);
            if (ms > Step)
                p.Late++;
        }
    }

    public void Count(string what)
    {
        lock (_gate) _counts[what] = _counts.GetValueOrDefault(what) + 1;
    }

    /// <summary>Everything since the last time, and starts anew. In ms: the average, and the longest in brackets.</summary>
    public string Take()
    {
        lock (_gate)
        {
            var lines = _parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => FormattableString.Invariant($"{p.Key} {p.Value.Sum / p.Value.Times:0.00} ({p.Value.Most:0.0})") + (p.Value.Late > 0 ? $" late {p.Value.Late} of {p.Value.Times}" : ""))
                .Concat(_counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}"));
            string text = string.Join(", ", lines);
            _parts.Clear();
            _counts.Clear();
            return text;
        }
    }
}
