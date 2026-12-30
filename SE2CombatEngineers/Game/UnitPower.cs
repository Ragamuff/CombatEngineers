using Keen.VRage.Library.Mathematics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Which of the player's buildings that make people or crafts have no electricity. Those make nobody until they get some; only population centres do without.</summary>
internal static class UnitPower
{
    private const double Little = 0.05, Enough = 5; // kW

    private static Vector3D[] _dark = Array.Empty<Vector3D>(); // replaced as a whole

    /// <summary>What the panel and the hotbar say about one.</summary>
    public const string Why = "This building has no electricity: until it gets some, it makes nobody and nothing.", Waits = "Waits for electricity";

    /// <summary>Any thread. Whether the building there stands still.</summary>
    public static bool DarkAt(Vector3D home)
    {
        if (DebugMenu.UnlockAll)
            return false;
        foreach (var at in Volatile.Read(ref _dark))
            if (Cable.Near(at, home))
                return true;
        return false;
    }

    /// <summary>Server thread, after the cables.</summary>
    public static void Update(List<Counted> grids)
    {
        var dark = grids.Where(g => g.AsBuilding && g.Category.Complete && DesignGroups.MadeIn(g.Category) is { } made && made != DesignGroups.Topics && g.Category.Group != DesignGroups.Population && !Powered(g)).ToArray();
        var before = Volatile.Read(ref _dark);
        foreach (var g in dark)
            if (!before.Any(b => Cable.Near(b, g.At)))
                Log.Write($"\"{g.Grid.DisplayName}\" has no electricity and makes no units.");
        Volatile.Write(ref _dark, dark.Select(g => g.At).ToArray());
    }

    public static void Forget() => Volatile.Write(ref _dark, Array.Empty<Vector3D>());

    /// <summary>What its blocks get says it best. While they all rest: whether any of them lacks it, and what its net could give.</summary>
    private static bool Powered(Counted g)
    {
        if (Economy.Flow(g.Grid).Used > Little)
            return true;
        bool lacks = false;
        g.Grid.VisitAllBlocksWithComponent<PowerableBlockComponent>(b => lacks |= b.Enabled && !b.Supplied, includeSubgrids: false);
        return !lacks && Economy.Net(CableGrid.Net(g)).Could > Enough;
    }
}
