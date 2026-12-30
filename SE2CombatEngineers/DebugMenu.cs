namespace SE2CombatEngineers;

/// <summary>Switches for trying things out. They go back to off with every start of the game.</summary>
public static class DebugMenu
{
    private static volatile bool _open, _switchKind, _unlockAll, _god, _delete, _fast, _details, _renegades, _free, _sleeps, _seeAll, _attacks;
    private static volatile int _more; // quarters

    public static bool Open { get => _open; set => _open = value; }
    /// <summary>Building and unit can be switched in the command view.</summary>
    public static bool SwitchKind => _switchKind;
    /// <summary>Also what only comes later in the game can be built.</summary>
    public static bool UnlockAll => _unlockAll;
    /// <summary>The commander can't be hurt.</summary>
    public static bool God => _god;

    /// <summary>A key removes the selected grid.</summary>
    public static bool DeleteGrids => _delete;
    /// <summary>Population centres grow in a minute.</summary>
    public static bool FastGrowth => _fast;

    /// <summary>The window of the command view also lists the blocks of a grid, as the editor does.</summary>
    public static bool Details => _details;

    /// <summary>Added to the prosperity of every population centre, 0 to 1.</summary>
    public static double Prosperity => _more * 0.25;

    /// <summary>The player builds and commands for the renegades: their blueprints, and everything placed or trained is hostile.</summary>
    public static bool Renegades => _renegades;

    /// <summary>Buildings cost no parts.</summary>
    public static bool Free => _free;

    /// <summary>The sides the computer plays do nothing.</summary>
    public static bool OpponentSleeps => _sleeps;

    /// <summary>Enemies are shown wherever they are.</summary>
    public static bool SeeAll => _seeAll;

    /// <summary>Messages say who attacks, where, and when they land.</summary>
    public static bool TellsAttacks => _attacks;

    /// <summary>The same text as long as nothing was switched.</summary>
    public static string Key => $"{_switchKind}{_unlockAll}{_god}{_delete}{_fast}{_details}{_more}{_renegades}{_free}{_sleeps}{_seeAll}{_attacks}";

    public const double Width = 380, Padding = 14, Heading = 30, RowHeight = 34, Gap = 6;

    public static IReadOnlyList<SideRow> Rows => new[]
    {
        new SideRow("Switch building / unit", On: _switchKind), new SideRow("Unlock all buildings/units, also unfinished", On: _unlockAll), new SideRow("God mode", On: _god),
        new SideRow("Delete removes a grid, Backspace takes back", On: _delete), new SideRow("Population centres grow 60 times faster", On: _fast),
        new SideRow("Show the blocks of a grid in its window", On: _details),
        new SideRow(_more == 0 ? "Raise prosperity" : $"Raise prosperity: +{_more * 25} %", On: _more > 0),
        new SideRow(_renegades ? "Switch side: you play the main enemy" : "Switch side to the main enemy", On: _renegades), new SideRow("Buildings cost nothing", On: _free),
        new SideRow("The computer sides sleep", On: _sleeps), new SideRow("Show enemies nobody sees", On: _seeAll),
        new SideRow("Messages about attacks", On: _attacks),
    };

    /// <summary>Where it is on screen: the panel, and a box for every switch.</summary>
    public static (Box Panel, IReadOnlyList<Box> Rows) Layout(double screenWidth, double screenHeight)
    {
        double height = 2 * Padding + Heading + Rows.Count * (RowHeight + Gap) - Gap;
        var panel = new Box((screenWidth - Width) / 2, (screenHeight - height) / 2 - 80, Width, height);
        return (panel, Enumerable.Range(0, Rows.Count).Select(i => new Box(panel.X + Padding, panel.Y + Padding + Heading + i * (RowHeight + Gap), Width - 2 * Padding, RowHeight)).ToArray());
    }

    public static void Switch(int row)
    {
        if (row == 0) _switchKind = !_switchKind;
        else if (row == 1) _unlockAll = !_unlockAll;
        else if (row == 2) _god = !_god;
        else if (row == 3) _delete = !_delete;
        else if (row == 4) _fast = !_fast;
        else if (row == 5) _details = !_details;
        else if (row == 6) _more = (_more + 1) % 5; // after +100 % back to none
        else if (row == 7) _renegades = !_renegades;
        else if (row == 8) _free = !_free;
        else if (row == 9) _sleeps = !_sleeps;
        else if (row == 10) _seeAll = !_seeAll;
        else if (row == 11) _attacks = !_attacks;
    }
}
