namespace SE2CombatEngineers;

/// <summary>What the buttons below the window of a unit do.</summary>
public enum UnitAction { Stop, Patrol, TakeOff, Land, Lower, Higher, Inventory, Build, Grind, Rally, Production,
    /// <summary>Soldiers on foot: the next right click says which transport they get into. Transports: soldiers nearby come aboard.</summary>
    Embark,
    /// <summary>Everybody gets out of a transport.</summary>
    Disembark,
    /// <summary>Who carries goods: the next two right clicks say where they load and where they unload, over and over.</summary>
    HaulPatrol,
    /// <summary>Workers, transports and the commander: the next right click says which building they unload into.</summary>
    Haul,
    /// <summary>No button of its own: right click on Build.</summary>
    AutoBuild,
    /// <summary>Welders and the commander: the next right click says what to repair.</summary>
    Repair,
    /// <summary>No button of its own: right click on Repair. Whether they go to what is damaged by themselves.</summary>
    AutoRepair,
    /// <summary>Miners and the commander: the next right click says where to dig.</summary>
    Dig,
    /// <summary>Crafts: upright again, on free ground some way off.</summary>
    Flip,
    /// <summary>No button of its own: right click on Unload. Whether they bring what they ground off, dug up or picked up to a storage by themselves.</summary>
    AutoHaul,
    /// <summary>Workers and the commander: the next right click says which building they take goods from, or where they pick them up off the ground.</summary>
    Take,
    /// <summary>Medics: the next right click says whom to heal.</summary>
    Heal,
    /// <summary>No button of its own: right click on Heal. Whether they go to wounded people by themselves.</summary>
    AutoHeal }

/// <summary>How a craft that flies keeps to the air. The one button goes Autoland, Land, Hover, Autoland...</summary>
public enum FlightMode
{
    /// <summary>Lands where it was sent and when it has nothing to do; its thrusters stay on.</summary>
    Autoland,
    /// <summary>Stays up in the air, also where it was sent.</summary>
    Hover,
    /// <summary>Down with its thrusters off: it drives on its wheels if it has any, else it stays there.</summary>
    Land,
}

/// <summary>The buttons for the selected units, right below their window. Drawing and clicks both use this, like BarLayout.</summary>
public static class UnitButtons
{
    public const double Width = 340, High = 32, Gap = 6, Padding = 12;
    private const int PerLine = 2;

    /// <summary>The heights one can choose, in metres above the ground.</summary>
    public static readonly double[] Heights = { 10, 25, 50, 100, 200, 400, 800, 1500, 3000 };

    /// <summary>Above the last height: out of the atmosphere and the planet's reach, into space.</summary>
    public const double Space = double.PositiveInfinity;

    /// <summary>The next of the heights above or below this one; the last one stays. <paramref name="space"/>: it can fly in space (hydrogen or ion thrusters), so above the last height comes Space.</summary>
    public static double Step(double height, bool up, bool space = false) =>
        double.IsInfinity(height) ? (up ? Space : Heights[^1])
        : up ? (space && height >= Heights[^1] - 1 ? Space : Heights.Where(h => h > height + 1).DefaultIfEmpty(Heights[^1]).First())
        : Heights.Where(h => h < height - 1).DefaultIfEmpty(Heights[0]).Last();

    /// <param name="flies">At least one of them has thrusters, <paramref name="carries"/>: has seats for passengers.</param>
    /// <param name="patrols">They are on patrol, or the next right click sends them on one.</param>
    /// <param name="welds">At least one of them has a welder, <paramref name="grinds"/>: a grinder.</param>
    /// <param name="picks">The next right click says what to grind down.</param>
    /// <param name="alone">Whether they go to building sites without being told, null when none of them does that anyway.</param>
    /// <param name="bags">At least one of them carries goods in a bag or in containers. <paramref name="hauls"/>: they unload by themselves. <paramref name="stores"/>, <paramref name="takes"/>: the next right click says where they unload, or load.</param>
    /// <param name="mends">They repair something, or the next right click says what. <paramref name="cares"/>: they go to what is damaged by themselves.</param>
    /// <summary>What the flight button switches to next.</summary>
    public static FlightMode Next(FlightMode now) => now switch { FlightMode.Autoland => FlightMode.Land, FlightMode.Land => FlightMode.Hover, _ => FlightMode.Autoland };

    /// <param name="walks">At least one of them is a soldier on foot, <paramref name="rides"/>: sits in a transport.</param>
    /// <param name="embarks">The next right click says what they get into. <paramref name="circles"/>: they load and unload over and over, or the next right clicks say where.</param>
    /// <param name="digs">At least one of them digs, <paramref name="mines"/>: they do now, or the next right click says where.</param>
    /// <param name="flips">At least one of them is a craft, <paramref name="tipped"/>: and has tipped over.</param>
    /// <param name="medics">At least one of them is a medic, <paramref name="treats"/>: they heal somebody, or the next right click says whom. <paramref name="heals"/>: they go to the wounded by themselves.</param>
    /// <param name="flight">How those that fly keep to the air now: the flight button says so, and is lit unless it is Autoland.</param>
    public static IReadOnlyList<(UnitAction Action, string Text, bool On)> Of(bool flies, bool carries, bool patrols, bool welds = false, bool grinds = false, bool builds = false, bool picks = false, bool? alone = null, bool hauls = false,
        bool stores = false, bool takes = false, FlightMode flight = FlightMode.Autoland, bool mends = false, bool cares = false, bool bags = false,
        bool walks = false, bool rides = false, bool embarks = false, bool circles = false, bool digs = false, bool mines = false, bool flips = false, bool tipped = false,
        bool medics = false, bool treats = false, bool heals = false)
    {
        var list = new List<(UnitAction, string, bool)>();
        var tools = new List<(UnitAction, string, bool)>();
        if (flies)
            list.AddRange(new[] { (UnitAction.Land, flight.ToString(), flight != FlightMode.Autoland), (UnitAction.Lower, "Fly lower", false), (UnitAction.Higher, "Fly higher", false) });
        if (carries || walks)
            list.Add((UnitAction.Embark, "Embark", embarks));
        if (carries || rides)
            list.Add((UnitAction.Disembark, "Disembark", false));
        if (medics)
            list.Add((UnitAction.Heal, heals ? "Heal (auto: on)" : "Heal (auto: off)", treats));
        if (welds)
        {
            tools.Add((UnitAction.Build, alone switch { true => "Build (auto: on)", false => "Build (auto: off)", _ => "Build" }, builds));
            tools.Add((UnitAction.Repair, cares ? "Repair (auto: on)" : "Repair (auto: off)", mends));
        }
        if (grinds)
            tools.Add((UnitAction.Grind, "Grind down", picks));
        if (digs)
            tools.Add((UnitAction.Dig, "Dig", mines));
        if (grinds || digs || bags)
        {
            // Unload and Load are next to each other in the second line, the same for everybody.
            list.InsertRange(0, tools.Append((UnitAction.HaulPatrol, "Haul patrol", circles)));
            list.InsertRange(0, new[] { (UnitAction.Haul, hauls ? "Unload (auto: on)" : "Unload (auto: off)", stores), (UnitAction.Take, "Load", takes) });
        }
        else
            list.AddRange(tools);
        if (flips)
            list.Add((UnitAction.Flip, "Flip", tipped));
        list.InsertRange(0, new[] { (UnitAction.Stop, "Stop", false), (UnitAction.Patrol, "Patrol", patrols) });
        return list;
    }

    /// <summary>What a right click on a button switches, or null for those where it does nothing.</summary>
    public static UnitAction? RightClick(UnitAction button) => button switch
    {
        UnitAction.Build => UnitAction.AutoBuild, UnitAction.Repair => UnitAction.AutoRepair, UnitAction.Haul => UnitAction.AutoHaul, UnitAction.Heal => UnitAction.AutoHeal, _ => null,
    };

    /// <summary>The buttons for a building.</summary>
    /// <param name="trains">New units come out of it. <paramref name="makes"/>: it has machines that make goods.</param>
    /// <param name="picks">The next right click sets its rally point. <paramref name="open"/>: the bar shows what it can make.</param>
    public static IReadOnlyList<(UnitAction Action, string Text, bool On)> OfBuilding(bool trains, bool makes, bool picks, bool open)
    {
        var list = new List<(UnitAction, string, bool)>();
        if (makes)
            list.Add((UnitAction.Production, "Production", open));
        if (trains)
            list.Add((UnitAction.Rally, "Rally point", picks));
        return list;
    }

    /// <summary>The panel they stand on and a box for each.</summary>
    /// <param name="window">Where the window of the selected unit is.</param>
    public static (Box Panel, IReadOnlyList<Box> Buttons) Layout(Box window, int count)
    {
        int lines = (count + PerLine - 1) / PerLine;
        var panel = new Box(window.X + window.Width - Width, window.Y + window.Height, Width, lines * (High + Gap) - Gap + Padding);
        double each = (Width - 2 * Padding - (PerLine - 1) * Gap) / PerLine;
        return (panel, Enumerable.Range(0, count).Select(i => new Box(panel.X + Padding + i % PerLine * (each + Gap), panel.Y + i / PerLine * (High + Gap), each, High)).ToArray());
    }
}
