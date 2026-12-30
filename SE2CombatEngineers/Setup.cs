namespace SE2CombatEngineers;

/// <summary>Who sits on a place of the lobby.</summary>
public enum Seat { Closed, Player, Computer }

/// <summary>Whether the leader of a side the computer plays was there yet, and lives.</summary>
public enum LeaderState { Awaited, Lives, Dead }

/// <summary>What is chosen in the lobby before a world is started, and kept with it.</summary>
/// <param name="Red">The player leads the red side and starts on Kemik.</param>
/// <param name="Level">Place in Levels.</param>
/// <param name="Allies">Computers on the player's side, <paramref name="Enemies"/>: on the other one.</param>
/// <param name="Locals">The third side is there.</param>
/// <param name="Renegades">The renegades the game has all over the place belong to the locals. In worlds from before they are the main enemy's.</param>
/// <param name="Near">The main enemy lives on the player's planet, as in worlds from before the lobby.</param>
public sealed record Setup(bool Red, int Level, int Allies, int Enemies, bool Locals, bool Near = false, bool Renegades = false)
{
    /// <summary>What worlds had before there was a lobby: one enemy on the same planet and no third side.</summary>
    public static readonly Setup Usual = new(false, 1, 0, 1, false, true);
    /// <summary>What the lobby begins with.</summary>
    public static readonly Setup First = new(false, 1, 0, 1, true, Renegades: true);

    /// <param name="Size">Of attacks, <paramref name="Pause"/>: before and between them, as factors. The locals have their own.</param>
    public readonly record struct Difficulty(string Name, double Size, double Pause, double LocalsSize, double LocalsPause, string About);

    public static readonly IReadOnlyList<Difficulty> Levels = new Difficulty[]
    {
        new("Easy", 0.6, 1.5, 0.55, 2.6, "Small attacks, and more time between them"), new("Normal", 1, 1.38, 0.9, 2.691, "As it was meant"),
        new("Hard", 1.4, 0.75, 1.4, 0.975, "Bigger attacks, sooner one after the other"), new("Brutal", 1.8, 0.5, 1.8, 0.65, "Nearly twice as many attackers, twice as often"),
    };

    public Difficulty Now => Levels[Math.Clamp(Level, 0, Levels.Count - 1)];

    /// <summary>How big attacks of a side are: every computer beyond the first adds half an army.</summary>
    public double SizeOf(Team team) => team == Team.Locals ? Now.LocalsSize : Now.Size * (1 + 0.5 * Math.Max(0, Enemies - 1));

    public double PauseOf(Team team) => team == Team.Locals ? Now.LocalsPause : Now.Pause;

    /// <summary>Whether the computer plays this side here.</summary>
    public bool Has(Team team) => team == Team.Enemy ? Enemies > 0 : team == Team.Locals && Locals;
}

/// <summary>The places of the lobby: four for each of the two sides. Pure logic.</summary>
public sealed class LobbySeats
{
    public const int PerSide = 4;
    private readonly Seat[] _seats = new Seat[2 * PerSide]; // blue, then red
    public int Level { get; set; } = 1;
    public bool Locals { get; set; } = true;

    public LobbySeats(Setup? last = null)
    {
        last ??= Setup.First;
        (Level, Locals) = (last.Level, last.Locals);
        int own = last.Red ? PerSide : 0, other = PerSide - own;
        _seats[own] = Seat.Player;
        for (int i = 0; i < Math.Min(last.Allies, PerSide - 1); i++)
            _seats[own + 1 + i] = Seat.Computer;
        for (int i = 0; i < Math.Min(last.Enemies, PerSide); i++)
            _seats[other + i] = Seat.Computer;
    }

    public Seat this[bool red, int place] => _seats[(red ? PerSide : 0) + place];

    /// <summary>The player sits down here; whoever sat here goes where they were.</summary>
    public void Sit(bool red, int place)
    {
        int to = (red ? PerSide : 0) + place, from = Array.IndexOf(_seats, Seat.Player);
        (_seats[to], _seats[from]) = (_seats[from], _seats[to]);
    }

    /// <summary>A click on a place: closed, a computer, closed... The player's own stays.</summary>
    public void Turn(bool red, int place)
    {
        ref var seat = ref _seats[(red ? PerSide : 0) + place];
        if (seat != Seat.Player)
            seat = seat == Seat.Closed ? Seat.Computer : Seat.Closed;
    }

    public Setup Result
    {
        get
        {
            bool red = Array.IndexOf(_seats, Seat.Player) >= PerSide;
            int Computers(bool side) => _seats.Skip(side ? PerSide : 0).Take(PerSide).Count(s => s == Seat.Computer);
            return new Setup(red, Level, Computers(red), Computers(!red), Locals, Renegades: true);
        }
    }
}
