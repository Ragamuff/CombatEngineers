namespace SE2CombatEngineers;

/// <summary>Whose something is. Hostile: the main enemy, Locals: the third side, hostile to both.</summary>
public enum Side { Unknown, Yours, Neutral, Hostile, Locals }

/// <summary>One of the three who fight each other. True where only "not the player's" counts, and true stands for the main enemy.</summary>
public readonly record struct Team(int Index)
{
    public const int Count = 3;
    public static readonly Team Yours = new(0), Enemy = new(1), Locals = new(2);
    public static readonly IReadOnlyList<Team> All = new[] { Yours, Enemy, Locals };
    /// <summary>Those the computer plays.</summary>
    public static readonly IReadOnlyList<Team> Rivals = new[] { Enemy, Locals };

    public Side Side => Index switch { 0 => Side.Yours, 1 => Side.Hostile, _ => Side.Locals };

    public static implicit operator bool(Team team) => team.Index != 0;
    public static implicit operator Team(bool hostile) => new(hostile ? 1 : 0);
}

public static class SideText
{
    private static volatile bool _red;

    /// <summary>The player leads the red side, so the main enemy is the blue one.</summary>
    public static bool PlayerRed { get => _red; set => _red = value; }

    public static string? Of(Side side) => side switch
    {
        Side.Yours => $"Your side ({NameOf(Team.Yours).ToLowerInvariant()})",
        Side.Neutral => "Neutral",
        Side.Hostile => $"{NameOf(Team.Enemy)} side, hostile",
        Side.Locals => "Locals, hostile to everybody",
        _ => null, // nobody's
    };

    public static string NameOf(Team team) => team == Team.Locals ? "Locals" : (team == Team.Yours) == PlayerRed ? "Red" : "Blue";

    /// <summary>Who leads a side.</summary>
    public static string Commander(Team team) => NameOf(team) switch { "Red" => "Ivan Sokol", "Blue" => "Miro Sokol", _ => "Old Radek" };

    /// <summary>Everybody shoots at everybody of another side.</summary>
    public static bool Foes(Side a, Side b) => a != b && Fights(a) && Fights(b);
    private static bool Fights(Side side) => side is Side.Yours or Side.Hostile or Side.Locals;

    /// <summary>Whether something of this side is <paramref name="team"/>'s to command. What belongs to nobody counts as the player's.</summary>
    public static bool Belongs(Side side, Team team) => side == team.Side || side == Side.Unknown && team == Team.Yours;

    public static Team TeamOf(Side side) => side switch { Side.Hostile => Team.Enemy, Side.Locals => Team.Locals, _ => Team.Yours };
}
