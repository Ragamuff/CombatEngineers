namespace SE2CombatEngineers;

/// <summary>Something a building was told to make.</summary>
/// <param name="Left">Batches that are still to be started, or Endless.</param>
public sealed record MakeOrder(Guid Recipe, int Left);

/// <summary>What production buildings make and in which order. They take turns: after some of one thing comes the next.</summary>
public static class ProductionRules
{
    public const int Endless = -1;

    /// <summary>Seconds of work a machine gets at once, and it gets more when less than the second is left.</summary>
    public const double Stretch = 10, Short = 2.5;

    /// <summary>What one click orders: 1, with Shift 10, with Alt 100, with both 1000.</summary>
    public static int Pieces(bool shift, bool alt) => (shift ? 10 : 1) * (alt ? 100 : 1);

    /// <summary>So many pieces more. What is made all the time stays like that.</summary>
    /// <param name="each">Pieces that come out of one batch.</param>
    public static IReadOnlyList<MakeOrder> More(IReadOnlyList<MakeOrder> orders, Guid recipe, int pieces, int each)
    {
        int batches = (pieces + Math.Max(each, 1) - 1) / Math.Max(each, 1);
        return orders.Any(o => o.Recipe == recipe) ? orders.Select(o => o.Recipe == recipe && o.Left != Endless ? o with { Left = o.Left + batches } : o).ToArray()
            : orders.Append(new MakeOrder(recipe, batches)).ToArray();
    }

    /// <summary>All the time from now on, or not at all any more if it was being made.</summary>
    public static IReadOnlyList<MakeOrder> Switch(IReadOnlyList<MakeOrder> orders, Guid recipe) =>
        orders.Any(o => o.Recipe == recipe) ? orders.Where(o => o.Recipe != recipe).ToArray() : orders.Append(new MakeOrder(recipe, Endless)).ToArray();

    /// <summary>A machine has begun so many batches. The others are next.</summary>
    public static IReadOnlyList<MakeOrder> Started(IReadOnlyList<MakeOrder> orders, Guid recipe, int batches)
    {
        if (orders.FirstOrDefault(o => o.Recipe == recipe) is not { } order)
            return orders;
        var rest = orders.Where(o => o.Recipe != recipe);
        return (order.Left == Endless ? rest.Append(order) : order.Left > batches ? rest.Append(order with { Left = order.Left - batches }) : rest).ToArray();
    }

    /// <summary>How many batches a machine gets now.</summary>
    /// <param name="seconds">For one of them. <paramref name="possible"/>: there is material for so many.</param>
    public static int Next(MakeOrder order, double seconds, int possible) =>
        Math.Min(order.Left == Endless ? int.MaxValue : order.Left, Math.Min(possible, Math.Clamp((int)Math.Ceiling(Stretch / Math.Max(seconds, 0.1)), 1, 100)));

    /// <summary>For how many batches the material is enough.</summary>
    public static int Possible(IEnumerable<(double Need, double Have)> material) =>
        (int)Math.Min(1000, material.Where(m => m.Need > 0).Select(m => Math.Floor(m.Have / m.Need + 1e-6)).DefaultIfEmpty(1000).Min());

    /// <summary>The line below its name.</summary>
    public static string Title(MakeOrder? order, int each, double seconds) => order == null ? FormattableString.Invariant($"{(each > 1 ? $"{each} in " : "")}{seconds:0.#} s")
        : order.Left == Endless ? "All the time" : $"{Goods.Number((double)order.Left * each)} to go";
}
