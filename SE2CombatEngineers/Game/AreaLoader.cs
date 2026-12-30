using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.ProceduralGeneration;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Makes the game load ships and bases where the command view looks, not only around the player. The
/// server creates them near moving physical things, so this puts an invisible, empty one there - the
/// game's own free-space search does the same. One exists while the view is on, one at the base of each side the computer plays.
/// </summary>
internal static class AreaLoader
{
    private sealed class Spot(string name)
    {
        public readonly string Name = name;
        public Vector3D? Wanted; // under Gate
        // Server scene only.
        public DEntityContext Token;
        public Vector3D? Placed;
    }

    private static readonly object Gate = new();
    private static readonly Spot View = new("the view");
    private static readonly Spot[] Bases = { new("nothing"), new("the main enemy's base"), new("the locals' base") };
    private static readonly Spot Landing = new("the landing place");
    private static Scene? _scene; // server scene only

    /// <summary>Any thread. Null stops loading.</summary>
    public static void Request(Vector3D? place)
    {
        lock (Gate) View.Wanted = place;
    }

    /// <summary>Any thread. The opponent goes on while nobody looks, so its base has to be there.</summary>
    public static void RequestOpponent(Team team, Vector3D? place)
    {
        lock (Gate) Bases[team.Index].Wanted = place;
    }

    /// <summary>Any thread. Where the main enemy comes down; the ground has to be there before them.</summary>
    public static void RequestLanding(Vector3D? place)
    {
        lock (Gate) Landing.Wanted = place;
    }

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene; // another world: the old tokens went with the old one
            View.Placed = Landing.Placed = null;
            foreach (var spot in Bases)
                spot.Placed = null;
        }
        Step(server, scene, View);
        Step(server, scene, Landing);
        foreach (var spot in Bases)
            Step(server, scene, spot);
    }

    private static void Step(Session server, Scene scene, Spot spot)
    {
        Vector3D? wanted;
        lock (Gate) wanted = spot.Wanted;
        if (wanted == spot.Placed)
            return;

        bool exists = spot.Placed != null && scene.IsEntityAlive(spot.Token.Entity);
        if (wanted is not { } place)
        {
            if (exists)
                server.MarkEntityForClose(spot.Token.Entity);
            Log.Write($"Loading around {spot.Name}: off.");
        }
        else if (exists)
            spot.Token.SetWorldTransform(new WorldTransform(place));
        else
        {
            spot.Token = scene.AddEntity<DynamicTag, NonBlockingTag, BoundingBoxData, WorldTransform>(default, default,
                new BoundingBox(new Vector3(-1f), new Vector3(1f)), new WorldTransform(place));
            Log.Write($"Loading around {spot.Name}: on.");
        }
        spot.Placed = wanted;
    }
}
