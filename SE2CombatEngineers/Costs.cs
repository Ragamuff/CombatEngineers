namespace SE2CombatEngineers;

/// <summary>What buildings cost: pieces of every kind of thing, by the id of its item in the game.</summary>
public static class Costs
{
    public static readonly IReadOnlyDictionary<Guid, int> Nothing = new Dictionary<Guid, int>();

    /// <summary>The game's gases. They are paid like parts, in litres, but lie in tanks and not in containers.</summary>
    public static readonly Guid Oxygen = new("d129d38e-116d-4424-a1a8-bbb298ac9dba"), Hydrogen = new("a0e12811-7f81-4735-aef4-b74ef0c2d395");
    public static bool IsGas(Guid id) => id == Oxygen || id == Hydrogen;

    /// <summary>The game's wire: cables are made of it, a piece for every metre.</summary>
    public static readonly Guid Wire = new("e1f56096-b043-4f8e-aca0-40423c54b603");
    /// <summary>How much of it everybody has at the start, for the first cables.</summary>
    public const int StartWire = 300;
    public static IReadOnlyDictionary<Guid, int> OfCable(double metres) => new Dictionary<Guid, int> { [Wire] = Math.Max(1, (int)Math.Ceiling(metres - 1e-6)) };

    /// <summary>What everybody can put up with what is there at the start, one line for each kind of building and how many of it.</summary>
    public static readonly IReadOnlyList<(string Kind, int Count)> StartSet = new[]
    {
        ("manual mining station", 6), ("boiler house", 1), ("steam power plant", 1), ("smelter", 1), ("high furnace", 1), ("assembler", 1), ("barracks", 1), ("research", 1), ("power pole", 4),
    };

    /// <summary>So many times as much of everything, whole pieces, never less than one of what it takes.</summary>
    public static IReadOnlyDictionary<Guid, int> Times(IReadOnlyDictionary<Guid, int> cost, double share) =>
        share <= 0 ? Nothing : cost.Where(c => c.Value > 0).ToDictionary(c => c.Key, c => (int)Math.Min(int.MaxValue, Math.Ceiling(c.Value * share - 1e-6)));

    public static IReadOnlyDictionary<Guid, int> Sum(IEnumerable<IReadOnlyDictionary<Guid, int>> all) =>
        all.SelectMany(a => a).GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.Sum(a => a.Value));

    /// <summary>Whole pieces to pay for some work, with what was left to pay of the work before.</summary>
    /// <returns>What to pay now, and what is less than a piece and has to wait.</returns>
    public static (IReadOnlyDictionary<Guid, int> Due, IReadOnlyDictionary<Guid, double> Left) Due(IReadOnlyDictionary<Guid, double> rest, IEnumerable<(Guid Id, double Amount)> parts, double share)
    {
        var all = rest.ToDictionary(r => r.Key, r => r.Value);
        foreach (var (id, amount) in parts)
            all[id] = all.GetValueOrDefault(id) + Math.Max(0, amount * share);
        var due = all.ToDictionary(a => a.Key, a => (int)Math.Floor(a.Value + 1e-6));
        return (due.Where(d => d.Value > 0).ToDictionary(d => d.Key, d => d.Value), all.ToDictionary(a => a.Key, a => Math.Max(0, a.Value - due[a.Key])));
    }

    /// <summary>What is left, below 0 where more was taken than there was. Nothing is kept of what is used up.</summary>
    public static IReadOnlyDictionary<Guid, int> Less(IReadOnlyDictionary<Guid, int> have, IReadOnlyDictionary<Guid, int> cost) =>
        Sum(new[] { have, cost.ToDictionary(c => c.Key, c => -c.Value) }).Where(c => c.Value != 0).ToDictionary(c => c.Key, c => c.Value);

    /// <summary>What there is too little of, and how much of it.</summary>
    public static IReadOnlyDictionary<Guid, int> Missing(IReadOnlyDictionary<Guid, int> cost, IReadOnlyDictionary<Guid, int> have) =>
        cost.Select(c => (c.Key, Short: c.Value - Math.Max(0, have.GetValueOrDefault(c.Key)))).Where(c => c.Short > 0).ToDictionary(c => c.Key, c => c.Short);

    /// <summary>The cheapest building of every kind of the start set, as often as it says. Kinds nobody has designed are left out.</summary>
    /// <param name="designs">Titles of the finished buildings one can place, and their costs.</param>
    /// <param name="weigh">Pieces of a thing in kg.</param>
    public static IReadOnlyDictionary<Guid, int> Start(IReadOnlyList<(string Title, IReadOnlyDictionary<Guid, int> Cost)> designs, Func<Guid, double> weigh) =>
        Sum(StartSet.Select(k => (k.Count, Cheapest: designs.Where(d => d.Title.EndsWith(k.Kind, StringComparison.OrdinalIgnoreCase)).Select(d => d.Cost).MinBy(c => Kilos(c, weigh))))
            .Where(k => k.Cheapest != null).Select(k => Times(k.Cheapest!, k.Count)));

    public static double Kilos(IReadOnlyDictionary<Guid, int> goods, Func<Guid, double> weigh) => goods.Sum(g => g.Value * weigh(g.Key));

    /// <summary>"33 t", or "850 kg".</summary>
    public static string Weight(double kilos) => kilos < 1000 ? FormattableString.Invariant($"{kilos:0} kg") : $"{Goods.Number(Math.Round(kilos / 1000, kilos < 10_000 ? 1 : 0))} t";

    /// <summary>"412 steel plates" and so on, the most of it first.</summary>
    public static IReadOnlyList<string> Parts(IReadOnlyDictionary<Guid, int> goods, Func<Guid, string> name, int most = int.MaxValue)
    {
        var all = goods.Where(g => g.Value != 0).OrderByDescending(g => g.Value).ThenBy(g => name(g.Key), StringComparer.Ordinal).Select(g => $"{Goods.Number(g.Value)} {name(g.Key)}").ToList();
        return all.Count <= most ? all : all.Take(most - 1).Append($"{all.Count - most + 1} more kinds").ToArray();
    }

    /// <summary>The same as lines that are not too wide for a window.</summary>
    public static IEnumerable<string> Lines(string before, IReadOnlyList<string> parts, int each = 4) =>
        parts.Chunk(each).Select((some, i) => (i == 0 ? before : "") + string.Join(", ", some) + ((i + 1) * each < parts.Count ? "," : ""));
}
