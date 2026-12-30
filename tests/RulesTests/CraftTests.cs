using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>The autopilot, flown and driven in a small simulation, the places next to a building, and the list of units.</summary>
public static class CraftTests
{
    private static readonly Vector3D Up = new(0, 1, 0);

    public static void Run(Action<string, bool> check, RuleSettings rules)
    {
        Driving(check);
        Flying(check);
        Yards(check, rules);
        Lists(check);
    }

    private static void Driving(Action<string, bool> check)
    {
        Vector3D north = new(0, 0, -1);
        check("drive: right goal, wheel right", Piloting.Drive(new(50, 0, -50), Up, north, 5, false).Wheel > 0.5);
        check("drive: left goal, wheel left", Piloting.Drive(new(-50, 0, -50), Up, north, 5, false).Wheel < -0.5);
        check("drive: backing out turns the wheel the other way", Piloting.Drive(new(20, 0, 10), Up, north, 0, true) is { Wheel: < 0, Pedal: < 0 });
        check("drive: brakes before the goal", Piloting.Drive(new(0, 0, -4), Up, north, 15, false).Pedal < 0);
        check("drive: straight at it without anything between", Piloting.Around(Vector3D.Zero, new(0, 0, -100), Up, new[] { (new Vector3D(50, 0, -50), 10.0) }) == new Vector3D(0, 0, -100));
        check("drive: round what is between", Math.Abs(Piloting.Around(Vector3D.Zero, new(0, 0, -100), Up, new[] { (new Vector3D(3, 0, -50), 10.0) }).X) > 8);
        check("drive: not caught inside a circle", Piloting.Around(Vector3D.Zero, new(0, 0, -100), Up, new[] { (new Vector3D(0, 0, 5), 20.0) }) == new Vector3D(0, 0, -100));

        foreach (var goal in new Vector3D[] { new(0, 0, -120), new(90, 0, 40), new(-15, 0, 12), new(5, 0, 25), new(-200, 0, 200) })
        {
            var obstacle = (At: goal * 0.5, Radius: 12.0);
            bool blocked = goal.Length() > 60;
            Vector3D at = Vector3D.Zero, nose = north;
            double speed = 0, closest = double.MaxValue, nearest = double.MaxValue;
            bool backs = false;
            for (int i = 0; i < 60 * 120 && (goal - at).Length() > 4; i++)
            {
                Vector3D way = Piloting.Around(at, goal, Up, blocked ? new[] { obstacle } : Array.Empty<(Vector3D, double)>()) - at;
                backs = Piloting.Backs(way, Up, nose, backs);
                var (wheel, pedal) = Piloting.Drive(way, Up, nose, speed, backs);
                speed += pedal * (pedal * speed < 0 ? 12 : 5) / 60;
                double turn = wheel * 0.5 * speed / 4 / 60; // 4 m between the axles
                nose = Vector3D.Normalize(nose + Vector3D.Cross(nose, Up) * turn);
                at += nose * speed / 60;
                closest = Math.Min(closest, (goal - at).Length());
                nearest = Math.Min(nearest, (obstacle.At - at).Length());
            }
            check($"drive to {goal.X}, {goal.Z}: gets there ({closest:0.0} m)", closest < 4.1);
            if (blocked)
                check($"drive to {goal.X}, {goal.Z}: round the building ({nearest:0.0} m)", nearest > 9);
        }
    }

    private static void Flying(Action<string, bool> check)
    {
        var level = new Flier(Quaternion.Identity, Quaternion.Identity, Vector3D.Zero, 10_000, new(150_000, 250_000, 150_000), new(150_000, 100_000, 200_000), 9.81);
        check("fly: how hard it can push", Math.Abs(level.Push(new(0, 1, 0)) - 25) < 1e-6 && Math.Abs(level.Push(new(0, 0, -1)) - 20) < 1e-6 && Math.Abs(level.Push(new(0, 0, 1)) - 15) < 1e-6);
        check("fly: pushes towards the goal only", Piloting.Thrust(level, new(0, 0, -20)) is { X: 0, Y: 0, Z: < 0 });
        check("fly: leaves braking to the dampeners", Piloting.Thrust(level with { Speed = new(0, 0, -30) }, new(0, 0, -10)).Z == 0);
        check("fly: can stop in time", Piloting.SpeedFor(100, 5) is var v && v * v / 2 / 5 < 100);

        // Turned any way to begin with, also with a cockpit that looks sideways.
        foreach (var pilot in new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(new Vector3(0, 1, 0), 1.5708f) })
            foreach (var (goal, planet) in new[] { (new Vector3D(300, 0, 200), true), (new Vector3D(-20, 0, 10), true), (new Vector3D(400, 300, -500), false) })
            {
                var craft = level with { Pilot = pilot, Turn = planet ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 2f), Gravity = planet ? 9.81 : 0 };
                Vector3D at = new(0, 1, 0), spin = Vector3D.Zero;
                double highest = 0, hit = 0;
                bool done = false, land = false;
                int i = 0;
                for (; i < 60 * 180 && !done; i++)
                {
                    Vector3D way = planet ? Steering.Along(at, goal, Up) : goal - at, up = planet ? Up : Vector3D.Zero;
                    double height = at.Y - 0.5;
                    land = planet && way.Length() < 2.5;
                    done = planet ? land && height < 0.4 : way.Length() < 4;
                    Vector3D wanted = planet ? Piloting.Cruise(craft, way, Up, height, 25, land) : Piloting.Glide(craft, way), push = Piloting.Thrust(craft, wanted);
                    Vector3D aim = Piloting.Spin(craft, land ? Vector3D.Zero : way, up);
                    // The game: gyroscopes get to the wanted spin, dampeners stop what nobody pushes along and hold it up.
                    spin += (aim - spin) * 0.1;
                    Vector3D have = craft.Local(craft.Speed);
                    Vector3D after = new(Axis(push.X, have.X, craft.Plus.X, craft.Minus.X), Axis(push.Y, have.Y, craft.Plus.Y, craft.Minus.Y), Axis(push.Z, have.Z, craft.Plus.Z, craft.Minus.Z));
                    double angle = spin.Length() / 60;
                    var turned = angle < 1e-9 ? craft.Turn : Quaternion.Normalize(craft.Turn * Quaternion.CreateFromAxisAngle((Vector3)Vector3D.Normalize(spin), (float)angle));
                    craft = craft with { Speed = new Place(Vector3D.Zero, craft.Turn).Direction(after), Turn = turned };
                    at += craft.Speed / 60;
                    highest = Math.Max(highest, at.Y);
                    if (planet && at.Y < 0.5)
                        (hit, at) = (Math.Max(hit, -craft.Speed.Y), new(at.X, 0.5, at.Z));
                }
                string name = $"fly to {goal.X}, {goal.Y}, {goal.Z}{(pilot == Quaternion.Identity ? "" : ", sideways cockpit")}";
                check($"{name}: gets there ({i / 60} s, {(goal - at).Length():0.0} m)", done);
                if (planet)
                    check($"{name}: over things, and down gently ({highest:0} m, {hit:0.0} m/s)", highest is > 20 and < 35 && hit < 2.5);
                if (goal.Length() > 100)
                    check($"{name}: nose first", Vector3D.Dot(craft.World(new(0, 0, -1)), Vector3D.Normalize(goal)) > 0.9);

                double Axis(double p, double h, double plus, double minus)
                {
                    if (p != 0)
                        return h + p * (p > 0 ? plus : minus) / craft.Mass / 60;
                    double stop = (h < 0 ? plus : minus) / craft.Mass / 60;
                    return Math.Abs(h) <= stop ? 0 : h - Math.Sign(h) * stop;
                }
            }
    }

    private static void Yards(Action<string, bool> check, RuleSettings rules)
    {
        var spots = Yard.Spots(new(100, 0, 100), new(0, 0, -1), Up, 10, 4).ToArray();
        check("yard: in front first", (spots[0] - new Vector3D(100, 0, 83)).Length() < 1e-6);
        check("yard: clear of the building, close ones first", spots.All(s => (s - new Vector3D(100, 0, 100)).Length() > 16.9) && (spots[^1] - new Vector3D(100, 0, 100)).Length() > 60);
        check("yard: neighbours don't overlap", spots.Take(8).SelectMany((a, i) => spots.Take(8).Skip(i + 1).Select(b => (a - b).Length())).All(d => d > 8));
        check("yard: all around", spots.Any(s => s.Z > 110) && spots.Any(s => s.X > 110) && spots.Any(s => s.X < 90));
        check("yard: a few seconds, longer for heavy ones", Math.Round(Yard.Seconds(5_000, rules), 3) == 6 && Math.Round(Yard.Seconds(100_000, rules), 3) == 25 && Yard.Seconds(5_000_000, rules) == 40);
    }

    private static void Lists(Action<string, bool> check)
    {
        var all = new ListedUnit[]
        {
            new(1, "Grasshopper", "Light aircraft", UnitKind.Aircraft), new(2, "My garage", "Light garage", UnitKind.Building), new(3, "Rifleman", "On foot", UnitKind.Soldier),
            new(4, "AREV-E6", "Light vehicle", UnitKind.Vehicle), new(5, "Militiaman", "On foot", UnitKind.Soldier),
        };
        check("list: sorted by kind, then name", UnitList.Found(all, "", null).Select(u => u.Id).SequenceEqual(new[] { 2, 5, 3, 4, 1 }));
        check("list: filter", UnitList.Found(all, "", UnitKind.Soldier).Count == 2);
        check("list: search in name and kind, any case", UnitList.Found(all, "grass", null) is [{ Id: 1 }] && UnitList.Found(all, "light veh", null) is [{ Id: 4 }] && UnitList.Found(all, "xyz", null).Count == 0);

        const double Wide = 1920, Bar = 830;
        var list = new UnitList();
        var layout = ListLayout.Of(Wide, Bar, 1, 7, 5);
        check("list: between the top and the bar", layout.Panel.Y + layout.Panel.Height <= Bar && layout.Rows[^1].Y + layout.Rows[^1].Height <= layout.Foot.Y && layout.Panel.X + layout.Panel.Width == Wide);
        check("list: also on a small screen", ListLayout.Fits(400, 7) >= 1);
        check("list: a click picks, two go there", Click(layout.Rows[1], 10) is { Units: [5], How: ListPick.One, Twice: false } && Click(layout.Rows[1], 10.2) is { Units: [5], Twice: true });
        // In the list: 2, 5, 3, 4, 1. The last click was on 5.
        check("list: Shift picks all in between, the start stays", Click(layout.Rows[3], 10.5, ListPick.Range) is { Units: [5, 3, 4], How: ListPick.Range } && Click(layout.Rows[0], 10.6, ListPick.Range) is { Units: [2, 5] });
        check("list: Ctrl picks one by one, and the next range starts there", Click(layout.Rows[4], 10.7, ListPick.Switch) is { Units: [1], How: ListPick.Switch, Twice: false } && Click(layout.Rows[2], 10.8, ListPick.Range) is { Units: [3, 4, 1] });
        check("list: a range from what is selected in the view", Click(layout.Rows[1], 10.9, ListPick.Range, 4) is { Units: [5, 3, 4] });
        check("list: a range of one is a click", Click(layout.Rows[3], 10.95, ListPick.Range, 4) is { Units: [4], How: ListPick.One });
        check("units: in and out of a selection", UnitGroups.Switched(new[] { 1, 2 }, 3).SequenceEqual(new[] { 1, 2, 3 }) && UnitGroups.Switched(new[] { 1, 2 }, 1).SequenceEqual(new[] { 2 }));
        check("list: the field takes the keys until one clicks elsewhere", Click(layout.Search, 11) == null && list.Typing && list.Click(all, Wide, Bar, 400, 400, 12) == null && !list.Typing);
        Click(layout.Filters[4], 13);
        var view = list.View(all, id => id == 1, Wide, Bar, (0, 0), 14);
        check("list: shows what is filtered, with counts", view.Rows is [{ Unit.Id: 1, On: true }] && view.Filters[0] == "All 5" && view.Filters[2] == "Soldiers 2" && view.Filter == 4);
        var many = Enumerable.Range(1, 60).Select(i => new ListedUnit(i, $"Unit {i:00}", "", UnitKind.Vehicle)).ToArray();
        list.Clear();
        list.Scroll(1000);
        view = list.View(many, _ => false, Wide, Bar, (0, 0), 15);
        check("list: scrolls to the last and not beyond", view.Rows[^1].Unit.Id == 60 && view.Rows.Count == ListLayout.Fits(Bar, 6));
        Click(layout.Handle, 16);
        view = list.View(all, _ => false, Wide, Bar, (0, 0), 20);
        check("list: slides away, the arrow stays", view.Out == 0 && ListLayout.Of(Wide, Bar, 0, 6, 5) is var away && away.Panel.X == Wide && away.Handle.X + away.Handle.Width == Wide);

        ListClick? Click(Box at, double now, ListPick how = ListPick.One, int? from = null) => list.Click(all, Wide, Bar, at.X + at.Width / 2, at.Y + at.Height / 2, now, null, how, from);
    }
}
