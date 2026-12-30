using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>What a unit was told to do.</summary>
public enum OrderKind
{
    Stop, Move, AttackMove, Attack, Harvest,
    /// <summary>Like AttackMove, over and over again between several places.</summary>
    Patrol,
    /// <summary>For what flies.</summary>
    TakeOff, Land,
    /// <summary>For transports: people in, and out again. A soldier who sits in one gets out on Unload.</summary>
    Load, Unload,
    /// <summary>For soldiers: into a seat of a transport.</summary>
    Board,
    /// <summary>For welders: mend a grid of ours, or work at a building site.</summary>
    Repair, Build,
    /// <summary>For grinders: take a grid apart, also one of ours.</summary>
    Grind,
    /// <summary>For people with a bag and crafts with containers: put their goods into the building at the place.</summary>
    Store,
    /// <summary>For the same: take goods out of the building at the place (Person 1), or pick them up off the ground there.</summary>
    Fetch,
    /// <summary>For medics: make somebody healthy again. Person says whom.</summary>
    Heal,
}

/// <summary>What the commander presses: -1 to 1 along their own right, up and forward, and the turn to the right in radians.</summary>
public readonly record struct Steps(float Right, float Up, float Forward, float Turn);

/// <summary>How people find their way over the ground. Pure geometry.</summary>
public static class Steering
{
    /// <summary>Height they fly at above the ground, in metres.</summary>
    public const double Cruise = 12;
    private const double MostTurn = 0.105, Fast = 20; // a turn in 1/60 s, and what a full stick means: both as the game's NPCs have it

    /// <summary>
    /// Where somebody who can't get on could back off to, the best first: straight back, then more and more to the sides.
    /// </summary>
    /// <param name="tries">How often they backed off here before: further each time, and to the other side first.</param>
    public static IEnumerable<Vector3D> BackOff(Vector3D at, Vector3D goal, Vector3D up, int tries)
    {
        Vector3D way = Along(at, goal, up);
        if (way.Length() < 0.1)
            way = Vector3D.CalculatePerpendicularVector(up);
        Vector3D back = -Vector3D.Normalize(way), side = Vector3D.Cross(up, back) * (tries % 2 == 0 ? 1 : -1);
        foreach (double away in new[] { 6.0 + 5 * tries, 3 })
            foreach (double angle in new[] { 0.0, 45, -45, 90, -90 })
                yield return at + (back * Math.Cos(angle * Math.PI / 180) + side * Math.Sin(angle * Math.PI / 180)) * away;
    }

    /// <summary>Seconds to stand still after so many vain tries to get on: longer each time, a minute at most.</summary>
    public static double Patience(int failed) => failed < 1 ? 0 : Math.Min(60, 10 * Math.Pow(2, failed - 1));

    /// <summary>The way there along the ground.</summary>
    public static Vector3D Along(Vector3D from, Vector3D to, Vector3D up)
    {
        Vector3D way = to - from;
        return way - up * Vector3D.Dot(way, up);
    }

    /// <summary>Where to send somebody next whose goal is further than the game finds a way for: straight on, <paramref name="reach"/> metres.</summary>
    public static Vector3D Hop(Vector3D from, Vector3D to, Vector3D up, double reach)
    {
        Vector3D way = Along(from, to, up);
        double far = way.Length();
        return far <= reach ? to : from + (to - from) * (reach / far);
    }

    /// <summary>The next point to fly to for a soldier on a long way: ahead, and high enough above the ground until there.</summary>
    /// <param name="ground">The ground above or below a place, null where there is none.</param>
    /// <param name="lift">So much higher, for what stands on the ground.</param>
    /// <returns>Null without ground, that is in space.</returns>
    public static Vector3D? Ahead(Vector3D at, Vector3D goal, Vector3D up, Func<Vector3D, Vector3D?> ground, double lift)
    {
        Vector3D way = Along(at, goal, up);
        double far = way.Length(), reach = Math.Min(far, 60);
        if (far > 1e-6)
            way /= far;
        double top = double.NegativeInfinity;
        for (int i = 0; i <= 4; i++)
            if (ground(at + way * (reach * i / 4)) is { } below)
                top = Math.Max(top, Vector3D.Dot(below - at, up));
        if (double.IsNegativeInfinity(top))
            return null;
        double climb = top + Cruise + lift;
        // Steeply up where it is needed, so they don't fly into the slope.
        return at + way * (climb > 6 ? Math.Min(reach, 12) : reach) + up * Math.Clamp(climb, -20, 60);
    }

    /// <summary>Straight on without going up or down, 40 metres at most and no farther than that.</summary>
    public static Vector3D Level(Vector3D at, Vector3D goal, Vector3D up, double most)
    {
        Vector3D way = Along(at, goal, up);
        double far = way.Length();
        return far < 1e-6 ? Vector3D.Zero : way * (Math.Clamp(most, 0, Math.Min(far, 40)) / far);
    }

    /// <summary>Above this, in metres between the ground and the underside of something, one flies up to it.</summary>
    public const double High = 12;

    /// <summary>Where to hang in the air to shoot at something that flies: on the side one comes from, a bit below it, just within reach.</summary>
    /// <param name="reach">How far away from <paramref name="aim"/> one may be.</param>
    public static Vector3D Perch(Vector3D from, Vector3D aim, Vector3D up, double reach)
    {
        Vector3D side = Along(aim, from, up);
        side = side.LengthSquared() < 1 ? Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0))) : Vector3D.Normalize(side);
        return aim + (side * 0.8 - up * 0.45) * (reach * 0.95);
    }

    /// <summary>Places for several who are sent to one point: rows side by side, the first in the middle of the front one.</summary>
    public static Vector3D[] Spread(Vector3D at, Vector3D up, Vector3D way, int count, double apart)
    {
        Vector3D front = Along(Vector3D.Zero, way, up);
        front = front.LengthSquared() < 1e-9 ? Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0))) : Vector3D.Normalize(front);
        Vector3D side = Vector3D.Cross(front, up);
        int wide = (int)Math.Ceiling(Math.Sqrt(count));
        return Enumerable.Range(0, count).Select(i =>
        {
            int place = i % wide, aside = (place + 1) / 2 * (place % 2 == 0 ? 1 : -1);
            return at + side * (aside * apart) - front * (i / wide * apart);
        }).ToArray();
    }

    /// <summary>How far people stand from each other in a formation, in metres.</summary>
    public const double PeopleApart = 5;

    /// <summary>The same for crafts, from the middle of one to the next: one and a half times their size and some room to turn.</summary>
    /// <param name="half">From the middle of the biggest one to its corner.</param>
    public static double CraftsApart(double half) => half * 3 + 6;

    /// <summary>Places for a group in a formation, looking along the way: the first one, at the point itself, leads.</summary>
    public static Vector3D[] Places(Formation shape, Vector3D at, Vector3D up, Vector3D way, int count, double apart)
    {
        if (shape is Formation.Block or Formation.Spread)
            return Spread(at, up, way, count, shape == Formation.Spread ? apart * 3 : apart);
        Vector3D front = Along(Vector3D.Zero, way, up);
        front = front.LengthSquared() < 1e-9 ? Vector3D.CalculatePerpendicularVector(up) : Vector3D.Normalize(front);
        Vector3D side = Vector3D.Cross(front, up);
        return Enumerable.Range(0, count).Select(i =>
        {
            // How far to the side and back, in steps. In a wedge everybody after the first Chevron stands in another one behind it.
            int turn = i % Chevron, wing = (turn + 1) / 2 * (turn % 2 == 0 ? 1 : -1), line = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
            (double aside, double back) = shape switch
            {
                Formation.Wedge => (wing, Math.Abs(wing) + i / Chevron * 2.0),
                Formation.Column => (i % 2, i / 2),
                Formation.File => (0, i),
                _ => (line, 0.0),
            };
            return at + side * (aside * apart) - front * (back * apart);
        }).ToArray();
    }

    /// <summary>So many make one wedge.</summary>
    public const int Chevron = 11;

    /// <summary>A place near a point for the one who comes there as number so and so, counted from 0: in growing circles round it.</summary>
    public static Vector3D Around(Vector3D at, Vector3D up, int number, double apart)
    {
        Vector3D side = Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0))), front = Vector3D.Cross(side, up);
        double angle = number * 2.39996, far = apart * Math.Sqrt(number);
        return at + side * (Math.Cos(angle) * far) + front * (Math.Sin(angle) * far);
    }

    /// <summary>On foot, like the game's NPCs: forward while turning, but first round on the spot when it lies more to the side.</summary>
    /// <param name="walks">Already walking: then they only stop when it lies behind them.</param>
    public static Steps Walk(Vector3D way, Vector3D up, Vector3D forward, bool walks)
    {
        double turn = Turn(way, up, forward);
        return new Steps(0, 0, Math.Abs(turn) < Math.PI / (walks ? 2 : 3) ? 1 : 0, Clamp(turn, MostTurn));
    }

    /// <summary>
    /// How much of the angle that is left they turn at once with the jetpack. What is pressed only counts some steps later, and the
    /// jetpack turns a bit further than it is told to (<see cref="JetpackTurn"/>): with all of it they swing from left to right for ever.
    /// </summary>
    private const double Gently = 0.07;

    /// <summary>MaxTorque of the game's jetpack, 65, in one step of 1/60 s.</summary>
    public const double JetpackTurn = 65 / 60.0;

    /// <summary>With the jetpack at a velocity, in metres per second. The jetpack does the braking.</summary>
    public static Steps Fly(Vector3D velocity, Vector3D face, Vector3D up, Vector3D forward, Vector3D right, Vector3D top)
    {
        Vector3D push = velocity / Fast;
        return new Steps(Clamp(Vector3D.Dot(push, right), 1), Clamp(Vector3D.Dot(push, top), 1), Clamp(Vector3D.Dot(push, forward), 1), Along(Vector3D.Zero, face, up).Length() < 1 ? 0 : Clamp(Turn(face, up, forward) * Gently, MostTurn));
    }

    /// <summary>The angle to the right to look along the way.</summary>
    public static double Turn(Vector3D way, Vector3D up, Vector3D forward)
    {
        Vector3D flat = forward - up * Vector3D.Dot(forward, up);
        if (flat.LengthSquared() < 1e-9 || way.LengthSquared() < 1e-9)
            return 0;
        return Math.Atan2(Vector3D.Dot(way, Vector3D.Cross(flat, up)), Vector3D.Dot(way, flat));
    }

    private static float Clamp(double value, double most) => (float)Math.Clamp(value, -most, most);
}
