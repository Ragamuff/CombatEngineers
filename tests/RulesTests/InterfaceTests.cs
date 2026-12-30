using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>Sliding bars, typing, menus, writing on screens, conveyors inside a building, and the commander's steering.</summary>
internal static class InterfaceTests
{
    public static void Run(RuleSettings rules, Action<string, bool> True)
    {
        var slide = new BarSlide();
        slide.Update(10);
        slide.Switch();
        double half = slide.Update(10.09);
        True("slide: goes down and comes back", slide.Update(10) >= 0 && half is > 0.3 and < 0.7 && slide.Update(11) == 0 && !slide.Open);
        slide.Switch();
        slide.Update(11.1);
        True("slide: up again", slide.Update(12) == 1);
        BarLayout up = BarLayout.Of(1920, 1080, 12, 12, 3), down = BarLayout.Of(1920, 1080, 12, 12, 3, 0);
        True("slide: the arrow stays on screen, the bar does not", down.Panel.Y >= 1080 && down.Handle.Y + down.Handle.Height <= 1080 && up.Handle.Y < up.Panel.Y && down.Covers(down.Handle.X + 2, down.Handle.Y + 2));

        var line = TextLine.Of("Drill").Moved(-2).Typed('x');
        True("text: types in the middle", line.Text == "Drixll" && line.Back().Text == "Drill" && line.Delete().Text == "Drixl" && line.Shown == "Drix|ll");
        True("text: ends hold", TextLine.Of("ab").Moved(9).Caret == 2 && TextLine.Of("ab").Moved(-9).Back().Text == "ab" && TextLine.Of("ab").Delete().Text == "ab");
        double[] edges = { 0, 10, 20, 22, 32 }; // "ab|c"
        var abc = new TextLine("abc", 2);
        True("text: click puts the caret there", abc.Clicked(1, edges).Caret == 0 && abc.Clicked(11, edges).Caret == 1 && abc.Clicked(99, edges).Caret == 3 && abc.Clicked(0, null).Caret == 3);

        foreach (double width in new[] { 1280.0, 1920, 3440 })
            for (int open = 0; open < GridRules.Targets.Count; open++)
            {
                var menus = TargetLayout.Of(width, GridRules.Targets.Count + 1, open, GridRules.Targets[open].Targets.Count);
                True($"target {width} {open}: on screen and not overlapping", menus.Panel.X >= 0 && menus.List.X >= 0 && menus.List.X + menus.List.Width <= width && menus.Menus.Zip(menus.Menus.Skip(1)).All(m => m.First.X + m.First.Width < m.Second.X)
                    && menus.Options.All(o => menus.Covers(o.X + 1, o.Y + 1)));
            }
        True("texts: every block reads as something", BlockCopies.All.All(b => ModeTexts.All.ContainsKey(b.Name) && ModeTexts.All.ContainsKey(BlockCopies.DescriptionOf(b))) && ModeTexts.All[GridRules.SteamGenerator] == "Steam generator");
        True("tabs: moved blocks", BlockTabs.Moved("Connector") == "LogisticsCategoryName" && BlockTabs.Moved(GridRules.SteamGenerator) == "EnergyCategoryName" && BlockTabs.Moved("Bed") == null);

        foreach (string text in new[] { "CLONING\nMACHINE", "BIG\nCLONING\nMACHINE", "STORAGE\nMANAGER" })
        {
            var strokes = StrokeText.Lines(text, 0.8, 0.5);
            True("screen: the text fits and every letter is drawn", strokes.Count > 30 && strokes.All(s => Math.Max(Math.Abs(s.X1), Math.Abs(s.X2)) < 0.401 && Math.Max(Math.Abs(s.Y1), Math.Abs(s.Y2)) < 0.251 && (s.X1, s.Y1) != (s.X2, s.Y2))
                && text.Distinct().Where(c => c != '\n').All(c => StrokeText.Lines(c.ToString(), 1, 1).Count > 0));
        }

        // Container 0, conveyor 1, connector 2 in a row; a liquid pair that does not touch.
        Vector3D x = new(1, 0, 0);
        Opening O(int block, double at, int dir) => new(block, new Vector3D(at, 0, 0), x * dir, 0.5);
        string[] names = { "CargoContainer", "ConveyorStraight", "Connector", "Liquid container", "Liquid connector" };
        var links = PipeNet.Of(names, new[] { O(0, 1, 1), O(1, 1, -1), O(1, 2, 1), O(2, 2, -1), O(3, 10, 1), O(4, 12, -1) });
        True("conveyors: joined and not joined", links.Solid && !links.Liquid);
        True("conveyors: a gap is seen", !PipeNet.Of(names, new[] { O(0, 1, 1), O(1, 1, -1), O(1, 2, 1), O(2, 3, -1) }).Solid);
        // A drill next to the container, and one alone.
        string[] mine = { "CargoContainer", "ConveyorStraight", "Connector", "ToolDrill", "ToolDrill" };
        var dug = PipeNet.Of(mine, new[] { O(0, 1, 1), O(1, 1, -1), O(1, 2, 1), O(2, 2, -1), O(3, 0, 1), O(0, 0, -1) });
        True("conveyors: every drill has to be joined", dug.Dig == false && PipeNet.Of(mine[..4], new[] { O(0, 1, 1), O(1, 1, -1), O(1, 2, 1), O(2, 2, -1), O(3, 0, 1), O(0, 0, -1) }).Dig);
        // A storage manager with cargo at 1 and 2 and liquids at 0 and -1; then the liquid container on its yellow side.
        string[] kept = { "Storage manager", "CargoContainer", "Connector", "Liquid container", "Liquid connector" };
        Opening S(int block, double at, int dir, double wide) => new(block, new Vector3D(at, 0, 0), x * dir, wide);
        var both = PipeNet.Of(kept, new[] { S(0, 1, 1, 1.5), S(1, 1, -1, 1.5), S(1, 2, 1, 1.5), S(2, 2, -1, 1.5), S(0, 0, -1, 1.515), S(3, 0, 1, 1.515), S(3, -1, -1, 1.515), S(4, -1, 1, 1.515) });
        True("manager: joined on both sides", both is { Dry: true, Wet: true });
        var turned = PipeNet.Of(kept, new[] { S(0, 1, 1, 1.5), S(1, 1, -1, 1.5), S(1, 2, 1, 1.5), S(2, 2, -1, 1.5), S(0, 0, -1, 1.5), S(3, 0, 1, 1.5), S(3, -1, -1, 1.515), S(4, -1, 1, 1.515) });
        True("manager: liquids only count on the blue side", turned is { Dry: true, Wet: false, Liquid: true });
        True("manager: alone it is not joined, and without one there is nothing to join", PipeNet.Of(kept[..1], new[] { S(0, 1, 1, 1.5) }) is { Dry: false, Wet: false } && links is { Dry: true, Wet: true });
        True("conveyors: no boiler, nothing to join", links.Boil && links.Dig);
        // A drill's small opening right on a container's large one, and a solid one on a liquid one.
        Opening W(int block, double at, int dir, double width) => new(block, new Vector3D(at, 0, 0), x * dir, width);
        // A yellow opening with a blue one in the same place, a blue one that is joined and a free one.
        var frames = PipeNet.FreeLiquid(new[] { S(0, 1, 1, 1.5), S(0, 1, 1, 1.515), S(1, 1, -1, 1.5), S(2, 5, 1, 1.515), S(3, 5, -1, 1.515), S(4, 8, 1, 1.515), S(5, 8, 1, 1.5) });
        True("frames: blue only where a liquid opening is free", frames.Length == 1 && frames[0].Block == 4);
        True("reactor: has to be joined on both sides", PipeNet.Of(new[] { GridRules.ContainerReactor }, new[] { S(0, 1, 1, 1.5) }) is { Dry: false, Wet: false } && PipeNet.Of(new[] { GridRules.BigReactor }, new[] { S(0, 1, 1, 1.5) }) is { Dry: false, Wet: false });
        True("conveyors: small joins large of the same kind", PipeNet.Of(mine[..4], new[] { W(3, 0, 1, 0.5), W(0, 0, -1, 1.5), W(0, 1, 1, 1.5), W(2, 1, -1, 1.5) }).Dig);
        True("conveyors: solid never joins liquid", !PipeNet.Of(mine[..4], new[] { W(3, 0, 1, 0.5), W(0, 0, -1, 1.515), W(0, 1, 1, 1.5), W(2, 1, -1, 1.5) }).Dig
            && !PipeNet.Of(mine[..4], new[] { W(3, 0, 1, 1.5), W(0, 0, -1, 0.505), W(0, 1, 1, 1.5), W(2, 1, -1, 1.5) }).Dig);

        Steer(True);
    }

    /// <summary>Plays the commander's legs and jetpack and looks whether they arrive.</summary>
    private static void Steer(Action<string, bool> True)
    {
        Vector3D up = new(0, 1, 0);
        True("steer: turns the short way", Steering.Turn(new(1, 0, 0), up, new(0, 0, -1)) > 1.5 && Steering.Turn(new(-1, 0, 0), up, new(0, 0, -1)) < -1.5 && Steering.Turn(new(0, 0, -5), up, new(0, 0, -1)) == 0);
        foreach (var goal in new[] { new Vector3D(40, 0, 10), new Vector3D(0, 0, 60), new Vector3D(-30, 0, -5) })
        {
            Vector3D at = Vector3D.Zero, forward = new(0, 0, -1);
            int steps = 0;
            bool walks = false;
            while (Steering.Along(at, goal, up).Length() > 2 && steps++ < 2000)
            {
                var s = Steering.Walk(Steering.Along(at, goal, up), up, forward, walks);
                walks = s.Forward > 0;
                forward = Turned(forward, up, s.Turn);
                at += forward * (s.Forward * 6 / 60);
            }
            True($"steer: walks to {goal}", steps < 1200);
        }
        {
            Vector3D at = Vector3D.Zero, forward = new(0, 0, -1), speed = Vector3D.Zero, goal = new(500, 0, 300);
            double highest = 0;
            int steps = 0;
            bool landed = false;
            while (steps++ < 60 * 90 && !landed)
            {
                Vector3D way = Steering.Along(at, goal, up);
                bool land = way.Length() < 2;
                Vector3D to = land ? new Vector3D(at.X, 0.3, at.Z) : Steering.Ahead(at, goal, up, p => new Vector3D(p.X, 0, p.Z), 0)!.Value, go = to - at;
                Vector3D wanted = go / Math.Max(go.Length(), 1e-6) * Math.Min(20, Math.Sqrt(8 * go.Length()));
                var s = Steering.Fly(wanted, way, up, forward, Vector3D.Cross(forward, up), up);
                // The jetpack brings them to the speed the stick asks for.
                Vector3D change = (Vector3D.Cross(forward, up) * s.Right + up * s.Up + forward * s.Forward) * 20 - speed;
                forward = Turned(forward, up, s.Turn);
                speed += change * Math.Min(1, 12.0 / 60 / Math.Max(change.Length(), 1e-9));
                at += speed / 60;
                highest = Math.Max(highest, at.Y);
                landed = land && at.Y < 1.5;
            }
            // What is pressed arrives some steps later, and the jetpack turns further than told.
            foreach (int late in new[] { 0, 1, 2, 4, 6 })
            {
                Vector3D look = new(0, 0, -1), aim = new(1, 0, 0.5);
                var pressed = new Queue<float>(Enumerable.Repeat(0f, late));
                double left = 0, over = 0;
                for (int i = 0; i < 180; i++)
                {
                    pressed.Enqueue(Steering.Fly(aim * 20, aim * 20, up, look, Vector3D.Cross(look, up), up).Turn);
                    look = Turned(look, up, (float)(pressed.Dequeue() * Steering.JetpackTurn));
                    left = Steering.Turn(aim, up, look);
                    over = Math.Max(over, -left);
                }
                True($"steer: flies without swinging from side to side, {late} steps late (past it by {over * 180 / Math.PI:0.0} degrees)", Math.Abs(left) < 0.002 && over < 0.12);
            }
            True("steer: flies there, not too high, and lands softly", landed && highest < Steering.Cruise * 2 && speed.Length() < 4 && at.Y > -0.5);
        }
    }

    // To the right is positive, as in the game.
    private static Vector3D Turned(Vector3D forward, Vector3D up, double angle) => forward * Math.Cos(angle) + Vector3D.Cross(forward, up) * Math.Sin(angle);
}
