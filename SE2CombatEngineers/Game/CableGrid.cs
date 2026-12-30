using System.Reflection;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Lets electricity flow through cables. The game shares it out over all grids that are docked to each other;
/// here the cabled ones are added to that, so consumers, batteries and generators need nothing new.
/// </summary>
internal static class CableGrid
{
    /// <summary>ResourceDistributorComponent.ConveyorLinkingChanged: shares everything out anew.</summary>
    public static MethodInfo? Recount;

    private static readonly Guid Electricity = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    private const int PassesUntilGone = 30; // a minute

    // Replaced as a whole. The game asks from its own jobs on the server side.
    private static volatile Dictionary<ConveyorSystemComponent, ConveyorSystemComponent[]> _links = new();
    [ThreadStatic] private static bool _asking;

    private static volatile Cable[] _live = Array.Empty<Cable>();
    private static readonly Dictionary<Cable, int> Missing = new(); // server thread

    /// <summary>The cables with a power connector at both ends, to be drawn.</summary>
    public static Cable[] Live => _live;

    public static void Forget()
    {
        _links = new();
        _live = Array.Empty<Cable>();
        Missing.Clear();
    }

    /// <summary>Server thread.</summary>
    public static void Update(List<Counted> grids)
    {
        var links = new Dictionary<ConveyorSystemComponent, HashSet<ConveyorSystemComponent>>();
        var live = new List<Cable>();
        var gone = new List<Cable>();
        var all = WorldState.Cables;
        foreach (var cable in all)
        {
            if (Holder(grids, cable.A) is not { } a || Holder(grids, cable.B) is not { } b || ReferenceEquals(a, b))
            {
                // Taking back a deletion brings the cable back, for a while.
                Missing[cable] = Missing.GetValueOrDefault(cable) + 1;
                if (Missing[cable] > PassesUntilGone)
                    gone.Add(cable);
                continue;
            }
            Missing.Remove(cable);
            live.Add(cable);
            if (a.Entity.TryGet<ConveyorSystemComponent>() is { } one && b.Entity.TryGet<ConveyorSystemComponent>() is { } two)
            {
                Of(one).Add(two);
                Of(two).Add(one);
            }
        }
        foreach (var left in Missing.Keys.Where(c => gone.Contains(c) || !all.Contains(c)).ToList())
            Missing.Remove(left);
        if (gone.Count > 0)
            WorldState.Change(cables => cables.Except(gone).ToArray());
        _live = live.ToArray();

        var before = _links;
        var changed = before.Keys.Union(links.Keys).Where(s => !(before.TryGetValue(s, out var was) && links.TryGetValue(s, out var now) && now.SetEquals(was))).ToList();
        if (changed.Count == 0)
            return;
        _links = links.ToDictionary(l => l.Key, l => l.Value.ToArray());
        foreach (var system in changed)
            if (GridScanner.Alive(system.Entity) && system.Entity.TryGet<ResourceDistributorComponent>() is { } distributor)
                Recount!.Invoke(distributor, null);
        Log.Write($"Cables: {live.Count} of {all.Length} carry electricity between {links.Count} grids.");

        HashSet<ConveyorSystemComponent> Of(ConveyorSystemComponent system) => links.TryGetValue(system, out var set) ? set : links[system] = new();
    }

    /// <summary>Server thread. Whether anything that is joined to this grid, or the grid itself, makes electricity. Batteries only keep it.</summary>
    public static bool HasGenerator(Counted grid)
    {
        return Net(grid).Any(Economy.CanMake);
    }

    /// <summary>Server thread. All grids that share electricity with this one, itself first.</summary>
    public static List<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent> Net(Counted grid)
    {
        var net = new List<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent> { grid.Grid };
        if (grid.Entity.TryGet<ConveyorSystemComponent>() is not { } system
            || !Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceTypeDefinition>(Electricity, out var resource))
            return net;
        // Asked like the game does, so the cables are in it.
        var joined = new HashSet<ConveyorSystemComponent>();
        system.ConveyorGroupConnections.GetConnectedSystems(system, new IConveyorGroupConnections.LinkFilterArgs(resource), joined);
        foreach (var one in joined)
            if (!ReferenceEquals(one, system) && GridScanner.Alive(one.Entity) && one.Entity.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>() is { } other)
                net.Add(other);
        return net;
    }

    private static Counted? Holder(List<Counted> grids, Vector3D tip) => grids.Find(g => g.Tips.Any(t => Cable.Near(t.At, tip)));

    /// <summary>
    /// After the game gathered the grids joined to one for electricity. In our world electricity does not go through
    /// connectors, so buildings joined by conveyors keep their own; only rotors, pistons and the like, and cables, join it.
    /// Then adds what is cabled to them.
    /// </summary>
    public static void OnGathered(ConveyorSystemComponent system, IConveyorGroupConnections.LinkFilterArgs args, HashSet<ConveyorSystemComponent> results)
    {
        var links = _links;
        bool apart = FactoryWorld.LoadingOurs;
        if (_asking || (links.Count == 0 && !apart) || args.RequiredResource is not { Guid: var guid } resource || guid != Electricity)
            return;
        _asking = true;
        try
        {
            if (apart)
            {
                results.Clear();
                Gather(system, resource, results);
            }
            var open = new Queue<ConveyorSystemComponent>(results);
            var docked = new HashSet<ConveyorSystemComponent>();
            while (open.TryDequeue(out var one_))
            {
                if (!links.TryGetValue(one_, out var others))
                    continue;
                foreach (var other in others)
                {
                    if (results.Contains(other) || !GridScanner.Alive(other.Entity))
                        continue;
                    docked.Clear();
                    if (apart)
                        Gather(other, resource, docked);
                    else
                        other.ConveyorGroupConnections.GetConnectedSystems(other, args, docked);
                    foreach (var one in docked)
                        if (results.Add(one))
                            open.Enqueue(one);
                }
            }
        }
        finally { _asking = false; }
    }

    /// <summary>Server thread. The grids that share electricity with this one without cables: joined by rotors, pistons and the like, not by connectors.</summary>
    public static HashSet<ConveyorSystemComponent>? Joined(Keen.VRage.DCS.Components.Entity grid)
    {
        if (grid.TryGet<ConveyorSystemComponent>() is not { } system
            || !Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceTypeDefinition>(Electricity, out var resource))
            return null;
        var into = new HashSet<ConveyorSystemComponent>();
        Gather(system, resource, into);
        return into;
    }

    /// <summary>Like the game gathers joined grids, but not through connectors.</summary>
    private static void Gather(ConveyorSystemComponent from, Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceTypeDefinition resource, HashSet<ConveyorSystemComponent> into)
    {
        var open = new Stack<ConveyorSystemComponent>();
        open.Push(from);
        while (open.TryPop(out var system))
        {
            if (!into.Add(system))
                continue;
            foreach (var (local, _, foreign) in system.ConveyorGraph.Links)
                if (!into.Contains(foreign) && system.DoesLinkAllowResource(local, resource) && !ByConnector(system, local))
                    open.Push(foreign);
        }
    }

    private static bool ByConnector(ConveyorSystemComponent system, int node) => ConnectorAt(system, node) != null;

    /// <summary>Server thread. The name of the connector block at this end of a link, null if something else holds the two together, like a piston.</summary>
    public static string? ConnectorAt(ConveyorSystemComponent system, int node)
    {
        try
        {
            return system.Entity.Scene is { } scene
                && Keen.VRage.DCS.Components.Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(scene, system.ConveyorGraph.GetNode(node).Owner)) is { } block
                && block.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent>() != null ? (string?)block.TryGet<CubeBlockComponent>()?.Definition.UIData.Name ?? "" : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ client scene

    private const int Pieces = 18;
    private const double Shown = 1500, Thick = 0.0825;
    private static readonly ColorSRGB Black = new(0.01f, 0.01f, 0.012f, 1f);

    /// <summary>World step, also outside the command view.</summary>
    public static void Draw(UI3DSessionComponent ui)
    {
        foreach (var cable in _live)
            Draw(ui, cable, Black);
    }

    public static void Draw(UI3DSessionComponent ui, Cable cable, ColorSRGB color)
    {
        Vector3D eye = ui.CameraTransform;
        if (((cable.A + cable.B) / 2 - eye).Length() > Shown)
            return;
        var points = cable.Hang(RtsView.UpAt(cable.A), Pieces);
        for (int i = 0; i < Pieces; i++)
        {
            Vector3D a = points[i] - eye, b = points[i + 1] - eye;
            Vector3D side = Vector3D.Cross(b - a, a + b);
            double length = side.Length(), far = ((a + b) / 2).Length();
            if (length < 1e-9)
                continue;
            // Never thinner than about a pixel, or it would flicker far away.
            double half = Math.Max(Thick, far * 0.0021);
            ui.DrawLine((Vector3)a, color, (Vector3)b, color, (Vector3)(side * (half / length)));
        }
    }
}
