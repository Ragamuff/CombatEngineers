using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>What a craft can do and how it moves now. Speed is in the world, the rest seen from the grid.</summary>
/// <param name="Turn">How the grid is turned in the world, <paramref name="Pilot"/>: how the pilot sits in the grid.</param>
/// <param name="Plus">Most thrust in newtons towards right, up and back of the grid, <paramref name="Minus"/>: the other ways. Never negative.</param>
/// <param name="Gravity">Metres per second and second.</param>
public readonly record struct Flier(Quaternion Turn, Quaternion Pilot, Vector3D Speed, double Mass, Vector3D Plus, Vector3D Minus, double Gravity)
{
    public Vector3D World(Vector3D ofPilot) => new Place(Vector3D.Zero, Turn).Direction(new Place(Vector3D.Zero, Pilot).Direction(ofPilot));
    public Vector3D Local(Vector3D world) => new Place(Vector3D.Zero, Quaternion.Inverse(Turn)).Direction(world);

    /// <summary>How hard it can push itself that way, in metres per second and second.</summary>
    public double Push(Vector3D ofPilot)
    {
        Vector3D way = new Place(Vector3D.Zero, Pilot).Direction(ofPilot);
        double most = double.PositiveInfinity;
        foreach (var (along, plus, minus) in new[] { (way.X, Plus.X, Minus.X), (way.Y, Plus.Y, Minus.Y), (way.Z, Plus.Z, Minus.Z) })
            if (Math.Abs(along) > 0.3)
                most = Math.Min(most, (along > 0 ? plus : minus) / Math.Abs(along));
        return double.IsInfinity(most) ? 0 : most / Math.Max(Mass, 1);
    }
}

/// <summary>Sticks and pedals seen from the grid: -1 to 1 to the right, up and back, and radians per second around the same axes.</summary>
public readonly record struct Sticks(Vector3D Push, Vector3D Spin);

/// <summary>How crafts find their way: wheels around things, thrusters over them. Pure geometry, like Steering.</summary>
public static class Piloting
{
    public const double FastDrive = 18, FastFlight = 45;

    // ------------------------------------------------------------------ wheels

    /// <summary>The wheel to the right and the pedal forward, each -1 to 1.</summary>
    /// <param name="speed">Metres per second forward.</param>
    /// <param name="reverse">Backs out, with the wheel the other way, so it ends up looking where it wants to go.</param>
    public static (double Wheel, double Pedal) Drive(Vector3D way, Vector3D up, Vector3D forward, double speed, bool reverse)
    {
        double turn = Steering.Turn(way, up, forward), wheel = Math.Clamp(turn * 1.5, -1, 1);
        if (reverse)
            return (-wheel, speed < -5 ? 0 : -0.6);
        double wanted = Math.Min(FastDrive, way.Length() * 0.5 + 1) * (1 - 0.75 * Math.Min(1, Math.Abs(turn) / 1.2));
        double pedal = speed < wanted ? Math.Clamp((wanted - speed) * 0.3, 0.15, 1) : speed > wanted + 1.5 ? -Math.Clamp((speed - wanted) * 0.2, 0.1, 1) : 0;
        return (wheel, pedal);
    }

    /// <summary>Whether to back out: the goal is close and behind, so one can't get round to it.</summary>
    public static bool Backs(Vector3D way, Vector3D up, Vector3D forward, bool already) =>
        way.Length() < 40 && Math.Abs(Steering.Turn(way, up, forward)) > (already ? 1.1 : 2.2);

    /// <summary>Where to drive so as not to hit what stands in between: the goal itself, or a place beside the first obstacle.</summary>
    /// <param name="obstacles">Middle and radius, with room for the craft itself.</param>
    public static Vector3D Around(Vector3D from, Vector3D goal, Vector3D up, IEnumerable<(Vector3D At, double Radius)> obstacles)
    {
        Vector3D way = Steering.Along(from, goal, up);
        double far = way.Length(), first = double.PositiveInfinity;
        Vector3D to = goal;
        if (far < 1)
            return goal;
        way /= far;
        Vector3D side = Vector3D.Cross(way, up);
        foreach (var (at, wide) in obstacles)
        {
            Vector3D off = Steering.Along(from, at, up);
            // Started or ends within it: then it is not as wide as that.
            double radius = Math.Min(wide, Math.Min(off.Length(), Steering.Along(goal, at, up).Length()) - 0.5);
            double along = Vector3D.Dot(off, way), aside = Vector3D.Dot(off, side);
            if (radius < 1 || along <= 0 || along >= far || Math.Abs(aside) >= radius || along >= first)
                continue;
            first = along;
            to = at + up * Vector3D.Dot(from - at, up) - side * ((aside >= 0 ? 1 : -1) * radius * 1.2);
        }
        return to;
    }

    // ------------------------------------------------------------------ thrusters

    /// <summary>How fast to fly over a distance so that one can still stop.</summary>
    public static double SpeedFor(double far, double brake, double most = FastFlight) =>
        Math.Min(most, Math.Min(far * 0.5 + 0.3, Math.Max(3, 0.7 * Math.Sqrt(2 * Math.Max(brake, 0) * far))));

    /// <summary>The speed to have in the world, above a planet.</summary>
    /// <param name="way">To the goal along the ground.</param>
    /// <param name="height">Of its underside, <paramref name="cruise"/>: how high that should be on the way.</param>
    /// <param name="land">Already there: straight down.</param>
    /// <param name="rise">The fastest it climbs, m/s: faster on its way to space.</param>
    public static Vector3D Cruise(Flier craft, Vector3D way, Vector3D up, double height, double cruise, bool land, double rise = 10)
    {
        double far = way.Length();
        Vector3D wanted = Vector3D.Zero;
        if (!land && far > 0.5)
        {
            wanted = way / far * SpeedFor(far, craft.Push(new Vector3D(0, 0, 1)));
            // Looks there first, and gets clear of the ground.
            if (Math.Abs(Steering.Turn(way, up, craft.World(new Vector3D(0, 0, -1)))) > 0.5)
                wanted *= 0.25;
            if (height < cruise * 0.5)
                wanted *= 0.15;
        }
        double lift = Math.Max(0.5, craft.Push(new Vector3D(0, 1, 0)) - craft.Gravity);
        double climb = land ? -Math.Clamp(Math.Min(height * 0.4, Math.Sqrt(lift * Math.Max(height, 0))), 0.7, 25)
            : Math.Clamp((cruise - height) * 0.6, -Math.Min(40, 2 + 0.7 * Math.Sqrt(2 * lift * Math.Max(height - cruise, 0))), rise);
        if (!land && Math.Abs(cruise - height) < 0.5)
            climb = 0;
        return wanted + up * climb;
    }

    /// <summary>The speed to have in space: straight there.</summary>
    public static Vector3D Glide(Flier craft, Vector3D way)
    {
        double far = way.Length();
        if (far < 0.5)
            return Vector3D.Zero;
        Vector3D forward = craft.World(new Vector3D(0, 0, -1));
        return way / far * SpeedFor(far, craft.Push(new Vector3D(0, 0, 1)), SpaceFlight) * (Vector3D.Dot(forward, way / far) > 0.9 ? 1 : 0.25);
    }

    /// <summary>Fastest in space, m/s: nothing to hit for a long way, and far to go.</summary>
    public const double SpaceFlight = 100;

    /// <summary>
    /// Which way to push to get to a speed. The game's dampeners stop what is not wanted and hold the craft
    /// against gravity, but only along axes nobody pushes on; so those are left alone.
    /// </summary>
    public static Vector3D Thrust(Flier craft, Vector3D wanted)
    {
        Vector3D want = craft.Local(wanted), have = craft.Local(craft.Speed);
        return new Vector3D(Axis(want.X, have.X, craft.Plus.X, craft.Minus.X), Axis(want.Y, have.Y, craft.Plus.Y, craft.Minus.Y), Axis(want.Z, have.Z, craft.Plus.Z, craft.Minus.Z));

        double Axis(double w, double h, double plus, double minus)
        {
            if (Math.Abs(w) < 0.2)
                return 0;
            int way = Math.Sign(w);
            double missing = (w - h) * way, most = way > 0 ? plus : minus;
            if (missing < -1.5 || most <= 0)
                return 0; // too fast
            return way * Math.Clamp(missing * craft.Mass / most, 0.01, 1);
        }
    }

    /// <summary>How to spin so that the pilot looks along <paramref name="forward"/> with their head towards <paramref name="up"/>; level above a planet. Zero for up: no matter how it rolls, in space.</summary>
    public static Vector3D Spin(Flier craft, Vector3D forward, Vector3D up)
    {
        Vector3D look = forward;
        if (up.LengthSquared() < 1e-9)
        {
            if (look.LengthSquared() < 1e-9)
                return Vector3D.Zero;
            look = Vector3D.Normalize(look);
            // The head stays where it is as far as it can; straight up or down the belly leads.
            up = Steering.Along(Vector3D.Zero, craft.World(new Vector3D(0, 1, 0)), look);
            if (up.LengthSquared() < 1e-3)
                up = Steering.Along(Vector3D.Zero, craft.World(new Vector3D(0, 0, 1)), look);
            up = Vector3D.Normalize(up);
        }
        look = Steering.Along(Vector3D.Zero, look, up);
        if (look.LengthSquared() < 1e-9)
            look = Steering.Along(Vector3D.Zero, craft.World(new Vector3D(0, 0, -1)), up);
        if (look.LengthSquared() < 1e-9)
            return Vector3D.Zero;
        Quaternion wanted = Quaternion.CreateFromForwardUp((Vector3)Vector3D.Normalize(look), (Vector3)up), now = Quaternion.Normalize(craft.Turn * craft.Pilot), off = Quaternion.Normalize(wanted * Quaternion.Inverse(now));
        Vector3D axis = new(off.X, off.Y, off.Z);
        double length = axis.Length(), angle = 2 * Math.Atan2(length, Math.Abs(off.W));
        if (angle < 0.01 || length < 1e-6)
            return Vector3D.Zero;
        return craft.Local(axis / length * (off.W < 0 ? -1 : 1) * Math.Min(angle * 1.2, 0.9));
    }
}

/// <summary>Where something that was just built can stand next to the building it comes from.</summary>
public static class Yard
{
    /// <summary>When something is ready after another thing the same building was to make is taken back.</summary>
    /// <param name="gone">When that would have been ready, <paramref name="seconds"/>: what it takes.</param>
    public static double Sooner(double ready, double gone, double seconds, double now) => ready > gone ? ready - Math.Clamp(gone - now, 0, seconds) : ready;

    /// <summary>The line below something a building was told to make. It makes one thing at a time: only that one has a time, everything else waits for its turn.</summary>
    /// <param name="next">Seconds until the first of them is ready, <paramref name="seconds"/>: what one takes, <paramref name="many"/>: how many there are.</param>
    public static string Waiting(double next, double seconds, int many) => next > seconds + 0.5 ? many > 1 ? $"{many} wait for their turn" : "Waits for its turn"
        : $"Ready in {Math.Ceiling(Math.Max(0, next)):0} s{(many > 1 ? $", {many - 1} waiting" : "")}";

    /// <summary>Places around a building, the best first: in front of it and close, then further round and further off.</summary>
    /// <param name="half">From its middle to its sides, <paramref name="wide"/>: the same of the craft.</param>
    public static IEnumerable<Vector3D> Spots(Vector3D middle, Vector3D forward, Vector3D up, double half, double wide)
    {
        Vector3D front = Vector3D.Normalize(Steering.Along(Vector3D.Zero, forward, up)), side = Vector3D.Cross(front, up);
        for (int ring = 0; ring < 6; ring++)
        {
            double away = half + wide + 3 + ring * (2 * wide + 2);
            // As many as fit side by side on the ring, from the front to both sides.
            int count = Math.Clamp((int)(2 * Math.PI * away / (2 * wide + 2)), 8, 48);
            for (int i = 0; i < count; i++)
            {
                double angle = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1) * 2 * Math.PI / count;
                yield return middle + (front * Math.Cos(angle) + side * Math.Sin(angle)) * away;
            }
        }
    }

    /// <summary>Seconds until a building stands, when nobody helps.</summary>
    public static double BuildingSeconds(double massKg, RuleSettings rules) => Math.Min(rules.BuildingSecondsMost, rules.BuildingSeconds + Math.Max(0, massKg) / 1000 * rules.BuildingSecondsPerTon);

    /// <summary>Seconds to build a craft: the heavier, the longer.</summary>
    public static double Seconds(double massKg, RuleSettings rules) => Math.Min(rules.CraftSecondsMost, rules.CraftSeconds + massKg / 1000 * rules.CraftSecondsPerTon);
}
