namespace SE2CombatEngineers;

/// <summary>How a boiler and a steam generator work, in units (kg) per second.</summary>
public static class SteamRules
{
    /// <summary>One boiler at full fire feeds two steam generators at full load.</summary>
    public const double BoilerSteam = 20, SteamPerCoal = 40;
    /// <summary>What a boiler or engine keeps in store, and how much it fetches at a time.</summary>
    public const double CoalStore = 100, WaterStore = 400, SteamStore = 200;

    /// <summary>What a boiler does in this time with what it has: it uses that much coal and water and makes as much steam as water.</summary>
    public static (double Coal, double Water) Boil(double coal, double water, double steam, double seconds)
    {
        double made = Math.Min(Math.Min(water, coal * SteamPerCoal), Math.Min(BoilerSteam * seconds, SteamStore - steam));
        return made <= 0 ? (0, 0) : (made / SteamPerCoal, made);
    }

    /// <summary>What the two reactors make at most, in kW, the small one a quarter of the game's. It burns uranium ore, the big one enriched uranium.</summary>
    public const double ReactorPower = 5_000, BigReactorPower = 160_000;
    /// <summary>What they keep of it, a minute or more at full load, and of water for so many seconds.</summary>
    public const double UraniumStore = 100, EnrichedStore = 5, ReactorSeconds = 20;

    /// <summary>The water a reactor uses in a second for this many kW: one unit for every MW, half of what a steam power plant takes.</summary>
    public static double CoolingWater(double kw) => kw / 1000;

    /// <summary>Of the steam an engine burns, only this much comes back as water; the rest goes up the chimney.</summary>
    public const double WaterBack = 0.1;

    /// <summary>The water that comes out of the steam an engine burned since the last look.</summary>
    public static double Returned(double steamBefore, double steamNow) => Math.Max(0, steamBefore - steamNow) * WaterBack;
}
