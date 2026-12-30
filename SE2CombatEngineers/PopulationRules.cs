namespace SE2CombatEngineers;

/// <summary>
/// How population centres are fed and grow. Prosperity is how much of what a centre needs it gets. People and
/// development come by themselves, faster the higher it is, and at 100 % development the centre becomes the
/// next bigger one.
/// </summary>
public static class PopulationRules
{
    /// <summary>Everything a centre can need, in this order everywhere. The names are those of GridRules.Needs.</summary>
    public static readonly IReadOnlyList<string> Resources = GridRules.Needs(1);
    public const int Electricity = 3;
    public const int City = 3, Last = 4;

    public static bool Needed(int stage, int resource) => GridRules.Needs(stage).Contains(Resources[resource]);

    /// <summary>What a centre takes at most: units per minute, electricity in kW. Nothing of what it doesn't need.</summary>
    public static double Wanted(int stage, int resource, RuleSettings rules) =>
        Needed(stage, resource) ? rules.CentreRates[resource] * Math.Pow(rules.CentreRateGrowth, stage) : 0;

    /// <summary>
    /// How much of the electricity they want the centres on one net draw, 0 to 1: what the others there leave. In steps,
    /// so that not every little change makes the game share it all out anew.
    /// </summary>
    /// <param name="could">What the net can give now, in kW. <paramref name="others"/>: what everything but the centres uses of it.</param>
    /// <param name="cut">0 to 1, from Cut.</param>
    public static double Share(double could, double others, double wanted, double cut) =>
        wanted <= 0 ? 0 : Math.Floor(Math.Clamp((could - others) / wanted, 0, 1) * Math.Clamp(cut, 0, 1) * ShareSteps + 1e-6) / ShareSteps;

    private const int ShareSteps = 50;

    /// <summary>Less when the net did not give what was drawn after all, and slowly back up when it does.</summary>
    public static double Cut(double cut, bool given) => given ? Math.Min(1, cut + 0.05) : Math.Max(0.05, cut * 0.7);

    /// <summary>Whether the player switched a resource off, so the centre takes nothing of it.</summary>
    public static bool Off(int switched, int resource) => (switched >> resource & 1) != 0;

    /// <summary>0 to 1. <paramref name="supplied"/>: how much of what it wants it gets, 0 to 1 for every resource.</summary>
    public static double Prosperity(int stage, IReadOnlyList<double> supplied) =>
        Enumerable.Range(0, Resources.Count).Where(r => Needed(stage, r)).Average(r => Math.Clamp(supplied[r], 0, 1));

    /// <summary>The same supplies with some more of everything, for trying things out.</summary>
    public static void Raise(double[] supplied, double by)
    {
        if (by > 0)
            for (int r = 0; r < supplied.Length; r++)
                supplied[r] = Math.Min(1, supplied[r] + by);
    }

    /// <summary>Development, 0 to 1, gained in a minute.</summary>
    public static double PerMinute(int stage, IReadOnlyList<double> supplied, RuleSettings rules) =>
        stage >= Last ? 0 : Between(1 / (double)rules.CentreMinutesAlone[stage], 1 / (double)rules.CentreMinutesFed[stage], Prosperity(stage, supplied));

    /// <summary>New people in a minute.</summary>
    public static double PeoplePerMinute(int stage, IReadOnlyList<double> supplied, RuleSettings rules) =>
        Between(rules.PeoplePerMinuteAlone[stage], rules.PeoplePerMinuteFed[stage], Prosperity(stage, supplied));

    private static double Between(double alone, double fed, double prosperity) => alone + (fed - alone) * prosperity;

    /// <summary>One step of growing. Above the last stage nothing grows.</summary>
    public static (int Stage, double Development) Grow(int stage, double development, IReadOnlyList<double> supplied, double minutes, RuleSettings rules)
    {
        if (stage >= Last)
            return (Last, 1);
        development += PerMinute(stage, supplied, rules) * minutes;
        return development < 1 ? (stage, development) : (stage + 1, stage + 1 == Last ? 1 : 0);
    }

    /// <summary>Why this centre can't be placed, or null.</summary>
    /// <param name="stage">Of the design, 0 for an outpost.</param>
    /// <param name="own">Stages of the centres the player has.</param>
    public static string? Locked(int stage, IReadOnlyCollection<int> own) =>
        stage > 0 ? $"A {GridRules.Centre(stage)} can't be placed, it grows from an outpost."
        : own.Where(s => s < City).DefaultIfEmpty(-1).Min() is >= 0 and var least ? $"Your {GridRules.Centre(least)} has to grow into a city before you can place another outpost."
        : null;

    /// <summary>Why people can't be sent to work or trained, or null.</summary>
    public static string? TooFew(int needed, double free) =>
        needed <= Math.Floor(free + 1e-6) ? null : $"This takes {needed} {(needed == 1 ? "person" : "people")}, and you have {Math.Max(0, Math.Floor(free + 1e-6)):0} free.";

    /// <summary>The lines at the top of the window.</summary>
    public static IEnumerable<string> Lines(int stage, double development, double people, IReadOnlyList<double> supplied, RuleSettings rules, double speed)
    {
        yield return $"Prosperity {Percent(Prosperity(stage, supplied))} %";
        yield return $"Population {Math.Floor(people + 1e-6):0} (+{Round(PeoplePerMinute(stage, supplied, rules) * speed)} per minute)";
        if (stage >= Last)
        {
            yield return "Development complete";
            yield break;
        }
        double left = (1 - development) / (PerMinute(stage, supplied, rules) * speed);
        yield return $"Development {Percent(development)} %, {GridRules.Centre(stage + 1)} in {(left < 1 ? "less than a minute" : $"about {Math.Ceiling(left):0} min")}";
    }

    /// <summary>What a worker or a building says about itself, for some of them.</summary>
    public static string? Story(string what) =>
        what == "Grinder" ? "I live to grind. Grind hard!"
        : what == "Miner" ? "I will make this place swiss cheese!"
        : what == "Rocket soldier" ? "I am actually the one making this place swiss cheese!"
        : what == "Medic" ? "This will only hurt a little. Probably."
        : what == "Militiaman" ? "Something went wrong if they called me."
        : what.EndsWith("manual mining station", StringComparison.OrdinalIgnoreCase) ? "Men at work. They go into land down under."
        : null;

    /// <summary>What living there is like, or null.</summary>
    public static string? Story(int stage, int beds) =>
        stage == 0 && beds > 0 ? $"{beds} space {(beds == 1 ? "engineer lives" : "engineers live")} here and for rest you have to ask your parents." : null;

    /// <summary>What it gets and what not, for the list in the window. Only what this stage needs.</summary>
    /// <param name="off">What the player switched off, one bit for each resource.</param>
    /// <param name="switches">Whether the lines have a switch.</param>
    public static IEnumerable<ReasonLine> Supply(int stage, IReadOnlyList<double> supplied, RuleSettings rules, int off = 0, bool switches = false)
    {
        for (int r = 0; r < Resources.Count; r++)
        {
            if (!Needed(stage, r))
                continue;
            double wants = Wanted(stage, r, rules);
            string name = char.ToUpperInvariant(Resources[r][0]) + Resources[r][1..], much = r == Electricity ? Power(wants) : $"{Round(wants)} per minute";
            yield return (Off(off, r) ? new ReasonLine(LineState.Info, name, 0, $"switched off, would use {much}") { Off = true }
                : supplied[r] >= 0.99 ? new ReasonLine(LineState.Counts, name, 0, $"{much}, fully supplied")
                : supplied[r] > 0.01 ? new ReasonLine(LineState.Info, name, 0, $"{Percent(supplied[r])} % of {much}")
                : new ReasonLine(LineState.Missing, name, 0, $"needs {much}")) with { Switch = switches ? r : null };
        }
    }

    /// <summary>Counted per minute in words, like everything else a centre takes.</summary>
    public static string Power(double kilowatts) => $"{Kilowatts(kilowatts)} per minute";

    public static string Kilowatts(double kilowatts) => $"{Round(kilowatts)} kW";

    private static string Round(double value) => FormattableString.Invariant($"{value:0.#}");
    // Never 100 before it is full.
    private static string Percent(double share) => FormattableString.Invariant($"{Math.Floor(Math.Clamp(share, 0, 1) * 100 + 1e-6):0}");
}
