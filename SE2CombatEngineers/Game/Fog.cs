using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Library.Memory;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The command view only shows enemies that one of the player's people, crafts or buildings sees, or that a radar
/// finds. The server side works out which ones, a few looks at a time; the client side leaves the others out of the
/// picture and out of everything one can click. Outside the command view nothing is hidden.
/// </summary>
internal static class Fog
{
    private const int TicksBetween = 6, MostRays = 24, MostLookouts = 3;
    private const double SecondsBetweenLists = 0.5, SecondsBetweenPasses = 0.2, Near = 12;

    private sealed class Target
    {
        public object Key = null!; // the number of a person, a grid, or a building site
        public Entity? Entity;
        public Vector3D At;
        public double Wide, SeenUntil = double.NegativeInfinity;
        public bool Top; // big things: once at their middle, once at their top
    }

    // Server thread.
    private static Session? _server;
    private static int _ticks, _next;
    private static double _listAt;
    private static readonly Dictionary<object, Target> Targets = new();
    private static readonly List<(Lookout Is, Entity? Body)> Lookouts = new();
    private static Lookout[] _lookouts = Array.Empty<Lookout>();
    private static readonly HashSet<DEntity> Bodies = new();
    private static volatile Entity[] _radars = Array.Empty<Entity>();

    // Replaced as a whole.
    private static volatile HashSet<object> _seen = new();
    private static volatile Vector3D[] _places = Array.Empty<Vector3D>(); // of the grids among them

    // Client scene.
    private static readonly HashSet<Entity> Dark = new();      // parts of the picture that are left out
    private static HashSet<Entity> _hidden = new();            // grids
    private static double _passAt;

    private static bool On => Hooks.Fog.On && FactoryWorld.LoadingOurs && !DebugMenu.SeeAll;

    /// <summary>Not one's own, also when the other side is played from the debug menu.</summary>
    private static bool Other(Side side) => SideText.Foes(side, RtsView.Mine.Side);

    /// <summary>Any thread.</summary>
    public static bool Sees(Person person) => !Other(person.Side) || !On || _seen.Contains(person.Id)
        || person.Aboard && Array.Exists(_places, p => (p - person.At).Length() < 2 * Near); // with the craft they sit in
    public static bool Sees(Site site) => !Other(site.Hostile.Side) || !On || _seen.Contains(KeyOf(site));
    /// <summary>A grid of the server's side.</summary>
    public static bool Sees(Entity grid, Side side) => !Other(side) || !On || _seen.Contains(grid);

    /// <summary>Client scene. A grid one can't see now.</summary>
    public static bool Hides(Entity grid) => _hidden.Contains(grid);

    private static string KeyOf(Site site) => $"site {site.Id}";

    // ------------------------------------------------------------------ server thread

    /// <summary>From the census: the player's grids with a big antenna.</summary>
    public static void Radars(IReadOnlyList<Counted> grids) =>
        _radars = grids.Where(g => GridRules.HasRadar(g.Blocks) && (!g.AsBuilding || g.Category is { Complete: true, Group: DesignGroups.Radars })).Select(g => g.Entity).ToArray();

    /// <summary>After each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene) || ++_ticks % TicksBetween != 0)
            return;
        if (!ReferenceEquals(server, _server))
        {
            _server = server;
            Targets.Clear();
            Lookouts.Clear();
            _lookouts = Array.Empty<Lookout>();
            _radars = Array.Empty<Entity>();
            _seen = new();
            _places = Array.Empty<Vector3D>();
            _listAt = 0;
        }
        if (!On || !RtsView.Active)
            return;
        double now = RtsView.Now;
        if (now >= _listAt)
        {
            _listAt = now + SecondsBetweenLists;
            List(server);
        }
        var all = Targets.Values.ToArray();
        int rays = 0;
        for (int i = 0; i < all.Length && rays < MostRays; i++)
        {
            var target = all[_next++ % all.Length];
            if (Finds(server, target, ref rays))
                target.SeenUntil = now + Sight.Remembered;
        }
        _next %= Math.Max(all.Length, 1);
        var seen = all.Where(t => t.SeenUntil > now && (t.Entity == null || GridScanner.Alive(t.Entity))).ToArray();
        _places = seen.Where(t => t.Key is Entity).Select(t => t.Entity!.Data.GetWorldTransform().Position).ToArray();
        _seen = seen.Select(t => t.Key).ToHashSet();
    }

    private static void List(Session server)
    {
        var rules = RtsView.Rules;
        var found = new HashSet<object>();
        Lookouts.Clear();
        Bodies.Clear();
        foreach (var (body, id, hostile) in Army.Outside)
        {
            Bodies.Add(body.DEntity);
            if (Other(hostile.Side))
                Add(id, body, Army.AimAt(body), 0);
            else
                Lookouts.Add((new Lookout(Army.AimAt(body) + Up(server, body) * 0.6, rules.PeopleSeeMetres, 0), body));
        }
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
        {
            if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } || GridScanner.Bounds(entity) is not { } box)
                continue;
            var side = Sides.Of(server, entity);
            if (Other(side))
                Add(entity, entity, box.Center, box.Size.Length() / 2);
            else if (side == RtsView.Mine.Side && entity.TryGetDirectChilds().Length >= 8)
                // From its roof.
                Lookouts.Add((new Lookout(box.Center + Up(server, entity) * (High(box, Up(server, entity)) + 1), GridScanner.Fixed(entity) ? rules.BuildingsSeeMetres : rules.CraftsSeeMetres, Radar(entity, rules)), entity));
        }
        foreach (var site in WorldState.Sites.Where(s => Other(s.Hostile.Side)))
            Add(KeyOf(site), null, site.At + (Army.PlanetUp(server, site.At) ?? Vector3D.Zero) * 2, site.Wide);
        foreach (object gone in Targets.Keys.Where(k => !found.Contains(k)).ToList())
            Targets.Remove(gone);
        _lookouts = Lookouts.Select(l => l.Is).ToArray();

        void Add(object key, Entity? entity, Vector3D at, double wide)
        {
            found.Add(key);
            if (!Targets.TryGetValue(key, out var target))
                Targets[key] = target = new Target { Key = key, Entity = entity };
            (target.At, target.Wide) = (at, wide);
        }
    }

    private static Vector3D Up(Session server, Entity of)
    {
        var stands = of.Data.GetWorldTransform();
        return Army.PlanetUp(server, stands.Position) ?? (Vector3D)stands.Orientation.GetUp();
    }

    /// <summary>From the middle of a box to its highest point.</summary>
    private static double High(OrientedBoundingBoxD box, Vector3D up)
    {
        var turn = box.Orientation;
        return Math.Abs(Vector3D.Dot((Vector3D)turn.GetRight(), up)) * box.HalfExtent.X + Math.Abs(Vector3D.Dot((Vector3D)turn.GetUp(), up)) * box.HalfExtent.Y
            + Math.Abs(Vector3D.Dot((Vector3D)turn.GetForward(), up)) * box.HalfExtent.Z;
    }

    /// <summary>How far its radar reaches now: without electricity it finds nothing.</summary>
    private static double Radar(Entity entity, RuleSettings rules)
    {
        if (Array.IndexOf(_radars, entity) < 0 || entity.TryGet<CubeGridComponent>() is not { } grid)
            return 0;
        bool works = false;
        grid.VisitAllBlocksWithComponent<PowerableBlockComponent>(b => works |= GridRules.IsRadar((string)b.Definition.UIData.Name ?? "", b.Definition.DisplaySize) && b.Enabled && b.Supplied, includeSubgrids: false);
        return !works ? 0 : GridScanner.Fixed(entity) ? rules.RadarMetres : rules.UnitRadarMetres;
    }

    private static bool Finds(Session server, Target target, ref int rays)
    {
        if (Sight.OnRadar(target.At, target.Wide, _lookouts))
            return true;
        Vector3D aim = target.At;
        if (target.Wide > 2 && (target.Top = !target.Top))
            aim += (Army.PlanetUp(server, aim) ?? Vector3D.Zero) * target.Wide * 0.6;
        foreach (int i in Sight.Nearest(target.At, target.Wide, _lookouts, MostLookouts))
        {
            rays++;
            if (Clear(server, _lookouts[i].At, aim, Lookouts[i].Body, target))
                return true;
        }
        return false;
    }

    private static bool Clear(Session server, Vector3D eye, Vector3D aim, Entity? self, Target target)
    {
        if ((aim - eye).Length() < 1)
            return true;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = eye, Direction = (Vector3)(aim - eye) };
        if (self != null && GridScanner.Alive(self))
            args.IgnoredEntities.Add(self.DEntity); // not through a "using" variable, that would add to a copy
        server.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        args.Dispose();
        foreach (var hit in buffer)
            return target.Entity != null && hit.Body == target.Entity.DEntity || (hit.Position - target.At).Length() < Math.Max(1, target.Wide) || Bodies.Contains(hit.Body); // people don't hide each other
        // Far from everybody the ground has no body for a ray to hit, so its height is looked at too.
        int steps = Math.Clamp((int)((aim - eye).Length() / 25), 1, 8);
        for (int i = 1; i < steps; i++)
        {
            Vector3D at = eye + (aim - eye) * i / steps;
            if (Army.GroundAt(server, at) is { } ground && Army.PlanetUp(server, at) is { } up && Vector3D.Dot(ground - at, up) > 1)
                return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ client scene

    /// <summary>In every step of the command view.</summary>
    /// <param name="unseen">Bodies of people nobody sees.</param>
    public static void World(Session client, IReadOnlyList<Entity> unseen)
    {
        if (RtsView.Now < _passAt)
            return;
        _passAt = RtsView.Now + SecondsBetweenPasses;
        var hidden = new HashSet<Entity>();
        var dark = new HashSet<Entity>();
        if (On)
        {
            var places = _places;
            foreach (var grid in client.GetEntitiesOfType<CubeGridComponent>())
                if (GridScanner.Alive(grid) && Other(Sides.Of(client, grid)) && grid.Data.GetWorldTransform().Position is var at && !Array.Exists(places, p => (p - at).Length() < 2 * Near))
                {
                    hidden.Add(grid);
                    dark.Add(grid);
                }
            foreach (var body in unseen)
                if (GridScanner.Alive(body))
                {
                    dark.Add(body);
                    foreach (var held in body.TryGetDirectChilds())
                        dark.Add(held);
                }
        }
        _hidden = hidden;
        Dark.RemoveWhere(e => !GridScanner.Alive(e));
        foreach (var back in Dark.Where(e => !dark.Contains(e)).ToList())
        {
            Dark.Remove(back);
            Draw(back, true);
        }
        // Every time: the picture of a grid that has just appeared is switched on after it was first left out.
        foreach (var one in dark)
        {
            Dark.Add(one);
            Draw(one, false);
        }
    }

    /// <summary>The command view was left, or the feature is off: everything is drawn as the game does.</summary>
    public static void ShowAll()
    {
        if (_hidden.Count > 0)
            _hidden = new();
        _passAt = 0;
        foreach (var one in Dark)
            if (GridScanner.Alive(one))
                Draw(one, true);
        Dark.Clear();
    }

    private static void Draw(Entity entity, bool shown)
    {
        if (entity.TryGet<RootEntityRenderComponent>() is not { } picture || picture.RenderRootEntity is not { IsValid: true } root)
            return;
        if (shown)
            root.Activate();
        else
            root.Deactivate();
    }
}
