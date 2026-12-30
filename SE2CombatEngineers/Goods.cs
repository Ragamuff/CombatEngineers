namespace SE2CombatEngineers;

/// <summary>So much of something in a container.</summary>
/// <param name="Id">Which item it is, if somebody can carry it away.</param>
public readonly record struct Good(string Name, double Amount, Guid Id = default);

/// <summary>What is in the containers of something, for the window on the right and the editor.</summary>
/// <param name="Full">How full its containers are, 0 to 1, or null when it has none.</param>
/// <param name="Name">What the list is called.</param>
public sealed record Goods(IReadOnlyList<Good> Items, double? Full, string Name = "Inventory")
{
    public const int MostColumns = 4;

    /// <summary>The same thing from several containers in one line, the most of it first.</summary>
    public static Goods Of(IEnumerable<Good> items, double held, double room, string name = "Inventory") =>
        new(items.Where(i => i.Amount > 0).GroupBy(i => i.Name).Select(g => new Good(g.Key, g.Sum(i => i.Amount), g.First().Id)).OrderByDescending(i => i.Amount).ThenBy(i => i.Name, StringComparer.Ordinal).ToArray(),
            room > 0 ? Math.Clamp(held / room, 0, 1) : null, name);

    /// <summary>Cargo, liquids and gases each on their own, as each has its own containers. Those the building has neither room for nor any of are left out; with none of them one list says so.</summary>
    public static IReadOnlyList<Goods> Apart(params Goods[] lists) => lists.Where(g => g.Full != null || g.Items.Count > 0).ToArray() is { Length: > 0 } some ? some : new[] { new Goods(Array.Empty<Good>(), null) };

    public string Heading => Full is { } full ? $"{Name}, {Percent(full)} full" : Name;

    /// <summary>In how many columns all of these lists fit, one below the other, with so many lines of room.</summary>
    public static int Columns(IEnumerable<int> lists, int room)
    {
        var all = lists.ToArray();
        int columns = 1;
        while (columns < MostColumns && all.Sum(n => (n + columns - 1) / columns) > room)
            columns++;
        return columns;
    }

    /// <summary>Name and amount of everything.</summary>
    public IReadOnlyList<(string Name, string Amount)> Lines()
    {
        if (Items.Count == 0)
            return new[] { (Full == null ? "Nothing here can hold anything" : "Empty", "") };
        return Items.Select(i => (i.Name, Number(i.Amount))).ToArray();
    }

    // 1 234 567, or 12.5 when there is little of it.
    public static string Number(double amount) => amount < 100 ? FormattableString.Invariant($"{amount:0.#}")
        : amount.ToString("#,0", new System.Globalization.NumberFormatInfo { NumberGroupSeparator = " " });

    // Never 0 with something in it, never 100 before it is full.
    private static string Percent(double full) => full is > 0 and < 0.01 ? "under 1 %" : FormattableString.Invariant($"{Math.Floor(full * 100 + 1e-6):0} %");
}

/// <summary>Electricity of one grid in kW: made and what could be, used and what it would take.</summary>
/// <param name="Battery">What its batteries give, below 0 while they charge. Not in the other numbers.</param>
public readonly record struct GridPower(double Made, double Most, double Used, double Wanted, double Battery, bool HasBattery)
{
    /// <summary>How many batteries, what is in them and what fits in, in kJ.</summary>
    public int Banks { get; init; }
    public double Stored { get; init; }
    public double Room { get; init; }

    /// <summary>What the batteries of all buildings do.</summary>
    public IReadOnlyList<string> BankLines()
    {
        if (Banks == 0)
            return new[] { "You have no battery yet", "A battery bank keeps electricity for the night" };
        double full = Room > 0 ? Math.Clamp(Stored / Room, 0, 1) : 0;
        var lines = new List<string> { $"{Banks} {(Banks == 1 ? "battery" : "batteries")}, {Math.Floor(full * 100 + 1e-6):0} % full" };
        if (Battery > Little)
            lines.Add($"They give {PopulationRules.Power(Battery)}: empty in about {Time(Stored / Battery)}");
        else if (Battery < -Little)
            lines.Add($"They charge with {PopulationRules.Power(-Battery)}: full in about {Time((Room - Stored) / -Battery)}");
        else
            lines.Add(full >= 0.995 ? "Full, they wait until they are needed" : full <= 0.005 ? "Empty" : "They neither charge nor give anything now");
        return lines;
    }

    private static string Time(double seconds) => seconds < 90 ? $"{Math.Max(1, Math.Round(seconds)):0} s" : seconds < 5400 ? $"{seconds / 60:0} min" : FormattableString.Invariant($"{seconds / 3600:0.#} h");

    private const double Little = 0.05;

    /// <param name="always">Say so too when there is none at all.</param>
    public IReadOnlyList<string> Lines(bool always)
    {
        var lines = new List<string>();
        if (Most > Little)
            lines.Add($"Produces {PopulationRules.Power(Made)}" + (Most > Made * 1.02 + Little ? $", could be {PopulationRules.Kilowatts(Most)}" : ""));
        if (Math.Max(Used, Wanted) > Little)
            lines.Add($"Draws {PopulationRules.Power(Used)}" + (Wanted > Used * 1.02 + Little ? $", needs {PopulationRules.Kilowatts(Wanted)}" : ""));
        if (Math.Abs(Battery) > Little)
            lines.Add(Battery > 0 ? $"Batteries give {PopulationRules.Power(Battery)}" : $"Batteries charge with {PopulationRules.Power(-Battery)}");
        if (lines.Count == 0 && always)
            lines.Add("Produces and draws no power");
        return lines;
    }
}
