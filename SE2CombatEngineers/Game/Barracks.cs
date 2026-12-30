using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>The soldiers on the hotbar: what the selected building can train, and what a click on one does.</summary>
internal static class Barracks
{
    private static Design Tile(string name, string group) => new($"soldier:{name}", name, Array.Empty<BlockTally>(), 0, false,
        new Classification(name, false, true, Array.Empty<ReasonLine>(), group), default, null, () => System.Threading.Tasks.Task.FromResult<EntityBundle?>(null)) { Soldier = name };

    public static readonly IReadOnlyList<Design> Tiles = Army.Kinds.Select(k => Tile(k.Name, k.Group)).ToArray();

    /// <summary>The line below its name: how far the training is.</summary>
    public static string Title(Design soldier) => Army.InTraining(soldier.Soldier!, DebugMenu.Renegades, RtsView.SelectedAt) is (> 0 and var many, var next)
        ? RtsView.SelectedAt is { } at && UnitPower.DarkAt(at) ? UnitPower.Waits : Yard.Waiting(next, Seconds(soldier), many) : $"{(DebugMenu.Renegades ? "" : "1 person, ")}{Seconds(soldier):0} s";

    private static double Seconds(Design soldier) => Army.KindOf(soldier.Soldier!).Seconds(RtsView.Rules);

    /// <summary>What to know about them before one trains them.</summary>
    public static string About(Design soldier) => Army.KindOf(soldier.Soldier!).About;

    /// <summary>Why it can't be trained now, or null.</summary>
    public static string? Why(Design soldier)
    {
        if (!Hooks.Soldiers.On)
            return "Soldiers are switched off, see the log.";
        // The population at the top is ours; nobody counts the one of the renegades.
        if (DebugMenu.UnlockAll || DebugMenu.Renegades)
            return null;
        if (TopicOf(soldier.Soldier!) is { } topic && !Research.Knows(topic))
            return $"Not researched yet: {topic}.";
        if (RtsView.SelectedAt is { } at && UnitPower.DarkAt(at))
            return UnitPower.Why;
        return PopulationRules.TooFew(1, Economy.Now.Free);
    }

    /// <summary>What has to be researched before somebody can be trained, or null.</summary>
    public static string? TopicOf(string kind) => kind switch { Army.Rifleman => ResearchRules.Rifles, Army.Rocketeer => ResearchRules.Rockets, _ => null };

    private static volatile string? _wanted;

    /// <summary>Input step: the tile was clicked.</summary>
    public static void Order(Design soldier)
    {
        if (Why(soldier) is { } why)
            BuildTool.Say(why, 4);
        else
            _wanted = soldier.Soldier;
    }

    /// <summary>Input step: right click on the tile. The last one ordered is not trained after all, and goes home.</summary>
    public static void Cancel(Design soldier)
    {
        bool hostile = DebugMenu.Renegades;
        if (RtsView.SelectedAt is not { } home || !Army.Untrain(soldier.Soldier!, hostile, home))
        {
            BuildTool.Say($"No {Army.KindOf(soldier.Soldier!).Name.ToLowerInvariant()} is in training.", 3);
            return;
        }
        if (!DebugMenu.UnlockAll && !hostile)
            CentreLife.Call(-1);
        Census.Soon();
        BuildTool.Say($"One {soldier.Soldier} less in training.", 3);
    }

    /// <summary>World step: the place where they come out has to be looked up there.</summary>
    public static void World(ScannedGrid? building)
    {
        if (Interlocked.Exchange(ref _wanted, null) is not { } kind || building == null || GridScanner.Bounds(building.Entity) is not { } box)
            return;
        Vector3 up = RtsView.UpAt(box.Center);
        double half = Math.Max(box.HalfExtent.X, box.HalfExtent.Z);
        // Next to each other in front of it.
        bool hostile = DebugMenu.Renegades;
        int number = Army.InTraining(kind, hostile).Count + _made++ % 8;
        var front = box.Orientation.GetForward();
        Vector3D way = Vector3D.Normalize(Steering.Along(Vector3D.Zero, (Vector3D)front, (Vector3D)up)), aside = Vector3D.Cross(way, (Vector3D)up);
        Vector3D at = box.Center + way * (half + 4) + aside * ((number % 8 - 3.5) * 1.8);
        at = (RtsView.NaturalGround(at, up) ?? at) + (Vector3D)up * 0.3;
        if (!DebugMenu.UnlockAll && !hostile)
            CentreLife.Call(1);
        double seconds = Army.KindOf(kind).Seconds(RtsView.Rules);
        Vector3D home = building.Entity.Data.GetWorldTransform().Position;
        bool busy = Math.Max(Army.BusyUntil(home), Workshop.BusyUntil(home)) > RtsView.Now;
        Army.Train(kind, seconds, new WorldTransform(at, Quaternion.CreateFromForwardUp((Vector3)way, up)), hostile, home);
        Census.Soon();
        BuildTool.Say(busy ? $"{kind} is next: one at a time." : $"{kind} in training.", 3);
    }

    private static int _made;
}
