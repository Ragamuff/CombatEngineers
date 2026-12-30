using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.GameSystems.ProceduralGeneration;
using Keen.VRage.Core.Game.GameSystems.ProceduralGeneration;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using Keen.VRage.Voxels.Storage.Bitmaps;
using Keen.VRage.Voxels.Storage.Planet.PlanetEnvironment;
using Keen.VRage.Water.Components;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Where the computer opponent has its base.</summary>
/// <param name="Local">Seen from the middle of the planet.</param>
/// <param name="Patches">Its starting patches, on the ground.</param>
internal sealed record OpponentPlace(Vector3D At, Vector3D Up, Vector3D Local, IReadOnlyList<(string Name, Vector3D At)> Patches);

/// <summary>
/// Changes the ore the game puts into the ground of our world by the rules of OreFields. The game creates deposits
/// around the players while they move, on its worker threads and always the same way, and doesn't save them.
/// </summary>
internal static class OreWorld
{
    public static FieldInfo? Planet, OresOfSector, OrePosition, OreRadius, OreMaterial;
    public static PropertyInfo? SectorStorage, Spawner, Sector, Range;
    public static MethodBase? AddOre;

    /// <summary>The normal game also has ore far below. Only what is near the surface is ours to arrange; the rest stays as long as it isn't too deep.</summary>
    private const double DeepestChanged = 100;

    private sealed record Start(int Seed, Vector3D At);

    /// <summary>Our worlds' starting points by world seed, so a world keeps its ore when it is loaded again.</summary>
    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "CombatEngineers", "starts.json");

    private static readonly object Gate = new();
    // The client's and the server's side of a world both create deposits, each in its own session.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Session, object> Seeds = new(); // under Gate; int, or false when not ours
    private static readonly Dictionary<int, (Vector3D At, bool Sure)> Starts = new();                            // under Gate, by seed
    private static readonly ConcurrentDictionary<Vector3, byte> Ours = new(); // starting patches, left alone by Change
    private static int _told;
    private static readonly Dictionary<int, OpponentPlace> Rivals = new(); // under Gate, by seed
    private static double _noPlaceUntil; // under Gate: none was found, so not every deposit asks again

    private static readonly Dictionary<int, OpponentPlace> Abroad = new(); // under Gate, by seed: on the other planet

    /// <summary>The thread of that scene. Where a side the computer plays has its base, or null while that is not known or there is none.</summary>
    public static OpponentPlace? OpponentOf(Session session, Team team)
    {
        if (StartOf(session) is not { } start)
            return null;
        if (team == Team.Enemy && !WorldState.Setup.Near)
            return OtherPlanet(session, start) is { } planet ? AbroadOn(start, planet) : null;
        lock (Gate) return Rivals.GetValueOrDefault(start.Seed);
    }

    private const string First = "Verdure", Second = "Kemik";

    private static VoxelPlanetComponent? PlanetOf(Session session, Func<VoxelPlanetComponent, bool> which) =>
        session.GetEntitiesOfType<VoxelPlanetComponent>().Select(e => e.TryGet<VoxelPlanetComponent>()).FirstOrDefault(p => p != null && which(p));

    private static bool Called(VoxelPlanetComponent planet, string name) => planet.Name.Contains(name, StringComparison.OrdinalIgnoreCase);

    private static bool Holds(VoxelPlanetComponent planet, Vector3D place) => (place - planet.Entity.Data.GetWorldTransform().Position).Length() < planet.Radius * 1.5;

    /// <summary>The main enemy lives on Kemik, and on Verdure when the player began on Kemik.</summary>
    private static VoxelPlanetComponent? OtherPlanet(Session session, Start start) =>
        PlanetOf(session, p => Called(p, Second)) is not { } second ? null : Holds(second, start.At) ? PlanetOf(session, p => Called(p, First)) : second;

    private static bool IsOther(VoxelPlanetComponent planet, Start start) =>
        !Holds(planet, start.At) && (Called(planet, Second) || Called(planet, First) && PlanetOf(planet.Entity.GetSession(), p => Called(p, Second)) is { } second && Holds(second, start.At));

    /// <summary>On the side of the other planet that faces the player's start, where it is flattest. Always comes out the same for a world, and is written down.</summary>
    private static OpponentPlace? AbroadOn(Start start, VoxelPlanetComponent planet)
    {
        double[]? saved;
        lock (Gate)
        {
            if (Abroad.TryGetValue(start.Seed, out var known))
                return known;
            if (RtsView.Now < _noPlaceUntil)
                return null;
            Read().TryGetValue(start.Seed.ToString(), out saved);
        }
        Vector3D? spot = saved is { Length: >= 9 } ? WorldTransform.TransformInv(new Vector3D(saved[6], saved[7], saved[8]), planet.Entity.Data.GetWorldTransform()) : Facing(planet, start.At);
        if (spot is not { } local)
        {
            Log.Write($"No place for a base on {planet.Name} found yet.");
            lock (Gate) _noPlaceUntil = RtsView.Now + 10;
            return null;
        }
        var made = PlaceAt(planet, local);
        lock (Gate)
        {
            if (Starts[start.Seed].At != start.At || !Abroad.TryAdd(start.Seed, made))
                return Abroad.GetValueOrDefault(start.Seed);
            if (Starts[start.Seed].Sure)
                Write(start.Seed);
        }
        Log.Write($"The main enemy's start is on {planet.Name}, {(made.At - start.At).Length() / 1000:0} km from the player's.");
        return made;
    }

    /// <summary>Seen from the middle of the planet: flat and dry, roughly below another place.</summary>
    private static Vector3D? Facing(VoxelPlanetComponent planet, Vector3D place)
    {
        Vector3D towards = Vector3D.Normalize(WorldTransform.TransformInv(place, planet.Entity.Data.GetWorldTransform())) * planet.Radius;
        return Flat(planet, OreFields.Opposite(towards, planet.Radius, 2000).Concat(OreFields.Opposite(towards, planet.Radius, 6000)));
    }

    private static Vector3D? Flat(VoxelPlanetComponent planet, IEnumerable<Vector3D> places) => OreFields.Flattest(places, planet.Radius, d => HeightOf(planet, d), SeaOf(planet));

    /// <summary>Server thread. Whether this place on the ground lies below the sea.</summary>
    public static bool UnderWater(Session server, Vector3D at) =>
        server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is { } closest && (at - closest.Planet.Transform.Position).Length() < SeaOf(closest.Planet.Component) + 0.5;

    private static double SeaOf(VoxelPlanetComponent planet) => planet.Entity.TryGet<PlanetaryWaterComponent>() is { PlanetRadius: > 0 } water ? water.OceanLevelRadius : 0;

    private static double? HeightOf(VoxelPlanetComponent planet, Vector3D direction) => planet.QuerySurfacePosition((Vector3)(direction * planet.Radius), out Vector3 surface) ? surface.Length() : null;

    private static OpponentPlace PlaceAt(VoxelPlanetComponent planet, Vector3D spot)
    {
        var stands = planet.Entity.Data.GetWorldTransform();
        Vector3D World(Vector3D direction) => WorldTransform.Transform(direction * (HeightOf(planet, direction) ?? planet.Radius), stands);
        Vector3D at = World(Vector3D.Normalize(spot));
        return new OpponentPlace(at, Vector3D.Normalize(at - stands.Position), spot, OreFields.Around(spot, planet.Radius).Select(p => (p.Ore.Name, World(p.Direction))).ToArray());
    }

    /// <summary>Client thread.</summary>
    public static bool UnderWater(Vector3D place) => Sessions.Client is { } client && PlanetOf(client, p => Holds(p, place)) is { } planet
        && (place - planet.Entity.Data.GetWorldTransform().Position).Length() < SeaOf(planet) + 1;

    // ------------------------------------------------------------------ the start of the red side

    /// <summary>On Kemik, on the side that sees Verdure. Two metres above the ground.</summary>
    private static WorldTransform? RedStart(Session session)
    {
        if (_red is { } known && ReferenceEquals(known.Of, session))
            return known.At;
        if (WorkOutRedStart(session) is not { } start)
            return null;
        _red = new RedPlace(session, start);
        return start;
    }

    private sealed record RedPlace(Session Of, WorldTransform At);
    private static volatile RedPlace? _red; // looking for it takes a while

    private static WorldTransform? WorkOutRedStart(Session session)
    {
        if (PlanetOf(session, p => Called(p, Second)) is not { } kemik || PlanetOf(session, p => Called(p, First)) is not { } verdure || Facing(kemik, verdure.Entity.Data.GetWorldTransform().Position) is not { } spot)
            return null;
        var place = PlaceAt(kemik, spot);
        return new WorldTransform(place.At + place.Up * 2, Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector((Vector3)place.Up), (Vector3)place.Up));
    }

    private static Session? _moved;

    /// <summary>Server thread, as early as can be: the player of the red side appears on Kemik.</summary>
    /// <returns>False while Kemik is not there yet.</returns>
    public static bool MoveStart(Session server)
    {
        if (ReferenceEquals(server, _moved))
            return true;
        if (server.TryGet<RespawnSessionComponent>() is not { } respawn || RedStart(server) is not { } start)
            return false;
        StartOf(server); // so that it is known, and moved below
        _moved = server;
        respawn.WorldSpawn = start;
        lock (Gate)
            if (Seeds.TryGetValue(server, out var known) && known is int seed && !Starts[seed].Sure)
            {
                Starts[seed] = (start.Position, false);
                Rivals.Remove(seed);
                Abroad.Remove(seed);
            }
        Log.Write($"The red side starts on Kemik at {start.Position}.");
        return true;
    }

    private static Session? _teleported;
    private static double _waitUntil;

    /// <summary>Client thread. True once the commander is there; else they are brought there.</summary>
    public static bool AtRedStart(Session client, Entity body)
    {
        if (RedStart(client) is not { } start)
        {
            Log.Write("Kemik is not in this world: the red side starts where blue does.");
            return true;
        }
        if ((body.Data.GetWorldTransform().Position - start.Position).Length() < 1500)
            return true;
        if (!ReferenceEquals(_teleported, client))
        {
            (_teleported, _waitUntil) = (client, RtsView.Now + 20);
            Log.Write("The commander is brought to Kemik.");
            Keen.Game2.Simulation.GameSystems.AdminTools.EntityAdmin.TeleportPlayer(client, start).SkipWait();
        }
        if (RtsView.Now <= _waitUntil)
            return false;
        Log.Write($"The commander did not get to Kemik, they are {(body.Data.GetWorldTransform().Position - start.Position).Length() / 1000:0} km away from the start there.");
        return true;
    }

    /// <summary>The same, worked out the first time. Always comes out the same for a world, and is written down with its start.</summary>
    private static OpponentPlace? OpponentOn(Start start, VoxelPlanetComponent planet, Vector3D home)
    {
        double away = RtsView.Rules.OpponentMetres;
        if (away <= 0 || home.Length() > planet.Radius * 1.5)
            return null;
        double[]? saved;
        lock (Gate)
        {
            if (Rivals.TryGetValue(start.Seed, out var known))
                return known;
            if (RtsView.Now < _noPlaceUntil)
                return null;
            Read().TryGetValue(start.Seed.ToString(), out saved);
        }
        Vector3D? local = saved is { Length: >= 6 } && (saved[3], saved[4], saved[5]) != (0, 0, 0) ? WorldTransform.TransformInv(new Vector3D(saved[3], saved[4], saved[5]), planet.Entity.Data.GetWorldTransform())
            : Flat(planet, OreFields.Opposite(home, planet.Radius, away));
        if (local is not { } spot)
        {
            Log.Write("No place for the opponent's start found yet.");
            lock (Gate) _noPlaceUntil = RtsView.Now + 10;
            return null;
        }
        var made = PlaceAt(planet, spot);
        lock (Gate)
        {
            // The start may have moved, or the other side of the world was faster.
            if (Starts[start.Seed].At != start.At || !Rivals.TryAdd(start.Seed, made))
                return Rivals.GetValueOrDefault(start.Seed);
            if (Starts[start.Seed].Sure)
                Write(start.Seed);
        }
        Log.Write($"The opponent's start is {OreFields.Distance(spot, home, planet.Radius):0} m from the player's.");
        return made;
    }

    /// <summary>Under Gate.</summary>
    private static void Write(int seed)
    {
        var (at, all) = (Starts[seed].At, Read());
        var places = new List<Vector3D> { at };
        // Zeros stand for a place that is not known yet.
        if (Rivals.TryGetValue(seed, out var near) | Abroad.TryGetValue(seed, out var far))
            places.Add(near?.At ?? default);
        if (far != null)
            places.Add(far.At);
        all[seed.ToString()] = places.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(all));
    }

    /// <summary>Where ore is as big and as deep as it gets.</summary>
    private static double Far => RtsView.Rules.OreFarMetres;

    /// <summary>Any thread. Null when the world isn't ours or its start isn't known yet.</summary>
    private static Start? StartOf(Session session)
    {
        lock (Gate)
        {
            if (!Seeds.TryGetValue(session, out var known))
            {
                if (!FactoryWorld.IsOurs(session))
                {
                    Seeds.Add(session, false);
                    return null;
                }
                if (session.TryGet<WorldSeedProviderSessionComponent>() is not { } seeds || session.TryGet<IRespawn>() is not { } respawn)
                    return null; // asked again with the next deposit
                int its = seeds.GetWorldSeed();
                if (!Starts.ContainsKey(its))
                {
                    bool saved = Read().TryGetValue(its.ToString(), out var at);
                    Starts[its] = (saved ? new Vector3D(at![0], at[1], at[2]) : respawn.WorldSpawn.Position, saved);
                    Log.Write($"Ore of our world: start at {Starts[its].At} ({(saved ? "as before" : "the world's starting point")}).");
                }
                Seeds.Add(session, known = its);
            }
            return known is int seed ? new Start(seed, Starts[seed].At) : null;
        }
    }

    /// <summary>Client scene, once the commander is in our world for the first time: the start is where they came down.</summary>
    public static void CommanderAt(Vector3D place)
    {
        lock (Gate)
        {
            if (Sessions.Server is not { } server || StartOf(server) is not { } start || Starts[start.Seed].Sure)
                return;
            double off = (place - start.At).Length();
            Log.Write($"The commander is {off:0} m from the world's starting point.");
            // If they came down somewhere else, the ore already made stays until it is made anew.
            Vector3D at = off > 1500 ? place : start.At;
            if (at != start.At)
            {
                Rivals.Remove(start.Seed);
                Abroad.Remove(start.Seed);
            }
            Starts[start.Seed] = (at, true);
            Write(start.Seed);
        }
    }

    private static Dictionary<string, double[]> Read()
    {
        try
        {
            if (System.IO.File.Exists(File))
                return JsonSerializer.Deserialize<Dictionary<string, double[]>>(System.IO.File.ReadAllText(File)) ?? new();
        }
        catch (Exception ex) { Log.Write($"starts.json not read: {ex.Message}"); }
        return new();
    }

    private static (Start Start, VoxelPlanetComponent Planet, Vector3D Home)? Place(object environment)
    {
        if (Planet!.GetValue(environment) is not VoxelPlanetComponent planet || StartOf(planet.Entity.GetSession()) is not { } start)
            return null;
        Vector3D home = WorldTransform.TransformInv(start.At, planet.Entity.Data.GetWorldTransform());
        // Other planets and moons have no start; far from it everything is big and deep.
        return (start, planet, home);
    }

    /// <summary>Before the game puts a deposit into the ground. Places are seen from the middle of the planet.</summary>
    public static void Change(object environment, ref Vector3 position, ref float radius, ref VoxelMaterialDefinition material)
    {
        if (Ours.ContainsKey(position) || Place(environment) is not var (start, planet, home))
            return;
        if (!planet.QuerySurfacePosition(position, out Vector3 surface))
            return;
        double depth = surface.Length() - position.Length();
        if (depth > DeepestChanged)
        {
            if (depth + radius > OreFields.Deepest)
                radius = 0.001f; // none at all
            return;
        }
        bool here = home.Length() < planet.Radius * 1.5;
        double away = here ? OreFields.Distance((Vector3D)position, home, planet.Radius) : double.MaxValue;
        // The opponent has the same around its own start.
        if (here && OpponentOn(start, planet, home) is { } rival)
            away = Math.Min(away, OreFields.Distance((Vector3D)position, rival.Local, planet.Radius));
        else if (!here && IsOther(planet, start) && AbroadOn(start, planet) is { } abroad)
            away = OreFields.Distance((Vector3D)position, abroad.Local, planet.Radius);
        if (OreFields.At(away, Far, start.Seed, position) is not { } field)
        {
            radius = 0.001f; // too small to fill any cell of the ground
            return;
        }
        position = Vector3.Normalize(position) * (float)(surface.Length() - field.Top - field.Radius);
        radius = (float)field.Radius;
        if (field.Kind != null && NewOres.Material(field.Kind) is { } kind)
            material = kind;
    }

    /// <summary>After the game worked out the deposits of a piece of the planet: adds the starting patches that lie in it.</summary>
    public static void AddStart(object sector)
    {
        var id = (SectorId)Sector!.GetValue(sector)!;
        if (id.Layer != 0 || SectorStorage!.GetValue(sector) is not { } storage || Spawner!.GetValue(storage) is not { } environment || Place(environment) is not var (start, planet, home))
            return;
        var range = (BoundingBox2)Range!.GetValue(sector)!;
        var ores = OresOfSector!.GetValue(sector)!;
        bool here = home.Length() < planet.Radius * 1.5;
        if (!here && !IsOther(planet, start))
            return;
        var patches = (here ? OreFields.Around(home, planet.Radius) : Array.Empty<(StartOre, Vector3D)>()).Select(p => (Ore: p.Item1, Direction: p.Item2, Whose: ""));
        if (!here && AbroadOn(start, planet) is { } abroad)
            patches = OreFields.Around(abroad.Local, planet.Radius).Select(p => (p.Ore, p.Direction, Whose: " of the main enemy"));
        if (OpponentOn(start, planet, home) is { } rival)
            patches = patches.Concat(OreFields.Around(rival.Local, planet.Radius).Select(p => (p.Ore, p.Direction, Whose: " of the locals")));
        foreach (var (ore, direction, whose) in patches)
        {
            Vector3 on = (Vector3)(direction * planet.Radius);
            CubemapCoordinates.ProjectToCubeUncorrected<Vector3, Vector2, float>(on, out var face, out var spot);
            if ((int)face != id.FaceIndex || spot.X < range.Min.X || spot.X >= range.Max.X || spot.Y < range.Min.Y || spot.Y >= range.Max.Y)
                continue;
            if (MaterialOf(ore.Name) is not { } material || !planet.QuerySurfacePosition(on, out Vector3 surface))
            {
                Log.Write($"No starting patch of {ore.Name}.");
                continue;
            }
            Vector3 position = (Vector3)(direction * (surface.Length() - OreFields.StartTop - ore.Radius));
            Ours[position] = 0;
            object made = Activator.CreateInstance(OrePosition!.DeclaringType!)!;
            OrePosition.SetValue(made, position);
            OreRadius!.SetValue(made, (float)ore.Radius);
            OreMaterial!.SetValue(made, material);
            AddOre!.Invoke(ores, new[] { made });
            if (Interlocked.Increment(ref _told) <= 60)
                Log.Write($"Starting patch{whose} of {ore.Name}, {OreFields.Distance(direction, home, planet.Radius):0} m from the start.");
        }
    }

    public static VoxelMaterialDefinition? MaterialOf(string name) => NewOres.Material(name)
        ?? Singleton<DefinitionManager>.Instance.GetDefinitionsOfType<VoxelMaterialDefinition>().FirstOrDefault(m => m.Name.TextId.String is { } id && (id == name || id == name + "Ore"));
}
