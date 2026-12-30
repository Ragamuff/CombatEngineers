using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
using Keen.Game2.Simulation.GameSystems.UndoRedo.UndoableActions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The debug menu's Delete. The game's own removes the whole ship, and that is also everything docked to it by connectors:
/// a building joined to others by conveyor lines took them all along. Here, on the server, the connectors that lead away
/// are let go first; a tick later the game's remove (with its undo) takes the grid and what sits on its rotors, pistons and hinges.
/// </summary>
internal static class Removal
{
    private sealed record Job(Vector3D At, string Name, string Title, IdentityId Who)
    {
        public Entity? Grid;
        public int Ticks;
    }

    private static readonly object Gate = new();
    private static readonly List<Job> Asked = new(); // under Gate
    private static readonly List<Job> Waiting = new(); // server thread only

    private const int MostTicks = 120; // two seconds for the connectors to let go

    /// <summary>World step of the client. Where the grid is, by name: the server has its own copy of it.</summary>
    public static void Ask(Session client, ScannedGrid grid)
    {
        var who = client.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        lock (Gate) Asked.Add(new Job(grid.Entity.Data.GetWorldTransform().Position, grid.Name, grid.Category.Title, who));
    }

    private static readonly List<(string Name, Vector3D At)> Leaving = new(); // under Gate

    /// <summary>Any thread. A craft of the computer flies away where nobody sees it.</summary>
    public static void Leave(string name, Vector3D at)
    {
        lock (Gate) Leaving.Add((name, at));
    }

    private static void SendOff(Session server)
    {
        (string Name, Vector3D At)[] all;
        lock (Gate)
        {
            if (Leaving.Count == 0)
                return;
            all = Leaving.ToArray();
            Leaving.Clear();
        }
        var players = server.GetEntitiesOfType<CharacterComponent>().Where(e => GridScanner.Alive(e) && Sides.Of(server, e) == Side.Yours).Select(e => e.Data.GetWorldTransform().Position).ToArray();
        foreach (var (name, at) in all)
            if (!Array.Exists(players, p => (p - at).Length() < 800) && server.GetEntitiesOfType<CubeGridComponent>().Where(e => GridScanner.Alive(e) && Sides.Of(server, e) == Side.Hostile && (e.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "") == name)
                .MinBy(e => (e.Data.GetWorldTransform().Position - at).LengthSquared()) is { } craft && (craft.Data.GetWorldTransform().Position - at).Length() < 5
                && craft.Get<CubeGridComponent>().GetAllGridsInShip().ToArray() is var parts && Array.TrueForAll(parts, p => Sides.Of(server, p) == Side.Hostile)) // nothing of the player is docked to it
                foreach (var part in parts)
                    server.MarkEntityForClose(part);
    }

    /// <summary>After each tick of any scene; works only on the server's.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        lock (Gate)
        {
            Waiting.AddRange(Asked);
            Asked.Clear();
        }
        SendOff(server);
        foreach (var job in Waiting.ToArray())
        {
            try
            {
                if (Step(server, job))
                    Waiting.Remove(job);
            }
            catch (Exception ex)
            {
                Waiting.Remove(job);
                BuildTool.Say("Removing failed, see the log.");
                Log.Write($"Removing \"{job.Name}\" failed: {ex}");
            }
        }
    }

    /// <summary>True when it is done with the job.</summary>
    private static bool Step(Session server, Job job)
    {
        if (job.Grid == null)
        {
            job.Grid = server.GetEntitiesOfType<CubeGridComponent>().Where(e => e.TryGet<CubeGridComponent>() is { } g && (g.DisplayName.ToString() ?? "") == job.Name)
                .OrderBy(e => (e.Data.GetWorldTransform().Position - job.At).Length()).FirstOrDefault(e => (e.Data.GetWorldTransform().Position - job.At).Length() < 2);
            if (job.Grid == null)
            {
                BuildTool.Say($"\"{job.Name}\" was not found.");
                return true;
            }
            int loose = LetGo(job.Grid);
            if (loose > 0)
                Log.Write($"Removing \"{job.Name}\": {loose} connectors let go of what is docked to it.");
        }
        if (!GridScanner.Alive(job.Grid) || job.Grid.TryGet<CubeGridComponent>() is not { } grid)
            return true;
        var own = Parts(job.Grid);
        var ship = grid.GetAllGridsInShip().ToArray();
        if (ship.Any(e => !own.Contains(e)))
        {
            if (++job.Ticks < MostTicks)
                return false;
            BuildTool.Say($"\"{job.Name}\" is still docked to something; nothing was removed.");
            Log.Write($"Removing \"{job.Name}\": its connectors did not let go.");
            return true;
        }
        // As the game's own remove does it, so that its undo brings it back.
        var undo = new RemoveGridAction(job.Grid);
        foreach (var part in ship)
            job.Grid.GetSession().MarkEntityForClose(part);
        server.Get<UndoServerSessionComponent>().AddAction(undo, job.Who);
        BuildTool.Removed(job.Name, job.Title, ship.Length);
        return true;
    }

    /// <summary>The grid and what sits on its rotors, pistons and hinges, or it on theirs; not what is docked by connectors.</summary>
    private static HashSet<Entity> Parts(Entity start)
    {
        var found = new HashSet<Entity> { start };
        var next = new Queue<Entity>(found);
        while (next.Count > 0)
            next.Dequeue().TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<MechanicalBlockComponent>(m =>
            {
                if (m is ConnectorComponent || m.ConnectedEntity?.TryGet<CubeBlockComponent>()?.Grid.Entity is not { } other)
                    return;
                if (found.Add(other))
                    next.Enqueue(other);
            }, includeSubgrids: false);
        return found;
    }

    /// <summary>Lets go of everything docked to the grid and its parts. How many connectors let go.</summary>
    private static int LetGo(Entity start)
    {
        var own = Parts(start);
        int loose = 0;
        foreach (var part in own)
            part.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<ConnectorComponent>(c =>
            {
                if (c.ConnectedEntity is { } other && other.TryGet<CubeBlockComponent>()?.Grid.Entity is { } there && !own.Contains(there) && c.TryDisconnect(other))
                    loose++;
            }, includeSubgrids: false);
        return loose;
    }
}
