using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Locks the connectors of what was just placed to those they touch, and lets what hangs on its pistons, rotors
/// and hinges move: the game makes every part of a pasted station static, also those.
/// </summary>
internal static class Docking
{
    /// <summary>MechanicalBlockComponent.UpdateConnectionWithCounterpart: what the game does once it has agreed.</summary>
    public static MethodInfo? Join;

    private const int TicksBetween = 30, Tries = 10;
    private static readonly object Gate = new();
    private static readonly List<(Vector3D At, int Left)> Placed = new(); // under Gate
    private static int _ticks, _waited;
    private static Session? _loosened; // whose buildings were loosened already

    /// <summary>Any thread. A building has just been placed with its origin here.</summary>
    public static void OnPlaced(Vector3D at)
    {
        lock (Gate) Placed.Add((at, Tries));
    }

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
        {
            if (Sessions.Server == null)
                _loosened = null;
            return;
        }
        if (++_ticks % TicksBetween != 0)
            return;
        if (!ReferenceEquals(_loosened, server) && ++_waited > 20) // ten seconds, so that everything is there
        {
            (_loosened, _waited) = (server, 0);
            if (FactoryWorld.IsOurs(server))
                LoosenAll(server);
        }
        (Vector3D At, int Left)[] placed;
        lock (Gate)
        {
            if (Placed.Count == 0)
                return;
            placed = Placed.ToArray();
            Placed.Clear();
            Placed.AddRange(placed.Where(p => p.Left > 1).Select(p => (p.At, p.Left - 1)));
        }
        var grids = server.GetEntitiesOfType<CubeGridComponent>().ToArray();
        foreach (var entity in grids)
        {
            Vector3D at = entity.Data.GetWorldTransform().Position;
            if (!placed.Any(p => (p.At - at).LengthSquared() < 0.01))
                continue;
            Loosen(entity, entity);
            var mine = Connectors(entity);
            if (mine.Count == 0)
                continue;
            foreach (var other in grids)
            {
                if (ReferenceEquals(other, entity) || (other.Data.GetWorldTransform().Position - at).Length() > 500)
                    continue;
                foreach (var their in Connectors(other))
                    foreach (var own in mine)
                        if (Touch(own, their))
                            Lock(own, their);
            }
        }
    }

    private static List<ConnectorComponent> Connectors(Entity entity)
    {
        var found = new List<ConnectorComponent>();
        if (GridScanner.Alive(entity) && entity.TryGet<CubeGridComponent>() is { GridClosing: false } grid)
            grid.VisitAllBlocksWithComponent<ConnectorComponent>(c =>
            {
                if (!c.IsConnected && c.ConnectedEntity == null && c.Entity.TryGet<PowerableBlockComponent>() is { Functional: true, Enabled: true })
                    found.Add(c);
            }, includeSubgrids: false);
        return found;
    }

    private static bool Touch(ConnectorComponent a, ConnectorComponent b) =>
        !a.IsConnected && !b.IsConnected && a.IsAllowedCounterpart(b) && a.HasAllPivotFractures() && b.HasAllPivotFractures() && a.IsAlignedWellEnoughToConnectWith(b);

    private static void Lock(ConnectorComponent a, ConnectorComponent b)
    {
        // The game refuses a second way between two grids. A building with a solid and a liquid line needs one.
        bool done = a.TryConnect(b);
        if (!done && Join != null)
        {
            Join.Invoke(a, new object[] { (Keen.VRage.Multiplayer.Replications.FailureStrategies.NullOnAnyReplicationFail<Entity>)b.Entity });
            done = true;
        }
        Log.Write($"Connectors locked: {done}.");
    }

    /// <summary>
    /// What hangs on pistons, rotors and hinges of a building moves again. Only along those, not along
    /// connectors: another building that is docked stays where it is.
    /// </summary>
    /// <param name="main">The part that stands; null: the biggest one.</param>
    /// <param name="seen">Gets every part of it.</param>
    private static void Loosen(Entity start, Entity? main, HashSet<Entity>? seen = null)
    {
        var parts = Parts(start, seen);
        if (parts.Count < 2)
            return;
        main ??= parts.MaxBy(p => p.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount ?? 0);
        foreach (var part in parts)
            if (!ReferenceEquals(part, main) && part.TryGet<GridPhysicsComponent>() is { GridMotionType: BodyArgs.Motion.Static } physics)
            {
                physics.SetGridMotion(isStatic: false);
                Log.Write("A moving part of a building can move now.");
            }
    }

    /// <summary>Server thread. A grid and what turns or slides on it, with pistons, rotors and hinges. Not what is docked with connectors.</summary>
    public static List<Entity> Parts(Entity start, HashSet<Entity>? seen = null)
    {
        seen ??= new HashSet<Entity>();
        var parts = new List<Entity> { start };
        seen.Add(start);
        for (int i = 0; i < parts.Count && parts.Count < 64; i++)
        {
            if (parts[i].TryGet<CubeGridComponent>() is not { GridClosing: false } blocks)
                continue;
            var found = new List<Entity>();
            blocks.VisitAllBlocksWithComponent<MechanicalBlockComponent>(m =>
            {
                if (m is not ConnectorComponent && m.IsConnected && m.ConnectedEntity?.TryGet<CubeBlockComponent>()?.Grid?.Entity is { } other)
                    found.Add(other);
            }, includeSubgrids: false);
            foreach (var other in found)
                if (seen.Add(other))
                    parts.Add(other);
        }
        return parts;
    }

    /// <summary>Buildings that were placed before: all of them once, a while after the world is loaded.</summary>
    private static void LoosenAll(Session server)
    {
        var seen = new HashSet<Entity>();
        foreach (var grid in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
            if (!seen.Contains(grid) && GridScanner.Fixed(grid))
                Loosen(grid, null, seen);
    }
}
