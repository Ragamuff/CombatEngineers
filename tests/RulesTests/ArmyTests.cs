using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>Several units at once, groups, sides and what a centre trains.</summary>
public static class ArmyTests
{
    public static void Run(Action<string, bool> check, RuleSettings rules)
    {
        Vector3D up = new(0, 1, 0), at = new(100, 5, 0);
        foreach (int count in new[] { 1, 2, 5, 12 })
        {
            var spots = Steering.Spread(at, up, new(1, 0.3, 0), count, 2.5);
            check($"spread {count}: everybody apart, at the height of the goal", spots.Length == count && spots.All(s => Math.Abs(s.Y - 5) < 1e-6)
                && spots.SelectMany((a, i) => spots.Skip(i + 1).Select(b => (a - b).Length())).All(d => d > 2.49));
            check($"spread {count}: the first at the goal, nobody far off", (spots[0] - at).Length() < 1e-6 && spots.All(s => (s - at).Length() < 12));
        }
        check("spread: ordered to where they are", Steering.Spread(at, up, Vector3D.Zero, 4, 2.5).All(s => double.IsFinite(s.X + s.Y + s.Z)));
        check("hop: near goals at once", Steering.Hop(Vector3D.Zero, at, up, 400) == at);
        check("hop: far goals in pieces", Math.Abs(Steering.Hop(Vector3D.Zero, new(3000, 0, 0), up, 400).X - 400) < 1e-6);

        foreach (var shape in UnitGroups.Shapes)
        {
            var stand = Steering.Places(shape, at, up, new(1, 0.3, 0), 30, 2.5);
            check($"formation {shape}: the first leads, nobody in somebody else's place", (stand[0] - at).Length() < 1e-9 && stand.All(p => p.X - at.X < 1e-6) && stand.SelectMany((a, i) => stand.Skip(i + 1).Select(b => (a - b).Length())).Min() > 2.4);
        }
        double Deep(Formation f) => Steering.Places(f, at, up, new(1, 0, 0), 10, 2.5).Max(p => at.X - p.X);
        check("formations: a line is flat, a file long, a column half of that", Deep(Formation.Line) < 1e-9 && Math.Abs(Deep(Formation.File) - 22.5) < 1e-6 && Math.Abs(Deep(Formation.Column) - 10) < 1e-6);

        Vector3D hill(Vector3D p) => new(p.X, p.X is > 100 and < 200 ? 40 : 0, p.Z);
        var level = Steering.Ahead(new(0, 12, 0), new(1000, 0, 0), up, p => new Vector3D(p.X, 0, p.Z), 0)!.Value;
        check("ahead: straight on over flat ground", Math.Abs(level.X - 60) < 1e-6 && Math.Abs(level.Y - Steering.Cruise) < 1e-6);
        check("ahead: up first from the ground", Steering.Ahead(Vector3D.Zero, new(1000, 0, 0), up, p => new Vector3D(p.X, 0, p.Z), 0) is { X: <= 12, Y: >= 12 });
        check("ahead: right above the goal in the end", (Steering.Ahead(new(995, 12, 0), new(1000, 0, 0), up, p => new Vector3D(p.X, 0, p.Z), 0)!.Value - new Vector3D(1000, 12, 0)).Length() < 1e-6);
        check("ahead: none in space", Steering.Ahead(Vector3D.Zero, new(1000, 0, 0), up, _ => null, 0) == null);
        Vector3D flier = Vector3D.Zero;
        double lowest = double.MaxValue;
        for (int i = 0; i < 4000 && Math.Abs(flier.X - 400) > 0.5; i++)
        {
            Vector3D step = Steering.Ahead(flier, new(400, 0, 0), up, p => hill(p), 0)!.Value - flier;
            flier += step * Math.Min(1, 20 / 60.0 / Math.Max(step.Length(), 1e-9));
            if (flier.X is > 20 and < 380)
                lowest = Math.Min(lowest, flier.Y - hill(flier).Y);
        }
        check("ahead: over a cliff and there", Math.Abs(flier.X - 400) <= 0.5 && lowest > 2);

        var route = new Route<string>(o => o.StartsWith('p'));
        check("route: the first starts at once", route.Add("a") && !route.Add("b") && !route.Add("c") && route.Now == "a" && route.Next.SequenceEqual(new[] { "b", "c" }));
        check("route: one after the other", route.Done() == "b" && route.Done() == "c" && route.Done() == null && route.Now == null && route.Next.Count == 0 && route.Done() == null);
        route.Set("p1", "p2");
        check("route: a patrol goes round", route.Done() == "p2" && route.Done() == "p1" && route.Next.SequenceEqual(new[] { "p2" }) && !route.Add("p3"));
        check("route: with a third place", new[] { route.Done(), route.Done(), route.Done(), route.Done() }.SequenceEqual(new[] { "p2", "p3", "p1", "p2" }));
        route.Set("a");
        check("route: a new order forgets the rest", route.Now == "a" && route.Next.Count == 0 && route.Done() == null);

        route.Set(null);
        check("route: a patrol comes back to where it started", route.Take("p1", false, last => "p:" + (last ?? "here")) && route.Next.SequenceEqual(new[] { "p:here" }) && !route.Take("p2", true, _ => "wrong") && route.Next.SequenceEqual(new[] { "p:here", "p2" }));
        check("route: a patrol after something else", route.Take("a", false, _ => "wrong") && route.Next.Count == 0 && !route.Take("p1", true, last => "p:" + last) && route.Next.SequenceEqual(new[] { "p1", "p:a" }));
        check("route: stop", route.Take(null, false, _ => "wrong") && route.Now == null && route.Next.Count == 0 && route.Take("b", true, _ => "wrong"));

        check("height: one step, and it ends somewhere", UnitButtons.Step(25, true) == 50 && UnitButtons.Step(25, false) == 10 && UnitButtons.Step(10, false) == 10 && UnitButtons.Step(3000, true) == 3000 && UnitButtons.Step(31.2, true) == 50 && UnitButtons.Step(31.2, false) == 25);
        check("buttons: only what fits the unit", UnitButtons.Of(false, false, true) is [(UnitAction.Stop, _, false), (UnitAction.Patrol, _, true)] && UnitButtons.Of(true, false, false).Count == 5 && UnitButtons.Of(false, true, false).Count == 4 && UnitButtons.Of(true, true, false).Count == 7);
        check("buttons: one Land button, lit and saying so while landed", UnitButtons.Of(true, false, false).Count(b => b.Action == UnitAction.Land) == 1 && !UnitButtons.Of(true, false, false).Any(b => b.Action == UnitAction.TakeOff) && UnitButtons.Of(true, false, false, flight: FlightMode.Land).Single(b => b.Action == UnitAction.Land) is (_, "Land", true)
            && UnitButtons.Of(true, false, false).Single(b => b.Action == UnitAction.Land) is (_, "Autoland", false) && UnitButtons.Of(true, false, false, flight: FlightMode.Hover).Single(b => b.Action == UnitAction.Land) is (_, "Hover", true));
        check("flip button: for crafts, lit when tipped over", !UnitButtons.Of(false, true, false).Any(b => b.Action == UnitAction.Flip) && UnitButtons.Of(false, true, false, flips: true, tipped: true).Single(b => b.Action == UnitAction.Flip) is (_, "Flip", true) && UnitButtons.Of(true, false, false, flips: true).Single(b => b.Action == UnitAction.Flip) is (_, _, false));
        check("flight button: Autoland, Land, Hover, Autoland", UnitButtons.Next(FlightMode.Autoland) == FlightMode.Land && UnitButtons.Next(FlightMode.Land) == FlightMode.Hover && UnitButtons.Next(FlightMode.Hover) == FlightMode.Autoland);
        var below = new Box(1000, 120, 420, 200);
        var (panel, places) = UnitButtons.Layout(below, 8);
        check("buttons: below the window, inside their panel, none overlap", panel.Y == 320 && panel.X + panel.Width == 1420 && places.All(b => b.X >= panel.X && b.X + b.Width <= panel.X + panel.Width && b.Y + b.Height <= panel.Y + panel.Height)
            && places.Select((b, i) => BarLayout.At(places, b.X + b.Width / 2, b.Y + b.Height / 2) == i).All(x => x));

        check("group: miners in one short line", UnitGroups.Doing(new[] { "Digging, 300 per minute. They carry 91", "", "On the way", "Digging, 300 per minute. They carry 9" }) == "2 x Digging, 300 per minute, On the way. They carry 100 together"
            && UnitGroups.Doing(new[] { "a", "b", "c", "d", "e", "f" }) == "a, b, c, d and 2 other things" && UnitGroups.Doing(Array.Empty<string>()) == "");
        UnitGroups.Clear();
        UnitGroups.Make(new[] { 1, 2, 3 });
        UnitGroups.Make(new[] { 4, 5 });
        check("groups: numbered", UnitGroups.All.Select(g => g.Number).SequenceEqual(new[] { 1, 2 }) && UnitGroups.Of(new[] { 3, 1, 2 })?.Number == 1 && UnitGroups.Of(new[] { 1, 2 }) == null);
        UnitGroups.Make(new[] { 3, 4, 5 });
        check("groups: nobody is in two, what is left of one disappears", UnitGroups.All.Count == 2 && UnitGroups.All.Sum(g => g.Units.Count) == 5 && UnitGroups.Of(new[] { 3, 4, 5 })?.Number == 2);
        check("groups: buttons", UnitGroups.Buttons(new[] { 1, 2 }) is { Action: "Dissolve group 1", Groups: [(_, true), (_, false)] } && UnitGroups.Buttons(new[] { 1, 2, 3 }).Action == "Make a group (3)"
            && UnitGroups.Buttons(new[] { 1 }).Action == null);
        UnitGroups.Keep(id => id > 2);
        check("groups: the dead leave", UnitGroups.All is [{ Number: 2 }]);
        UnitGroups.Dissolve(2);
        check("groups: dissolved", UnitGroups.All.Count == 0);
        UnitGroups.Make(new[] { 7, 8, 9 });
        UnitGroups.Form(1, Formation.Wedge);
        UnitGroups.Keep(id => id != 9);
        check("groups: keep their formation", UnitGroups.All is [{ Shape: Formation.Wedge, Units.Count: 2 }]);
        UnitGroups.Clear();
        var both = UnitGroups.Layout(800, 2, 6);
        check("groups: formations beside them", both.Count == 8 && both.Skip(2).All(b => b.X > both[0].X + both[0].Width) && both[7].Y == both[1].Y);
        var boxes = UnitGroups.Layout(800, 3);
        check("groups: above the bar, growing upwards", boxes[2].Y + boxes[2].Height == 800 - UnitGroups.Above && boxes[0].Y < boxes[1].Y && boxes[1].Y + boxes[1].Height < boxes[2].Y && UnitGroups.Layout(800, 0).Count == 0);

        var ways = new Retry();
        check("ways: asked for at once", ways.Ready(0));
        ways.Asked(10, true);
        check("ways: a moment after one was found", !ways.Ready(10.9) && ways.Ready(11));
        ways.Asked(20, false);
        ways.Asked(21, false);
        check("ways: later while there is none", !ways.Ready(22.9) && ways.Ready(23));
        for (int i = 0; i < 50; i++)
            ways.Asked(30, false);
        check("ways: but not for ever", ways.Ready(34) && !ways.Ready(33.9));
        ways.Reset();
        check("ways: a new order at once", ways.Ready(30));
        var timing = new Timing();
        timing.Add("step", 2);
        timing.Add("step", 20);
        timing.Count("woken");
        check("timing: average, longest and late ones", timing.Take() == "step 11.00 (20.0) late 1 of 2, woken 1" && timing.Take() == "");

        var drag = new DragBox();
        check("drag: a click is none", drag.Update(true, true, 50, 50) == null && drag.Update(false, true, 55, 52) == null && drag.Now == null && drag.Update(false, false, 55, 52) == null);
        drag.Update(true, true, 50, 50);
        drag.Update(false, true, 20, 90);
        check("drag: in any direction", drag.Now == new Box(20, 50, 30, 40));
        check("drag: done when let go, once", drag.Update(false, false, 20, 90) == new Box(20, 50, 30, 40) && drag.Now == null && drag.Update(false, false, 0, 0) == null);
        check("drag: not without starting on the view", drag.Update(false, true, 0, 0) == null && drag.Update(false, true, 90, 90) == null && drag.Now == null);

        var supplied = new[] { 0, 0.9, 0.5 };
        PopulationRules.Raise(supplied, 0.25);
        check("prosperity: raised, at most all", supplied.SequenceEqual(new[] { 0.25, 1, 0.75 }));
        check("power: says per what time", PopulationRules.Power(400) == "400 kW per minute");

        int rows = DebugMenu.Rows.Count;
        check("debug: names", DebugMenu.Rows.Any(r => r.Text == "Unlock all buildings/units, also unfinished") && rows == 12);
        DebugMenu.Switch(11);
        check("debug: attacks are only told about on demand", DebugMenu.TellsAttacks && DebugMenu.Rows[11].On == true);
        DebugMenu.Switch(11);
        check("debug: and not by default", !DebugMenu.TellsAttacks);
        string before = DebugMenu.Key;
        DebugMenu.Switch(6);
        check("debug: prosperity a quarter at a time", DebugMenu.Prosperity == 0.25 && DebugMenu.Key != before);
        for (int i = 0; i < 4; i++)
            DebugMenu.Switch(6);
        check("debug: and back to none", DebugMenu.Prosperity == 0 && DebugMenu.Key == before);
        DebugMenu.Switch(7);
        check("debug: the other side", DebugMenu.Renegades);
        DebugMenu.Switch(7);
        check("debug: and ours again", !DebugMenu.Renegades && DebugMenu.Key == before);
    }
}
