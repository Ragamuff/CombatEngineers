using SE2CombatEngineers;

/// <summary>The lobby, the three sides and how big attacks are.</summary>
static class LobbyTests
{
    /// <summary>The folder of the plugin's own files.</summary>
    private static string Source([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "SE2CombatEngineers");

    public static void Run(Action<string, bool> check)
    {
        var seats = new LobbySeats();
        check("lobby: begins with the player on blue, one computer on red, locals and normal", seats.Result == new Setup(false, 1, 0, 1, true, Renegades: true));
        seats.Turn(true, 1);
        seats.Turn(true, 2);
        seats.Turn(false, 3);
        check("lobby: computers are counted for each side", seats.Result is { Enemies: 3, Allies: 1, Red: false });
        seats.Turn(false, 0);
        check("lobby: a click does not send the player away", seats[false, 0] == Seat.Player);
        seats.Sit(true, 0);
        check("lobby: sitting down on the other side swaps places", seats[true, 0] == Seat.Player && seats[false, 0] == Seat.Computer && seats.Result is { Red: true, Enemies: 2, Allies: 2 });
        seats.Turn(true, 1);
        check("lobby: a second click closes the place again", seats[true, 1] == Seat.Closed && seats.Result.Allies == 1);
        foreach (var setup in new[] { Setup.First, new Setup(true, 3, 3, 4, false, Renegades: true), new Setup(false, 0, 1, 0, true, Renegades: true) })
            check($"lobby: opens again with what was chosen last, {setup}", new LobbySeats(setup).Result == setup);

        var messages = Enumerable.Range(0, 30).Select(i => (Yellow: Taunts.Of(Team.Locals, i), Red: Taunts.Of(Team.Enemy, i))).ToArray();
        check("messages: the first two of each side", messages[0] == ("We know where they are now, we are coming for you", "Finally got enough steel plates, so I'm coming for you!")
            && messages[1] == ("My guys haven't come back with loot? I'm sending more!", "You should have braked!"));
        check("messages: those two only once, never the same twice in a row", messages.Skip(2).All(m => !messages.Take(2).Any(f => f.Yellow == m.Yellow || f.Red == m.Red)) && messages.Zip(messages.Skip(1)).All(p => p.First.Yellow != p.Second.Yellow && p.First.Red != p.Second.Red));
        var usual = new RuleSettings();
        check("attacks: the main enemy never comes in the first hour, however hard it is", Setup.Levels.All(l => OpponentRules.FirstMinutes(usual, true, l.Pause) >= 60) && OpponentRules.FirstMinutes(usual, false, 2) == 20);

        string written = File.ReadAllText(Path.Combine(Source(), "Tutorial.txt"));
        var asked = new HashSet<string>();
        var guide = Tutorial.Parse(written, id => { asked.Add(id); return "F1"; });
        check("tutorial: chapters with text, short enough names", guide.Count >= 5 && guide.All(c => c.Lines.Count > 0 && c.Title.Length <= 22) && !guide.SelectMany(c => c.Lines).Any(l => l.Contains('{')));
        check("tutorial: asks only for keys there are", asked.IsSubsetOf(new[] { "rts-view", "hints", "center", "ores", "snap", "editor", "tutorial" }));
        check("tutorial: what stands above the first chapter is left out", !guide.SelectMany(c => c.Lines).Any(l => l.Contains("next build")));
        foreach (var (wide, high) in new[] { (1280.0, 720.0), (1920.0, 1080.0), (3440.0, 1440.0) })
        {
            var at = TutorialLayout.Of(wide, high, guide.Count);
            bool Inside(Box b) => b.X >= at.Panel.X && b.Y >= at.Panel.Y && b.X + b.Width <= at.Panel.X + at.Panel.Width && b.Y + b.Height <= at.Panel.Y + at.Panel.Height;
            check($"tutorial: everything fits on {wide} x {high}", at.Chapters.Concat(new[] { at.Text, at.Back, at.Next, at.Close }).All(Inside) && at.Text.Height > 350 && at.Panel.Y >= 0);
        }

        check("sides: the locals fight both, nobody fights the neutral ones", SideText.Foes(Side.Yours, Side.Locals) && SideText.Foes(Side.Hostile, Side.Locals) && SideText.Foes(Side.Yours, Side.Hostile)
            && !SideText.Foes(Side.Yours, Side.Neutral) && !SideText.Foes(Side.Locals, Side.Locals));
        foreach (var team in Team.All)
            check($"sides: there and back, {team.Index}", SideText.TeamOf(team.Side) == team);
        check("sides: the locals are not ours to command, what is nobody's is", !SideText.Belongs(Side.Locals, Team.Yours) && !SideText.Belongs(Side.Hostile, Team.Yours) && SideText.Belongs(Side.Unknown, Team.Yours) && !SideText.Belongs(Side.Locals, true) && SideText.Belongs(Side.Hostile, true));
        check("sides: a bool is the main enemy or the player", (Team)true == Team.Enemy && (Team)false == Team.Yours && Team.Locals && !Team.Yours);
        check("sides: Miro leads blue and Ivan red", SideText.Commander(Team.Yours) == "Miro Sokol" && SideText.Commander(Team.Enemy) == "Ivan Sokol");
        SideText.PlayerRed = true;
        check("sides: and the other way round when the player is red", SideText.Commander(Team.Yours) == "Ivan Sokol" && SideText.Commander(Team.Enemy) == "Miro Sokol" && SideText.NameOf(Team.Locals) == "Locals");
        SideText.PlayerRed = false;

        check("attacks: normal is as it was", new Troop(4, 2, 1).Times(1, 70) == new Troop(4, 2, 1) && Setup.First.SizeOf(Team.Enemy) == 1);
        check("attacks: brutal is bigger, easy smaller", new Troop(10, 10, 0).Times(1.8, 70) == new Troop(18, 18, 0) && new Troop(10, 0, 0).Times(0.6, 70).Count == 6);
        check("attacks: never more than allowed", new Troop(30, 30, 30).Times(2, 40).Count <= 41 && default(Troop).Times(2, 40).Count == 0);
        check("attacks: further computers make them bigger, not those of the locals", new Setup(false, 1, 0, 3, true) is var three && three.SizeOf(Team.Enemy) == 2 && three.SizeOf(Team.Locals) == 0.9);
        check("attacks: on normal the locals wait longer than they did, and send a tenth less", Setup.First.PauseOf(Team.Locals) == 2.691 && Setup.First.PauseOf(Team.Enemy) == 1.38 && new Troop(20, 0, 0).Times(Setup.First.SizeOf(Team.Locals), 70).Count == 18);
        check("sides: old worlds keep the renegades on the main enemy's side", !Setup.Usual.Renegades && System.Text.Json.JsonSerializer.Deserialize<Setup>("{\"Red\":false,\"Level\":1,\"Allies\":0,\"Enemies\":1,\"Locals\":true}") is { Locals: true, Renegades: false, Near: false });
        check("attacks: worlds from before the lobby have one enemy nearby", Setup.Usual is { Near: true, Locals: false } && Setup.Usual.Has(Team.Enemy) && !Setup.Usual.Has(Team.Locals));
    }
}
