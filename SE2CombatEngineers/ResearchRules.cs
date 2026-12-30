namespace SE2CombatEngineers;

/// <summary>Something to find out. <paramref name="Notes"/>: how many research notes it takes, <paramref name="After"/>: what has to be known before.</summary>
/// <param name="Mark">Which kind of notes, from 1 to 5.</param>
public sealed record Topic(string Name, int Notes, int Mark, string What, string? After = null);

/// <summary>What can be researched and what it takes. Both sides go by it. Pure logic.</summary>
public static class ResearchRules
{
    public const string Rifles = "Rifles", Rockets = "Rocket technology", Gatling = "Gatling technology", ArmedTransport = "Armed transport", AttackTransport = "Attack transport", Wind = "Wind power", Solar = "Solar power", Radar = "Radar", Shield = "Commander's shield";

    public static readonly IReadOnlyList<Topic> Topics = new Topic[]
    {
        new(Rifles, 30, 1, "Barracks can train riflemen"),
        new(Rockets, 60, 3, "Barracks can train rocket soldiers, and buildings and units can have rocket turrets and rocket launchers", Rifles),
        new(Gatling, 50, 2, "Buildings and units can have gatling turrets and gatling cannons"),
        new(ArmedTransport, 40, 2, "Armed transports can be built: vehicles, aircraft and spacecraft with interior turrets"),
        new(AttackTransport, 60, 3, "Attack transports can be built: vehicles, aircraft and spacecraft with gatling or rocket weapons"),
        new(Wind, 30, 1, "Wind power plants can be built"),
        new(Solar, 40, 3, "Solar power plants can be built"),
        new(Radar, 50, 4, "Radars and units with a large antenna can be built"),
        new(Shield, 60, 5, "Takes the first 100 damage for your commander, and comes back when nobody hits them for 5 seconds"),
    };

    /// <summary>Topics had other names in older worlds.</summary>
    public static string? NameNow(string? saved) => saved == "Rocket launchers" ? Rockets : saved;

    public static Topic? Of(string? name) => Topics.FirstOrDefault(t => t.Name == name);

    public static bool Done(IReadOnlyDictionary<string, double> progress, string topic) => Of(topic) is { } t && progress.GetValueOrDefault(topic) >= t.Notes - 1e-6;

    /// <summary>Why it can't be researched now, or null.</summary>
    public static string? Why(IReadOnlyDictionary<string, double> progress, Topic topic) =>
        Done(progress, topic.Name) ? "Already researched" : topic.After != null && !Done(progress, topic.After) ? $"{topic.After} first" : null;

    /// <summary>How many of the notes that are there go into a topic.</summary>
    public static double Uses(IReadOnlyDictionary<string, double> progress, Topic topic, double notes) =>
        Why(progress, topic) != null ? 0 : Math.Clamp(topic.Notes - progress.GetValueOrDefault(topic.Name), 0, Math.Max(0, notes));

    /// <summary>The computer opponent takes the topics that make its attacks stronger first.</summary>
    public static Topic? Next(IReadOnlyDictionary<string, double> progress) => Topics.FirstOrDefault(t => Why(progress, t) == null);

    /// <summary>The shield of a commander: how much it can take, how long nobody may hit them until it comes back, and how much of it does so in a second.</summary>
    public const double ShieldPoints = 100, ShieldWait = 5, ShieldPerSecond = 20;

    /// <param name="left">What was left after the last hit, <paramref name="since"/>: seconds since then.</param>
    public static double ShieldNow(double left, double since) => Math.Min(ShieldPoints, left + ShieldPerSecond * Math.Max(0, since - ShieldWait));

    /// <summary>The line below the name of a topic.</summary>
    public static string Title(IReadOnlyDictionary<string, double> progress, Topic topic, bool chosen)
    {
        double done = progress.GetValueOrDefault(topic.Name);
        return Why(progress, topic) is { } why ? why : $"{(chosen ? "Now: " : "")}{(chosen || done > 0 ? $"{Math.Floor(done):0} of " : "")}{topic.Notes} notes Mk{topic.Mark}";
    }
}
