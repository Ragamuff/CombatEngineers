namespace SE2CombatEngineers;

/// <summary>A building the computer opponent wants.</summary>
/// <param name="Kind">How the title of its category ends.</param>
/// <param name="Ore">For a mining station: the patch it stands on.</param>
public readonly record struct Wish(string Kind, string? Ore = null);

/// <summary>So many soldiers of every kind.</summary>
public readonly record struct Troop(int Militia, int Rifles, int Rockets)
{
    public int Count => Militia + Rifles + Rockets;

    /// <summary>The same mixture, bigger or smaller, but no more than so many.</summary>
    public Troop Times(double factor, int most)
    {
        if (Count == 0)
            return this;
        factor = Math.Min(factor, (double)most / Count);
        return new((int)Math.Round(Militia * factor), (int)Math.Round(Rifles * factor), (int)Math.Round(Rockets * factor));
    }
}

/// <summary>What the computer opponent does next. It has the prices, building times, people and ore of the player. Pure logic.</summary>
public static class OpponentRules
{
    public const string Outpost = "Outpost", Station = "Manual mining station", Barracks = "Barracks", Smelter = "Smelter", Boiler = "Boiler house", Power = "Steam power plant", Assembler = "Assembler", Research = "Research";

    /// <summary>Its base, in the order it is built. What gets destroyed is built again.</summary>
    public static readonly IReadOnlyList<Wish> Base = new Wish[]
    {
        new(Outpost), new(Station, "Iron"), new(Barracks), new(Station, "Water"), new(Station, "Coal"), new(Smelter), new(Boiler), new(Power),
        new(Station, "Nickel"), new(Assembler), new(Station, "Silicon"), new(Station, "Copper"), new(Research), new(Barracks), new(Barracks),
    };

    /// <summary>It never has more soldiers than this, for the sake of the game's speed.</summary>
    public const int MostSoldiers = 80;
    /// <summary>With pistols, they stay at the base when the others attack.</summary>
    public const int Guards = 4;

    public static bool Is(string title, string kind) => title.EndsWith(kind, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first thing on the list that is not there, or null. A lost outpost is not built again: that is how one beats it.</summary>
    /// <param name="titles">Its buildings, <paramref name="mined"/>: patches with a station.</param>
    /// <param name="designed">Whether there is a design of a kind. It goes on without a research building until there is one.</param>
    public static Wish? Next(IReadOnlyList<string> titles, IReadOnlyCollection<string> mined, bool founded, Func<string, bool>? designed = null)
    {
        var left = titles.ToList();
        foreach (var wish in Base)
        {
            if (wish.Kind == Research && designed?.Invoke(wish.Kind) == false)
                continue;
            if (wish.Ore != null)
            {
                if (!mined.Contains(wish.Ore))
                    return wish;
                continue;
            }
            int i = left.FindIndex(t => Is(t, wish.Kind));
            if (i >= 0)
                left.RemoveAt(i);
            else if (wish.Kind != Outpost || !founded)
                return wish;
        }
        return null;
    }

    /// <summary>How well its outpost is supplied: with what its stations and its power plant bring, as if everything was connected.</summary>
    public static double[] Supplied(IReadOnlyCollection<string> mined, bool power) =>
        PopulationRules.Resources.Select((r, i) => i == PopulationRules.Electricity ? power : mined.Any(m => r.Contains(m, StringComparison.OrdinalIgnoreCase))).Select(has => has ? 1.0 : 0).ToArray();

    /// <summary>Minutes until it attacks for the first time at the earliest.</summary>
    /// <param name="flies">It comes from the other planet, <paramref name="pause"/>: the factor of the difficulty.</param>
    public static double FirstMinutes(RuleSettings rules, bool flies, double pause) =>
        flies ? Math.Max(rules.FarNotBeforeMinutes, rules.FarFirstMinutes * pause) : rules.OpponentFirstMinutes * pause;

    /// <summary>Soldiers in an attack, counted from 0: 6 in the first, two more every time, from the tenth on four more.</summary>
    public static int WaveSize(int wave) => Math.Min(MostSoldiers - 10, 2 * (3 + Math.Clamp(wave, 0, MostSoldiers) + Math.Clamp(wave - 8, 0, MostSoldiers)));

    /// <summary>
    /// Who attacks: three times only militia, three times half of them riflemen, three times a third each of militia,
    /// riflemen and rocket soldiers, and from then on two riflemen for every rocket soldier.
    /// </summary>
    /// <param name="outpost">It can train militia, <paramref name="barracks"/>: the others. Who can't be trained is replaced by those who can.</param>
    /// <param name="rifles">Researched, like <paramref name="launchers"/>.</param>
    public static Troop Wave(int wave, bool outpost = true, bool barracks = true, bool rifles = true, bool launchers = true)
    {
        barracks &= rifles; // they train nobody else before that
        int all = WaveSize(wave), rockets = wave < 6 || !launchers ? 0 : all / 3, militia = wave < 3 ? all : wave < 6 ? all / 2 : wave < 9 ? all / 3 : 0;
        return !outpost && !barracks ? default : !barracks ? new Troop(all, 0, 0) : !outpost ? new Troop(0, all - rockets, rockets) : new Troop(militia, all - militia - rockets, rockets);
    }

    /// <summary>Who still has to come from home, when those who are left of earlier attacks join in.</summary>
    public static Troop Rest(Troop wave, Troop away) =>
        new(Math.Max(0, wave.Militia - away.Militia), Math.Max(0, wave.Rifles - away.Rifles), Math.Max(0, wave.Rockets - away.Rockets));

    /// <summary>So many kinds of buildings are in question for an attack.</summary>
    public const int Choices = 5;

    /// <summary>Which building to attack: the nearest one of each kind, of the nearest kinds, but not the same kind twice in a row.</summary>
    /// <param name="last">The kind attacked last, <paramref name="dice"/>: 0 to 1.</param>
    /// <returns>Its place in the list, or -1 when there is none.</returns>
    public static int Target(IReadOnlyList<(string Kind, double Away)> buildings, string? last, double dice)
    {
        var near = Enumerable.Range(0, buildings.Count).GroupBy(i => buildings[i].Kind).Select(g => g.MinBy(i => buildings[i].Away)).OrderBy(i => buildings[i].Away).Take(Choices).ToList();
        if (near.Count > 1)
            near.RemoveAll(i => buildings[i].Kind == last);
        return near.Count == 0 ? -1 : near[Math.Clamp((int)(dice * near.Count), 0, near.Count - 1)];
    }

    /// <summary>Whom to train next for an attack: a kind there are too few of, the one with the most to go first. Null when all are there.</summary>
    /// <param name="have">Those at home. The guards are kept beside those who attack.</param>
    public static int? Lacks(Troop wave, Troop have, bool outpost)
    {
        int[] missing = { wave.Militia + (outpost ? Guards : 0) - have.Militia, wave.Rifles - have.Rifles, wave.Rockets - have.Rockets };
        int most = Array.IndexOf(missing, missing.Max());
        return missing[most] > 0 ? most : null;
    }
}
