namespace SE2CombatEngineers.Game;

/// <summary>Everything the side one plays has, for the list at the right edge. Any thread.</summary>
internal static class Roster
{
    public static IReadOnlyList<ListedUnit> All()
    {
        bool renegades = DebugMenu.Renegades;
        var side = renegades ? Side.Hostile : Side.Yours;
        var list = new List<ListedUnit>();
        if (!renegades)
            list.Add(new(Army.CommanderId, RtsView.CommanderName, Detail("Commander", Army.CommanderDoing), UnitKind.Soldier));
        foreach (var p in Army.People)
            if (p.Side == side && p.Obeys)
                list.Add(new(p.Id, p.Name, Detail("On foot", p.Doing), UnitKind.Soldier));
        if (Hooks.Crafts.On)
            foreach (var s in Fleet.Ships)
                if (s.Side == side && !s.Category.Line)
                    list.Add(new(s.Id, s.Name == "" ? s.Category.Title : s.Name, s.Moves || s.Shoots ? Detail(s.Category.Title, s.Doing) : s.Category.Title, KindOf(s)));
        return list;
    }

    // A fight comes first: the line is short and cut off at its end.
    private static string Detail(string what, string doing) => doing is "" or "Waiting for orders" ? what
        : doing.StartsWith("Shooting", StringComparison.Ordinal) || doing.StartsWith("Attacking", StringComparison.Ordinal) ? $"{doing} - {char.ToLowerInvariant(what[0])}{what[1..]}"
        : $"{what} - {char.ToLowerInvariant(doing[0])}{doing[1..]}";

    private static UnitKind KindOf(Ship s) => !s.Moves ? UnitKind.Building : s.Drive switch
    {
        "Spacecraft" => UnitKind.Spacecraft, "Ion craft" => UnitKind.IonCraft, "Aircraft" => UnitKind.Aircraft, _ => UnitKind.Vehicle,
    };

    /// <summary>Where one of them is, or null when it is gone.</summary>
    public static Keen.VRage.Library.Mathematics.Vector3D? Where(int id) =>
        Army.People.FirstOrDefault(p => p.Id == id)?.At ?? Fleet.Ships.FirstOrDefault(s => s.Id == id)?.At;
}
