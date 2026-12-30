using Keen.VRage.Core.Game.Extensions;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Voxels.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using Keen.VRage.Water.Components;
using SE2Core;
using Bill = System.Collections.Generic.IReadOnlyDictionary<System.Guid, int>;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The wreck the player came with: the blue ship and the red one collided. It lies near the start of a new world
/// before anybody is there, and what the player builds with at the start is in its containers. Server thread.
/// </summary>
internal static class BlueShip
{
    private const double Away = 250, SecondsToWait = 60;
    private static Session? _server;
    private static System.Threading.Tasks.Task<(Design Design, EntityBundle Bundle)>? _reading;
    private static Entity? _ship;
    private static bool _placed;
    private static double _since;

    /// <summary>The starting materials wait until the wreck is there to take them.</summary>
    public static bool Awaited => FactoryWorld.Fresh && _server != null && RtsView.Now - _since < SecondsToWait
        && (!_placed || _ship is { } ship && GridScanner.Alive(ship) && Sides.Of(_server, ship) != Side.Yours);

    /// <summary>What it is instead of the building or craft its blocks would make. Any thread.</summary>
    public static Classification Or(Vector3D at, Classification category) =>
        WorldState.Wreck is { } wreck && Cable.Near(wreck, at) ? SideText.PlayerRed ? Is with { Title = "Wreck of the red ship" } : Is : category;

    private static readonly Classification Is = new("Wreck of the blue ship", true, true, new[]
    {
        new ReasonLine(LineState.Info, "Story", 0, "the blue ship and the red ship collided, and now their crews fight each other"),
        new ReasonLine(LineState.Info, "Cargo", 0, "your building materials of the start are in its containers"),
    }, "Wreck");

    /// <summary>With every census, after the world's own state was read.</summary>
    public static void Step(Session server)
    {
        if (!FactoryWorld.Fresh)
            return;
        if (!ReferenceEquals(server, _server))
        {
            (_server, _ship, _placed, _reading, _since) = (server, null, WorldState.Wreck != null, null, RtsView.Now);
            if (!_placed && ShippedDesigns.Ship is { } info)
                _reading = System.Threading.Tasks.Task.Run(async () =>
                {
                    var design = await ShippedDesigns.Read(info, RtsView.Rules);
                    return (design, (await design.Load())!);
                });
            else
                _placed = true;
        }
        if (!_placed && Lobby.Chosen.Red && !OreWorld.MoveStart(server) && RtsView.Now - _since < SecondsToWait / 2)
        {
            Census.Soon();
            return;
        }
        if (!_placed)
        {
            if (!_reading!.IsCompleted)
            {
                Census.Soon(); // as early as can be: the player is not there yet
                return;
            }
            _placed = true;
            if (_reading.IsFaulted)
                Log.Write($"No blue ship, it can't be read: {_reading.Exception}");
            else
                Place(server, _reading.Result.Design, _reading.Result.Bundle);
            _reading = null;
        }
        // It belongs to the player as soon as the game knows one.
        if (_ship is { } ship && GridScanner.Alive(ship) && Sides.Of(server, ship) != Side.Yours
            && server.Get<OwnershipSessionComponent>() is var owners && owners.GetDefaultOwner() is var who && !who.Equals(default))
            foreach (var part in Docking.Parts(ship))
                owners.TryTransferOwnership(part, who);
    }

    private static void Place(Session server, Design design, EntityBundle read)
    {
        if (server.TryGet<Keen.Game2.Simulation.GameSystems.Respawn.IRespawn>() is not { } respawn || Spot(server, design, respawn.WorldSpawn.Position) is not { } at)
        {
            Log.Write("No blue ship: no place for it was found.");
            return;
        }
        var bundle = read.CloneBundle();
        bundle.TransformInvBundle(bundle.RootBuilders[0].OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform);
        bundle.TransformBundle(at);
        foreach (var root in bundle.RootBuilders.ToArray())
            if (root.Has<GridPhysicsComponent>())
            {
                var body = root.OB<GridPhysicsComponent, GridPhysicsObjectBuilder>();
                (body.LinearVelocity, body.AngularVelocity, body.MotionType) = (default, default, BodyArgs.Motion.Static);
            }
        OwnershipSessionComponent.ChangeOwnership(bundle, server.Get<OwnershipSessionComponent>().GetDefaultOwner());
        _ship = server.Get<IEntitySpawner>().SpawnBundle(bundle).FirstOrDefault(e => e.TryGet<CubeGridComponent>() != null);
        if (_ship == null)
            return;
        WorldState.SetWreck(_ship.Data.GetWorldTransform().Position);
        Census.Soon();
        Log.Write($"The blue ship lies {(at.Position - respawn.WorldSpawn.Position).Length():0} m from the start, {design.Blocks.Sum(b => b.Count)} blocks, {design.MassKg / 1000:0} t.");
    }

    /// <summary>Flat ground about 250 m from the start, not on ore, in water or on anything else.</summary>
    private static WorldTransform? Spot(Session server, Design design, Vector3D start)
    {
        if (Army.PlanetUp(server, start) is not { } up || Army.GroundAt(server, start) is not { } home || server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(start) is not { } closest)
            return null;
        var planet = closest.Planet;
        double radius = planet.Component.Radius, sea = planet.Component.Entity.TryGet<PlanetaryWaterComponent>() is { PlanetRadius: > 0 } water ? water.OceanLevelRadius : 0;
        var ores = OreFields.Around(WorldTransform.TransformInv(start, planet.Transform), radius)
            .Select(o => (o.Ore.Radius, At: Army.GroundAt(server, WorldTransform.Transform(o.Direction * radius, planet.Transform)))).Where(o => o.At != null).ToList();
        var taken = server.GetEntitiesOfType<CubeGridComponent>().Select(GridScanner.Bounds).OfType<OrientedBoundingBoxD>().ToList();
        double wide = (design.Bounds.Max.X - design.Bounds.Min.X) / 2, deep = (design.Bounds.Max.Z - design.Bounds.Min.Z) / 2, step = Math.Max(wide, deep);
        Vector3D side = (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)up), front = Vector3D.Cross(up, side);
        WorldTransform? best = null;
        double least = double.PositiveInfinity;
        for (int i = 0; i < 48; i++)
        {
            double angle = i * Math.PI / 24;
            if (Army.GroundAt(server, home + (side * Math.Cos(angle) + front * Math.Sin(angle)) * Away) is not { } middle || Army.PlanetUp(server, middle) is not { } there
                || (middle - planet.Transform.Position).Length() < sea + 2)
                continue;
            Vector3D a = (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)there), b = Vector3D.Cross(there, a);
            var heights = new List<double>(9);
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (Army.GroundAt(server, middle + (a * x + b * z) * step) is { } ground)
                        heights.Add(Vector3D.Dot(ground - middle, there));
            if (heights.Count < 9)
                continue;
            // It lies as the ground leans.
            Vector3D leans = Sight.Leaning(heights, step, there, a, b);
            double tilt = Math.Acos(Math.Clamp(Vector3D.Dot(leans, there), -1, 1)) * 180 / Math.PI;
            double rough = heights.Max() - heights.Min() + tilt;
            for (int turned = 0; turned < 4; turned++)
            {
                var turn = SitePlanner.Upright((Vector3)(home - middle), (Vector3)leans, (float)(turned * Math.PI / 4));
                var place = new WorldTransform(SitePlanner.Origin(middle + there * (heights.Average() - 1), turn, design.Bounds), turn); // a metre into the ground
                var box = new BoundingBoxD((Vector3D)design.Bounds.Min, (Vector3D)design.Bounds.Max);
                var body = WorldTransform.TransformOriented(in box, place);
                double bad = rough + ores.Count(o => body.Distance(o.At!.Value) < o.Radius + 5) * 50 + taken.Count(t => body.Intersects(in t)) * 1000;
                if (bad < least)
                    (best, least) = (place, bad);
            }
        }
        return best;
    }

    /// <summary>Puts the starting materials into its containers.</summary>
    /// <returns>What did not fit, or all of it without a ship.</returns>
    public static Bill Fill(Bill goods)
    {
        if (_ship is not { } ship || !GridScanner.Alive(ship) || ship.TryGet<CubeGridComponent>() is not { } grid)
            return goods;
        var containers = Fleet.Inventories(grid, n => n == GridRules.ContainerBlock, own: true);
        double room = containers.Sum(c => (double)c.Mass.Max - (double)c.Mass.Current), all = 0, left = 0;
        var rest = new Dictionary<Guid, int>();
        foreach (var (id, amount) in goods)
        {
            int more = amount;
            if (amount > 0 && Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(id, out var item))
            {
                foreach (var container in containers)
                {
                    if (more <= 0)
                        break;
                    double before = (double)container.CountItem(item);
                    container.AddItemByDef(item, null, (FixedPoint)more);
                    more -= (int)Math.Round((double)container.CountItem(item) - before);
                }
                all += amount * (double)item.MassPerUnit;
                left += more * (double)item.MassPerUnit;
            }
            if (more != 0)
                rest[id] = more;
        }
        Log.Write($"The blue ship has {containers.Count} containers with room for {Costs.Weight(room)}. Starting materials: {Costs.Weight(all)}, of which {Costs.Weight(left)} did not fit and stay in the stock.");
        BuildTool.Say($"The blue ship and the red ship collided, and yours crashed here. {(left < 1 ? "Your building materials are" : left < all * 0.99 ? "Most of your building materials are" : "There is no room for your building materials")} in the wreck, about {Away:0} m from your start.", 15);
        return rest;
    }
}
