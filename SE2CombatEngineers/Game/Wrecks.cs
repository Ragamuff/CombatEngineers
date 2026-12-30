using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// What is being ground down, and everything that falls off it on the way: the game makes a new grid of every part
/// that loses its hold, and those belong to the job too. Nothing else does, however close it stands. Server thread,
/// only the game's word that something broke apart may come from another one.
/// </summary>
internal static class Wrecks
{
    private sealed class Wreck
    {
        public readonly List<Entity> Parts = new();
        public readonly HashSet<Entity> Heard = new();
        public readonly HashSet<Entity> Taken = new(); // away already, the game closes them a moment later
    }

    private static readonly object Gate = new();
    private static readonly List<Wreck> All = new(); // under Gate

    /// <summary>Somebody starts to grind this, or goes on with it.</summary>
    public static void Begin(Entity grid)
    {
        lock (Gate)
        {
            All.RemoveAll(w => !w.Parts.Exists(GridScanner.Alive));
            if (Of(grid) is { } known)
            {
                Hear(known);
                return;
            }
            if (!GridScanner.Alive(grid))
                return;
            var wreck = new Wreck();
            wreck.Parts.Add(grid);
            // What turns or slides on it comes down with it. Not what is docked to it, such as a conveyor to the next building.
            foreach (var part in Docking.Parts(grid))
                if (!wreck.Parts.Contains(part) && Of(part) == null)
                    wreck.Parts.Add(part);
            All.Add(wreck);
            Hear(wreck);
        }
    }

    /// <summary>The part closest to somebody that is still there, or null when the job is done.</summary>
    public static Entity? Next(Entity grid, Vector3D at)
    {
        lock (Gate)
        {
            if (Of(grid) is not { } wreck)
                return null;
            foreach (var part in wreck.Parts.Where(p => Sunk(p) && wreck.Taken.Add(p)).ToArray())
            {
                Log.Write($"A piece of {Army.NameOf(part)} fell through the ground and is taken away.");
                Sessions.Server?.MarkEntityForClose(part);
            }
            wreck.Parts.RemoveAll(p => !ReferenceEquals(p, grid) && !Stands(p));
            Hear(wreck);
            return wreck.Parts.Where(Stands).MinBy(p => GridScanner.Bounds(p)?.Distance(at) ?? double.MaxValue);
        }
    }

    /// <summary>There is something to grind on it.</summary>
    public static bool Stands(Entity part)
    {
        if (!GridScanner.Alive(part) || part.TryGet<CubeGridComponent>() is not { GridClosing: false } grid || Sunk(part))
            return false;
        bool any = false;
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => any |= !b.IsDestroyed, includeSubgrids: false);
        return any;
    }

    private const double Deep = 25; // metres below the surface

    /// <summary>
    /// The game sometimes lets a small piece that broke off fall through the ground. It then swings through the whole
    /// planet for ever, and whoever is to grind it down would run after it.
    /// </summary>
    private static bool Sunk(Entity part) => GridScanner.Alive(part) && !GridScanner.Fixed(part) && Sessions.Server is { } server && GridScanner.Bounds(part) is { } box
        && Army.GroundAt(server, box.Center) is { } ground && Army.PlanetUp(server, box.Center) is { } up && Vector3D.Dot(ground - box.Center, up) > Deep + box.HalfExtent.Length();

    /// <summary>It is being ground down, or was.</summary>
    public static bool Has(Entity part)
    {
        lock (Gate) return Of(part) != null;
    }

    private static Wreck? Of(Entity grid) => All.Find(w => w.Parts.Contains(grid));

    private static void Hear(Wreck wreck)
    {
        foreach (var part in wreck.Parts)
            if (GridScanner.Alive(part) && wreck.Heard.Add(part))
                CubeGridComponent.SplitGridSpawnedSignal.Subscribe(part, (_, piece) =>
                {
                    lock (Gate)
                        if (!wreck.Parts.Contains(piece))
                            wreck.Parts.Add(piece);
                });
    }
}
