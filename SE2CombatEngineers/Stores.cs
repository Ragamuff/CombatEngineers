namespace SE2CombatEngineers;

/// <summary>What a side can build with first, then where else its goods are. In the order of the columns.</summary>
public enum StoreKind { Stock, Base, Apart, Units, Machines }

/// <summary>Sorts of goods, in the order they are listed.</summary>
public enum GoodSort { Material, Ore, Other }

/// <summary>What is in one place. Apart: a building no conveyor joins to the main base. Machines: being worked on or waiting in a machine, whatever the building.</summary>
public sealed record Store(string Name, StoreKind Kind, IReadOnlyList<(string Item, GoodSort Sort, double Amount)> Items);

/// <summary>A table for the window below the top line. A row without cells is a heading.</summary>
public sealed record InfoTable(IReadOnlyList<string> Columns, IReadOnlyList<(string Name, IReadOnlyList<string> Cells)> Rows)
{
    /// <summary>The same text as long as nothing changed.</summary>
    public string Key => string.Join("|", Columns) + string.Join(";", Rows.Select(r => $"{r.Name}:{string.Join(",", r.Cells)}"));
}

/// <summary>Lists everything a side has, kind by kind and place by place. Pure logic.</summary>
public static class Stores
{
    private static readonly string[] Names = { "Start stock", "Main base", "Not connected", "Units", "In machines" };
    private static readonly string[] Sorts = { "BUILDING MATERIALS", "ORES AND LIQUIDS", "OTHER THINGS" };

    /// <summary>One row for every thing, the most of it first, and a column for every sort of place that holds anything.</summary>
    /// <param name="most">So many things at most; the rest is counted.</param>
    public static InfoTable Table(IReadOnlyList<Store> all, int most = 34)
    {
        var kinds = Enum.GetValues<StoreKind>().Where(k => all.Any(s => s.Kind == k && s.Items.Any(i => i.Amount > 0))).ToList();
        var goods = all.SelectMany(s => s.Items.Where(i => i.Amount > 0).Select(i => (s.Kind, i.Item, i.Sort, i.Amount))).GroupBy(g => (g.Sort, g.Item))
            .OrderBy(g => g.Key.Sort).ThenByDescending(g => g.Sum(i => i.Amount)).ThenBy(g => g.Key.Item, StringComparer.Ordinal).ToList();
        var rows = new List<(string, IReadOnlyList<string>)>();
        GoodSort? last = null;
        foreach (var good in goods.Take(goods.Count <= most ? most : most - 1))
        {
            if (last != good.Key.Sort)
                rows.Add((Sorts[(int)(last = good.Key.Sort).Value], Array.Empty<string>()));
            rows.Add((good.Key.Item, kinds.Select(k => good.Where(i => i.Kind == k).Sum(i => i.Amount) is > 0 and var some ? Goods.Number(some) : "-").Append(Goods.Number(good.Sum(i => i.Amount))).ToArray()));
        }
        if (goods.Count > most)
            rows.Add(($"and {goods.Count - most + 1} more kinds", Array.Empty<string>()));
        return new InfoTable(kinds.Select(k => Names[(int)k]).Append("Total").ToArray(), rows);
    }

    /// <summary>One line for each place that is not part of the main base, buildings before units: what is there, the most of it first.</summary>
    public static IReadOnlyList<string> Places(IReadOnlyList<Store> all, int most = 12)
    {
        var apart = all.Where(s => s.Kind is StoreKind.Apart or StoreKind.Units).OrderBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.Ordinal).Select(s =>
        {
            var inside = s.Items.Where(i => i.Amount > 0).OrderByDescending(i => i.Amount).Select(i => $"{Goods.Number(i.Amount)} {i.Item}").ToList();
            string what = inside.Count == 0 ? "empty" : string.Join(", ", inside.Take(5)) + (inside.Count > 5 ? $" and {inside.Count - 5} more" : "");
            return $"{s.Name} ({(s.Kind == StoreKind.Apart ? "not connected" : "unit")}): {what}";
        }).ToList();
        return apart.Count <= most ? apart : apart.Take(most - 1).Append($"and {apart.Count - most + 1} more places").ToArray();
    }
}
