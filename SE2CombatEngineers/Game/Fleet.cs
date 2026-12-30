using Keen.Game2.Simulation.GameSystems.Physicss;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Utils;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>A grid of either side, as last seen on the server side, however far away. Never changed, only replaced.</summary>
/// <param name="Id">Never the number of a soldier.</param>
/// <param name="Moves">It takes orders.</param>
internal sealed record Ship(int Id, string Name, Side Side, Vector3D At, Classification Category, bool Moves, string? Drive, string Doing, Order Order)
{
    /// <summary>What it does after that.</summary>
    public IReadOnlyList<Order> Next { get; init; } = Array.Empty<Order>();
    public bool Flies { get; init; }
    public bool Landed { get; init; }
    /// <summary>Stays up in the air until it is told to land.</summary>
    public bool Stays { get; init; }
    /// <summary>Out of the reach of every planet.</summary>
    public bool InSpace { get; init; }
    /// <summary>It has the blocks for that.</summary>
    public bool Welds { get; init; }
    public bool Grinds { get; init; }
    /// <summary>A drill for ore, a pump for water and oil.</summary>
    public bool Drills { get; init; }
    public bool Pumps { get; init; }
    public bool Armed { get; init; }
    /// <summary>How high it flies above the ground on its way.</summary>
    public double Height { get; init; }
    /// <summary>Seats for passengers, and how many are taken.</summary>
    public int Seats { get; init; }
    public int Riders { get; init; }
    /// <summary>It has containers for goods.</summary>
    public bool Carries { get; init; }
    /// <summary>A turret of it is firing.</summary>
    public bool Shoots { get; init; }
    /// <summary>It has turrets, and none of them has electricity.</summary>
    public bool Dark { get; init; }
    /// <summary>When a building is done it goes on to the next one by itself.</summary>
    public bool Builds { get; init; }
    /// <summary>It lies on its side or its roof.</summary>
    public bool Tipped { get; init; }
    /// <summary>Goes to damaged buildings and crafts by itself.</summary>
    public bool Repairs { get; init; }
    /// <summary>Brings what it ground off or dug up to a storage.</summary>
    public bool Unloads { get; init; }
}

/// <summary>
/// All grids of both sides, and the autopilot of those that move: it sets what a pilot's sticks would, and the
/// turrets shoot by themselves at what is hostile and in reach. Server thread.
/// </summary>
internal static class Fleet
{
    /// <summary>AutoTargetingComponent: what a turret is after.</summary>
    public static System.Reflection.FieldInfo? TurretTarget;

    private const int FirstId = 1_000_000, MinBlocks = 8, TicksBetween = 3;
    /// <summary>How long somebody on a haul patrol waits for goods, or for room, before they go on.</summary>
    public const double SecondsToWait = 15;
    private const double CallReach = 80, SecondsToBoard = 40, SecondsToPark = 4, SecondsShown = 2;
    private const double SecondsBetweenLooks = 1, SecondsBetweenProbes = 0.25, ClearOfGround = 25;
    private static readonly Order Idle = new(OrderKind.Stop, default);

    private sealed class Craft
    {
        public int Id, Blocks = -1, Stage;
        public Entity Entity = null!;
        public CubeGridComponent Grid = null!;
        public string Name = "", Doing = "";
        public string? Drive;
        public Side Side;
        public Classification Category = null!;
        public bool Fixed, Moves, Flies, Piloted, Held, High; // High: its goal is up in the air
        public bool Stays;                      // it took off and stays up until it is told to land
        public bool Landed, Wheeled;            // told to land, it is down with its thrusters off: it drives on its wheels, if it has any
        public bool Air => Flies && !Landed;    // flies now
        public bool InSpace;                     // out of the reach of every planet
        public double Height;                   // chosen by the player, 0: by itself
        public int Seats, Riders;
        public bool Carries, Called;            // Called: people are on their way to it
        public double WaitUntil, ShotAt = double.NegativeInfinity, TurretsAt;
        public string ShotName = "";
        public readonly List<(AutoTargetingComponent Aim, ProjectileWeaponComponent Gun)> Turrets = new();
        public double Usual => Math.Max(ClearOfGround, Wide * 1.2);
        public Quaternion Pilot = Quaternion.Identity;
        public double Reach, Wide, Half;        // of its turrets; from its middle to its sides, and down to its underside
        public double HalfOwn;                  // down to the underside of its own grid, without what hangs on rotors and pistons
        public readonly Route<Order> Route = new(Order.ComesBack);
        public Order Order => Route.Now ?? Idle;
        public Entity? Target;
        public double Cruise, ProbeAt, LookAt, MarkAt, BackUntil, StillSince;
        public bool Backs, Tipped;
        public bool Parked;                      // its parking brake is on while it works
        public Vector3D? Hover;                  // where it hovers, to climb back when it sinks
        public bool Rises;                       // it does that now
        public double HoverAt, RisesUntil;       // when to look again; it gives up for a while
        public double SettlesUntil, SettleAt;    // just landed: brakes on, or its landing gear locks
        public double FlipAt;                    // then it is set upright, 0: not at all
        public int Welders, Grinders, Drills, Pumps; // blocks
        public bool Known;                       // its blocks were looked at before
        public Dig? Dig;                         // the deposit it digs up
        public object? DugFrom;                  // the search of the ground that was last compared with
        public bool Full, NoRoom;                // no more ore fits in, and no storage takes it
        public double TryAt;                     // when it looks for one again
        public bool Mended;                      // nothing broken is left, or what it was to load or unload is done
        public double WaitsUntil;                // on a haul patrol: for goods, or for room
        public string? Lacks;                    // why it can't repair now
        public bool Dark;                        // its turrets have no electricity
        public string? Job;                      // what it does with them now
        public bool Builds = true;               // looks for the next building site by itself
        public bool Repairs;                     // goes to what is damaged by itself
        public double SearchAt;                  // when it looks for that next
        public bool Unloads;                     // brings what it ground off to a storage
        public readonly Loot Loot = new();       // what it has ground off
        public bool Hauls;                       // brings that to a storage
        public (Entity Entity, CubeGridComponent Grid)? Depot;
        public readonly HashSet<Entity> Refused = new(); // storages that took nothing, or that it can't get to
        public double HaulUntil;                 // then it tries another one
        public Entity? WorksAt => Hauls ? Depot?.Entity : Target;
        public Vector3D JobAt;
        public double JobWide, StrokeAt;
        public readonly List<PowerableBlockComponent> Lit = new(); // its tools that were switched on for that
        public Vector3D Here;                    // where it lands or takes off
        public Vector3D Mark, Floor;             // Floor: the highest thing below it and before it, straight below where it was then
    }

    private static readonly Dictionary<Entity, Craft> All = new();
    private static Session? _server;
    private static int _ticks, _lastId = FirstId;
    private static double _lookAt;

    private static readonly object Gate = new();
    private static readonly List<(int Id, Order Order)> Orders = new();          // under Gate
    private static readonly List<(int Id, bool Up)> Heights = new();             // under Gate
    private static readonly List<(int Id, bool On)> Builders = new();            // under Gate
    private static readonly List<int> Autolands = new(), Flips = new();          // under Gate
    private static readonly List<(Vector3D At, double Until)> NewOnes = new();   // under Gate
    private static volatile Ship[] _ships = Array.Empty<Ship>(); // replaced as a whole

    /// <summary>Any thread.</summary>
    public static IReadOnlyList<Ship> Ships => _ships;

    /// <summary>Any thread.</summary>
    public static void Give(int id, Order order)
    {
        lock (Gate) Orders.Add((id, order));
    }

    private static readonly List<(Vector3D At, Vector3D To, double From)> Rallies = new(); // under Gate
    private static int _sent;

    /// <summary>Any thread. The unit that was just placed here goes to the rally point of its building.</summary>
    public static void SendTo(Vector3D at, Vector3D to)
    {
        lock (Gate) Rallies.Add((at, to, RtsView.Now + 2)); // first it has to settle
    }

    private static void Rally(Session server, double now)
    {
        lock (Gate)
            foreach (var rally in Rallies.Where(r => now >= r.From).ToList())
            {
                var craft = All.Values.Where(c => c.Moves && GridScanner.Alive(c.Entity)).MinBy(c => (c.Entity.Data.GetWorldTransform().Position - rally.At).LengthSquared());
                if (craft != null && (craft.Entity.Data.GetWorldTransform().Position - rally.At).Length() < 4)
                {
                    Rallies.Remove(rally);
                    if (craft.Order.Kind != OrderKind.Stop)
                        continue; // the player was faster
                    Vector3D up = Army.GroundAt(server, rally.To) is null ? new Vector3D(0, 1, 0) : (Vector3D)craft.Entity.Data.GetWorldTransform().Orientation.GetUp();
                    Vector3D place = Steering.Around(rally.To, up, _sent++ % 9, craft.Wide * 2 + 3);
                    Orders.Add((craft.Id, new Order(OrderKind.Move, Army.GroundAt(server, place) ?? place)));
                }
                else if (now > rally.From + 15)
                    Rallies.Remove(rally);
            }
    }

    /// <summary>Any thread. One step higher or lower on its way.</summary>
    public static void Climb(int id, bool up)
    {
        lock (Gate) Heights.Add((id, up));
    }

    private static readonly List<(int Id, bool On)> Unloaders = new(), Repairers = new(); // under Gate

    /// <summary>Any thread. Whether a craft with a welder goes to damaged buildings and crafts by itself.</summary>
    public static void RepairAlone(int id, bool on)
    {
        lock (Gate) Repairers.Add((id, on));
    }

    /// <summary>Any thread. Whether a craft with a grinder brings what it ground off to a storage.</summary>
    public static void Unload(int id, bool on)
    {
        lock (Gate) Unloaders.Add((id, on));
    }

    /// <summary>Any thread. Whether a craft with a welder goes on to the next building site by itself.</summary>
    public static void BuildAlone(int id, bool on)
    {
        lock (Gate) Builders.Add((id, on));
    }

    /// <summary>Any thread. Back to the usual: thrusters on, it lands where it was sent and when it has nothing to do.</summary>
    public static void Autoland(int id)
    {
        lock (Gate) Autolands.Add(id);
    }

    /// <summary>Any thread. Sets it upright on free ground some way off.</summary>
    public static void Flip(int id)
    {
        lock (Gate) Flips.Add(id);
    }

    /// <summary>Any thread. A unit was just placed with its origin here: switch it on as soon as it is there.</summary>
    public static void SwitchOn(Vector3D at)
    {
        lock (Gate) NewOnes.Add((at, RtsView.Now + 10));
    }

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene) || ++_ticks % TicksBetween != 0)
            return;
        double now = RtsView.Now;
        if (!ReferenceEquals(server, _server))
        {
            _server = server;
            All.Clear();
            _ships = Array.Empty<Ship>();
            _lookAt = 0;
            lock (Gate)
            {
                Orders.Clear();
                Heights.Clear();
                Unloaders.Clear();
                Repairers.Clear();
                Builders.Clear();
                Autolands.Clear();
                Flips.Clear();
                Rallies.Clear();
                NewOnes.Clear();
            }
        }
        if (!FactoryWorld.IsOurs(server))
            return;
        StartUp(server, now);
        if (now >= _lookAt)
        {
            _lookAt = now + SecondsBetweenLooks;
            Look(server);
        }
        Rally(server, now);
        StepOut(server, now);
        Obey(server);
        foreach (var craft in All.Values.ToArray())
            if (GridScanner.Alive(craft.Entity))
            {
                WatchTurrets(craft, now);
                if (craft.FlipAt > 0)
                {
                    if (now >= craft.FlipAt)
                        SetUpright(server, craft, now);
                }
                else if (craft.Moves)
                    Think(server, craft, now);
            }
        _ships = All.Values.Where(c => GridScanner.Alive(c.Entity)).Select(c => new Ship(c.Id, c.Name, c.Side, c.Entity.Data.GetWorldTransform().Position, c.Category, c.Moves, c.Drive, DoingOf(c, now), c.Order)
        {
            Next = c.Route.Next, Flies = c.Flies, Landed = c.Landed, Tipped = c.Tipped, Stays = c.Stays, InSpace = c.InSpace, Height = c.Height > 0 ? c.Height : c.Usual, Seats = c.Seats, Riders = c.Riders, Carries = c.Carries, Welds = c.Welders > 0, Grinds = c.Grinders > 0, Drills = c.Drills > 0, Pumps = c.Pumps > 0, Armed = c.Reach > 0, Shoots = now - c.ShotAt < SecondsShown, Dark = c.Turrets.Count > 0 && c.Dark, Builds = c.Builds, Repairs = c.Repairs, Unloads = c.Unloads,
        }).ToArray();
    }

    /// <summary>Turrets shoot by themselves, also while the craft waits or goes somewhere; that comes first.</summary>
    private static string DoingOf(Craft craft, double now) => now - craft.ShotAt >= SecondsShown ? craft.Doing
        : $"Shooting at {craft.ShotName}" + (craft.Doing is "On the way" or "Advancing" or "On patrol" ? $", {char.ToLowerInvariant(craft.Doing[0])}{craft.Doing[1..]}" : "");

    private static void WatchTurrets(Craft craft, double now)
    {
        if (craft.Turrets.Count == 0 || now < craft.TurretsAt)
            return;
        craft.TurretsAt = now + 0.3;
        // The game itself stops turrets without electricity.
        craft.Dark = craft.Turrets.All(t => GridScanner.Alive(t.Aim.Entity) && t.Aim.Entity.TryGet<PowerableBlockComponent>() is { Supplied: false });
        foreach (var (aim, gun) in craft.Turrets)
        {
            if (!GridScanner.Alive(aim.Entity) || !gun.IsShooting || (TurretTarget?.GetValue(aim) as WeakEntityReference)?.Entity is not { } target || !GridScanner.Alive(target))
                continue;
            craft.ShotAt = now;
            craft.ShotName = Army.NameOf(target);
            return;
        }
    }

    private static void StartUp(Session server, double now)
    {
        lock (Gate)
        {
            if (NewOnes.Count == 0)
                return;
            foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
            {
                if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid)
                    continue;
                Vector3D at = entity.Data.GetWorldTransform().Position;
                int i = NewOnes.FindIndex(n => (n.At - at).Length() < 3);
                if (i < 0 || entity.TryGetDirectChilds().Length < MinBlocks)
                    continue;
                NewOnes.RemoveAt(i);
                Log.Write($"\"{grid.DisplayName}\" was {(grid.GridIsTurnedOn ? "on" : "off")} when it was placed.");
                PowerUp(grid);
                Park(grid);
                New.Add((grid, now + SecondsToPark)); // in case a wheel comes a little later
                _lookAt = 0;
            }
            NewOnes.RemoveAll(n => now > n.Until);
        }
    }

    private static readonly List<(CubeGridComponent Grid, double Until)> New = new(); // just placed, and not told to go anywhere yet

    /// <summary>The parking brake on, so a vehicle doesn't roll away.</summary>
    private static void Park(CubeGridComponent grid) =>
        grid.VisitAllBlocksWithComponent<WheelCornerModuleComponent>(w =>
        {
            if (!w.IsParked)
                ((IParkingBrake)w).RequestToggle();
        }, includeSubgrids: false);

    /// <summary>
    /// Switches a craft on, and everything it needs to get anywhere, whatever its design says: thrusters, gyroscopes,
    /// wheels, batteries and reactors. The design stays as it is.
    /// </summary>
    private static void PowerUp(CubeGridComponent grid, bool thrusters = true)
    {
        int switched = 0;
        foreach (var entity in grid.GetAllGridsInShip().ToArray())
        {
            if (entity.TryGet<CubeGridComponent>() is not { } part)
                continue;
            if (!part.GridIsTurnedOn)
                part.SetGridPower(true);
            part.VisitAllBlocksWithComponent<PowerableBlockComponent>(b =>
            {
                if (b.Enabled || !thrusters && b.Entity.TryGet<ThrusterComponent>() != null || !(b.Entity.TryGet<ThrusterComponent>() != null || b.Entity.TryGet<GyroscopeComponent>() != null || b.Entity.TryGet<WheelCornerModuleComponent>() != null
                    || GridRules.Drives((string)b.Definition.UIData.Name ?? "")))
                    return;
                b.Enabled = true;
                switched++;
            }, includeSubgrids: false);
        }
        if (switched > 0)
            Log.Write($"\"{grid.DisplayName}\": {switched} blocks switched on, thrusters and the like.");
    }

    // ------------------------------------------------------------------ who is there

    private static void Look(Session server)
    {
        foreach (var gone in All.Keys.Where(e => !GridScanner.Alive(e)).ToList())
            All.Remove(gone);
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
        {
            if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid)
                continue;
            int blocks = entity.TryGetDirectChilds().Length;
            var side = Sides.Of(server, entity);
            if (blocks < MinBlocks || side is not (Side.Yours or Side.Hostile or Side.Locals) || Attached(grid))
            {
                All.Remove(entity);
                continue;
            }
            if (!All.TryGetValue(entity, out var craft))
                All[entity] = craft = new Craft { Id = ++_lastId, Entity = entity, Grid = grid };
            (craft.Side, craft.Name) = (side, grid.DisplayName.ToString() ?? "");
            bool fixedThere = GridScanner.Fixed(entity);
            if (craft.Blocks != blocks || craft.Fixed != fixedThere)
            {
                craft.Blocks = blocks;
                Read(craft, fixedThere);
            }
            if (!craft.Moves && WorldState.CentreAt(entity.Data.GetWorldTransform().Position) is { } centre && centre.Stage != craft.Stage)
                craft.Category = Classify(craft, true, craft.Stage = centre.Stage);
            craft.Piloted = false;
            craft.Tipped = craft.Moves && Army.PlanetUp(server, entity.Data.GetWorldTransform().Position, reach: 1) is { } top && Vector3D.Dot(UpOf(craft), top) < TippedOver;
            (craft.Seats, craft.Riders) = (0, 0);
            if (craft.Moves)
                grid.VisitAllBlocksWithComponent<SeatComponent>(s =>
                {
                    // Only who sits in a cockpit or at a control seat steers.
                    if (!ForPassengers(s))
                        craft.Piloted |= s.HasPilot;
                    else
                    {
                        craft.Seats++;
                        craft.Riders += s.HasPilot ? 1 : 0;
                    }
                });
        }
        New.RemoveAll(n => !GridScanner.Alive(n.Grid.Entity) || RtsView.Now > n.Until || All.TryGetValue(n.Grid.Entity, out var told) && told.Order.Kind != OrderKind.Stop);
        foreach (var (grid, _) in New)
        {
            PowerUp(grid); // also what came a little later
            Park(grid);
        }
    }

    private static (List<BlockTally> Blocks, float MassKg) Tally(CubeGridComponent grid)
    {
        var cubes = new List<CubeBlockDefinition>();
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => cubes.Add(b.Definition), includeSubgrids: false);
        return Designs.Count(cubes);
    }

    private static Classification Classify(Craft craft, bool building, int stage)
    {
        var (blocks, mass) = Tally(craft.Grid);
        blocks.AddRange(Ores.Hanging(craft.Grid, blocks));
        return BlueShip.Or(craft.Entity.Data.GetWorldTransform().Position, GridRules.Classify(blocks, mass, building, RtsView.Rules, stage, null));
    }

    private static void Read(Craft craft, bool fixedThere)
    {
        var (blocks, _) = Tally(craft.Grid);
        bool building = fixedThere || !GridRules.CanMove(blocks);
        craft.Fixed = fixedThere;
        craft.Stage = WorldState.CentreAt(craft.Entity.Data.GetWorldTransform().Position)?.Stage ?? 0;
        craft.Category = Classify(craft, building, craft.Stage);
        craft.Moves = !building;
        (craft.Welders, craft.Grinders) = building ? (0, 0) : (GridRules.Welders(blocks), GridRules.Grinders(blocks));
        (craft.Drills, craft.Pumps) = building ? (0, 0) : (GridRules.Drills(blocks), GridRules.Pumps(blocks));
        craft.Flies = GridRules.CanFly(blocks);
        craft.Wheeled = GridRules.Wheels(blocks) > 0;
        // Its thrusters all off: it was landed, also before the game was saved.
        craft.Landed = craft.Flies && ThrustersOff(craft.Grid);
        craft.Drive = GridRules.DriveOf(blocks);
        craft.Pilot = Quaternion.Identity;
        craft.Reach = 0;
        craft.Carries = !building && Containers(craft.Grid).Count > 0;
        if (!craft.Known && (craft.Drills + craft.Pumps + craft.Grinders > 0 || craft.Carries))
            craft.Unloads = true; // as workers do, until it is switched off
        craft.Known = true;
        craft.Turrets.Clear();
        craft.Grid.VisitAllBlocksWithComponent<AutoTargetingComponent>(t =>
        {
            if (t.Entity.TryGet<ProjectileWeaponComponent>() is { } gun)
                craft.Turrets.Add((t, gun));
        });
        if (building)
            return;
        // Where its front is: a cockpit says that, a passenger seat only when there is nothing better.
        SeatComponent? front = null;
        craft.Grid.VisitAllBlocksWithComponent<SeatComponent>(s =>
        {
            if (s.Entity.TryGet<CockpitComponent>() != null && (front == null || ForPassengers(front) && !ForPassengers(s)))
                front = s;
        }, includeSubgrids: false);
        if (front != null)
            craft.Pilot = front.Entity.Data.Get<RelativeTransform>().Orientation;
        craft.Grid.VisitAllBlocksWithComponent<AutoTargetingComponent>(t =>
        {
            if (t.Entity.GetComposition().DefsOfType<AutoTargetingDefinition>().FirstOrDefault() is { } turret)
                craft.Reach = Math.Max(craft.Reach, turret.MaxEngagementRange);
        });
        if (GridScanner.LocalBox(craft.Entity) is { } box)
        {
            // Along the cockpit's own axes: a grid can be built turned against the one who flies it, and then its "up" is another side of the box.
            var size = new Vector3D(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z) / 2;
            var pilot = new Place(Vector3D.Zero, craft.Pilot);
            double Along(Vector3D d) => Math.Abs(d.X) * size.X + Math.Abs(d.Y) * size.Y + Math.Abs(d.Z) * size.Z;
            Vector3D top = pilot.Direction(new Vector3D(0, 1, 0));
            craft.Wide = new Vector3D(Along(pilot.Direction(new Vector3D(1, 0, 0))), 0, Along(pilot.Direction(new Vector3D(0, 0, 1)))).Length();
            craft.Half = craft.HalfOwn = Along(top);
            if (Math.Abs(top.Y) < 0.9)
                Log.Write(FormattableString.Invariant($"\"{craft.Name}\": its cockpit is turned against the grid, up is ({top.X:0.##}, {top.Y:0.##}, {top.Z:0.##}); {craft.Half:0.#} m down to its underside, {craft.Wide:0.#} m to its sides."));
        }
    }

    // ------------------------------------------------------------------ orders

    private static void Obey(Session server)
    {
        (int Id, Order Order)[] orders;
        (int Id, bool Up)[] heights;
        lock (Gate)
        {
            foreach (var (id, on) in Builders)
                if (All.Values.FirstOrDefault(c => c.Id == id) is { } builder)
                {
                    builder.Builds = on;
                    if (!on && builder.Order is { Auto: true, Kind: OrderKind.Build })
                        Orders.Insert(0, (id, Idle));
                }
            Builders.Clear();
            foreach (var (id, on) in Repairers)
                if (All.Values.FirstOrDefault(c => c.Id == id) is { } mender)
                {
                    mender.Repairs = on;
                    if (!on && mender.Order is { Auto: true, Kind: OrderKind.Repair })
                        Orders.Insert(0, (id, Idle));
                }
            Repairers.Clear();
            foreach (var id in Autolands)
                if (All.Values.FirstOrDefault(c => c.Id == id) is { } craft)
                {
                    bool hovered = craft.Stays && !craft.Landed;
                    if (craft.Landed)
                        PowerUp(craft.Grid);
                    (craft.Landed, craft.Stays) = (false, false);
                    // Waiting up in the air: it comes down now, as it does when it has nothing to do.
                    if (hovered && craft.Order.Kind is OrderKind.Stop or OrderKind.TakeOff)
                    {
                        craft.Route.Set(new Order(OrderKind.Land, default, Auto: true));
                        Begin(server, craft);
                    }
                    Log.Write($"\"{craft.Name}\": autoland.");
                }
            Autolands.Clear();
            foreach (var (id, on) in Unloaders)
                if (All.Values.FirstOrDefault(c => c.Id == id) is { } grinder)
                    grinder.Unloads = on;
            Unloaders.Clear();
            foreach (var id in Flips)
                if (All.Values.FirstOrDefault(c => c.Id == id) is { Moves: true } tipped && GridScanner.Alive(tipped.Entity))
                {
                    PutAway(tipped);
                    tipped.Target = null;
                    tipped.Route.Set(null);
                    Release(tipped); // what it holds on to would hold it there
                    Press(tipped, tipped.Entity.Data, Vector3.Zero, Vector3.Zero);
                    (tipped.SettlesUntil, tipped.FlipAt) = (0, RtsView.Now + 0.5);
                }
            Flips.Clear();
            if (Orders.Count + Heights.Count == 0)
                return;
            orders = Orders.ToArray();
            heights = Heights.ToArray();
            Orders.Clear();
            Heights.Clear();
        }
        foreach (var (id, up) in heights)
            if (All.Values.FirstOrDefault(c => c.Id == id) is { Moves: true, Flies: true } flier && GridScanner.Alive(flier.Entity))
            {
                flier.Height = UnitButtons.Step(flier.Height > 0 ? flier.Height : flier.Usual, up, GridRules.ReachesSpace(flier.Drive));
                flier.ProbeAt = 0;
                // Up there already and waiting: go to the new height now.
                if (flier.Stays && flier.Order.Kind == OrderKind.Stop && !flier.Piloted)
                {
                    flier.Route.Set(new Order(OrderKind.TakeOff, default));
                    Begin(server, flier);
                }
            }
        foreach (var (id, order) in orders)
        {
            if (All.Values.FirstOrDefault(c => c.Id == id) is not { Moves: true } craft || !GridScanner.Alive(craft.Entity))
                continue;
            // Back to the ground below it, or that would count as a goal up in the air.
            Vector3D here = craft.Entity.Data.GetWorldTransform().Position;
            if (!craft.Route.Take(order.Kind == OrderKind.Stop ? null : order, order.Queued, last => order.Home(last, craft.Air ? Army.GroundAt(server, here) ?? here : here)))
                continue;
            Begin(server, craft);
            Log.Write($"\"{craft.Name}\" ({craft.Category.Title}): {order.Kind}{(craft.Flies ? ", flies" : ", drives")}, turrets reach {craft.Reach:0} m.");
        }
    }

    /// <summary>Gets ready for the order it has now.</summary>
    private static void Begin(Session server, Craft craft)
    {
        var order = craft.Order;
        PutAway(craft);
        craft.Target = null;
        craft.Backs = craft.Called = craft.Hauls = craft.Loot.Lost = false;
        craft.Depot = null;
        craft.Refused.Clear();
        (craft.Dig, craft.DugFrom, craft.Full, craft.NoRoom, craft.TryAt) = (null, null, false, false, 0);
        craft.WaitsUntil = craft.ProbeAt = craft.LookAt = craft.BackUntil = craft.StillSince = 0;
        craft.SettlesUntil = 0;
        (craft.Hover, craft.HoverAt, craft.Rises) = (null, 0, false);
        craft.Mark = craft.Entity.Data.GetWorldTransform().Position;
        craft.MarkAt = RtsView.Now + 4;
        if (order.Kind == OrderKind.Attack)
            craft.Target = order.Person != 0 ? Army.BodyOf(order.Person) : Army.GridAt(Army.Foes(SideText.TeamOf(craft.Side)), order.At);
        else if (order.Kind == OrderKind.Repair)
            craft.Target = Army.GridAt(Army.Own(SideText.TeamOf(craft.Side)), order.At) is { } meant ? Rebuilding.WholeOf(meant) : null;
        else if (order.Kind == OrderKind.Grind)
            craft.Target = Army.AnyGrid(order.At);
        else if (order.Kind is OrderKind.Store or OrderKind.Fetch)
        {
            craft.Target = PicksUp(order) ? null : Army.GridAt(Army.Own(SideText.TeamOf(craft.Side)), order.At);
            if (!craft.Wheeled)
                craft.Landed = false; // nobody has to tell it to start first
        }
        if (ReferenceEquals(craft.Target, craft.Entity))
            craft.Target = null; // not itself
        if (order.Kind == OrderKind.TakeOff)
            (craft.Stays, craft.Landed) = (true, false); // its thrusters go on again below
        else if (order.Kind is OrderKind.Land or OrderKind.Load or OrderKind.Unload)
            craft.Stays = false;
        // Where it is told to do something, not where it was when the order was given.
        if (order.Kind is OrderKind.TakeOff or OrderKind.Land or OrderKind.Load or OrderKind.Unload)
            craft.Here = GridScanner.Bounds(craft.Entity)?.Center ?? craft.Mark;
        if (order.Kind != OrderKind.Stop)
        {
            PowerUp(craft.Grid, thrusters: !craft.Landed);
            if (order.Kind is not (OrderKind.Load or OrderKind.Unload or OrderKind.Land) || craft.Air || craft.Landed && craft.Wheeled && order.HasPlace)
                Release(craft);
        }
    }

    /// <summary>Down on the ground: thrusters off, brakes on. From now on it drives on its wheels, if it has any.</summary>
    private static void SetDown(Craft craft)
    {
        craft.Landed = true;
        int off = 0;
        foreach (var entity in craft.Grid.GetAllGridsInShip().ToArray())
            entity.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<PowerableBlockComponent>(b =>
            {
                if (b.Enabled && b.Entity.TryGet<ThrusterComponent>() != null)
                {
                    b.Enabled = false;
                    off++;
                }
            }, includeSubgrids: false);
        Log.Write($"\"{craft.Name}\" landed: {off} thrusters off{(craft.Wheeled ? ", it drives on its wheels" : "")}.");
    }

    /// <summary>It has thrusters, and all are off.</summary>
    private static bool ThrustersOff(CubeGridComponent grid)
    {
        int on = 0, all = 0;
        grid.VisitAllBlocksWithComponent<ThrusterComponent>(t =>
        {
            all++;
            if (t.Entity.TryGet<PowerableBlockComponent>() is { Enabled: true })
                on++;
        });
        return all > 0 && on == 0;
    }

    /// <summary>Lets go of brakes, landing gear and connectors.</summary>
    private static void Release(Craft craft)
    {
        craft.Parked = false;
        foreach (var brake in craft.Grid.ParkingBrakes.ToArray())
            if (brake.IsParked)
                brake.RequestToggle();
    }

    /// <summary>Vehicles stay where they work: the parking brake on as soon as it stands.</summary>
    private static void Hold(Craft craft, double speed)
    {
        if (craft.Parked || Math.Abs(speed) > 0.5)
            return;
        craft.Parked = true;
        Park(craft.Grid);
    }

    /// <summary>The parking brake off again, before it drives on.</summary>
    private static void Go(Craft craft)
    {
        if (!craft.Parked)
            return;
        craft.Parked = false;
        foreach (var brake in craft.Grid.ParkingBrakes.ToArray())
            if (brake is WheelCornerModuleComponent && brake.IsParked)
                brake.RequestToggle();
    }

    private const double SecondsToSettle = 5;

    /// <summary>Down after a flight: with wheels its parking brake, else the landing gear that points down and has something to lock to.</summary>
    private static void Settle(Craft craft, double now)
    {
        if (now < craft.SettleAt)
            return;
        craft.SettleAt = now + 0.5; // the gear takes a moment to notice what is below it
        if (craft.Wheeled)
        {
            Park(craft.Grid);
            return;
        }
        Vector3D up = UpOf(craft);
        int locked = 0;
        craft.Grid.VisitAllBlocksWithComponent<MagneticBlockComponent>(gear =>
        {
            // It locks along its own underside.
            var turn = new Place(Vector3D.Zero, gear.Entity.Data.GetWorldTransform().Orientation);
            if (gear.IsLocked || gear.ReadyToLockEntity == null || Vector3D.Dot(turn.Direction(new Vector3D(0, -1, 0)), up) > -0.7)
                return;
            gear.RequestLock();
            locked++;
        });
        if (locked > 0)
            Log.Write($"\"{craft.Name}\": {locked} landing gears lock.");
    }

    private const double TippedOver = 0.3;

    /// <summary>Its own up, as whoever flies it sees it.</summary>
    private static Vector3D UpOf(Craft craft) => new Place(Vector3D.Zero, craft.Entity.Data.GetWorldTransform().Orientation).Direction(new Place(Vector3D.Zero, craft.Pilot).Direction(new Vector3D(0, 1, 0)));

    /// <summary>The order is done, on to the next one. <paramref name="doing"/>: what it says when there is none.</summary>
    private static void End(Session server, Craft craft, string doing)
    {
        PutAway(craft);
        craft.Target = null;
        if (craft.Route.Done() == null)
            craft.Doing = doing;
        else
            Begin(server, craft);
    }

    /// <summary>What it says while it has nothing to do.</summary>
    private static string Waits(Craft craft) => craft.Stays ? "Hovering, waiting for orders" : Waiting;
    private const string Waiting = "Waiting for orders";

    // ------------------------------------------------------------------ people and goods

    /// <summary>Server thread. Where a transport is and how wide, or null when it is gone.</summary>
    public static (Vector3D At, double Wide)? Transport(int id) =>
        All.Values.FirstOrDefault(c => c.Id == id) is { Moves: true } craft && GridScanner.Alive(craft.Entity) ? (GridScanner.Bounds(craft.Entity)?.Center ?? craft.Entity.Data.GetWorldTransform().Position, craft.Wide) : null;

    /// <summary>By its name: every seat of the game has the parts of a cockpit.</summary>
    private static bool ForPassengers(SeatComponent seat) => seat.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsSeat((string)block.Definition.UIData.Name ?? "");

    private static List<SeatComponent> PassengerSeats(Craft craft) => Seats(craft).Where(ForPassengers).ToList();

    private static List<SeatComponent> Seats(Craft craft)
    {
        var seats = new List<SeatComponent>();
        craft.Grid.VisitAllBlocksWithComponent<SeatComponent>(seats.Add);
        return seats;
    }

    // Who has left a seat and is to be put on the ground. The game's own way out comes first, a moment after the seat is free.
    private static readonly System.Collections.Concurrent.ConcurrentQueue<(Session Server, Entity Body, Craft Craft, double From)> Exits = new();
    private static readonly List<(Vector3D At, double Until)> Stood = new(); // server thread: where somebody was just put
    private const double SecondsToExit = 0.4, ExitGap = 1.8, ExitApart = 1.4;

    private static async System.Threading.Tasks.Task GetsOut(Craft craft, SeatComponent seat)
    {
        if (_server is not { } server || seat.Pilot is not { } body)
            return;
        bool out_ = false;
        try { out_ = await seat.TryClearPilotAsync(); }
        catch (Exception ex) { Log.Write($"Getting out of \"{craft.Name}\": {ex.Message}"); }
        Log.Write($"Somebody gets out of \"{craft.Name}\": {(out_ ? "done" : "refused by the game")}.");
        if (out_)
            Exits.Enqueue((server, body, craft, RtsView.Now + SecondsToExit));
    }

    /// <summary>Next to the craft instead of somewhere inside it, where they would have to find the door.</summary>
    private static void StepOut(Session server, double now)
    {
        Stood.RemoveAll(s => s.Until < now);
        for (int n = Exits.Count; n > 0 && Exits.TryDequeue(out var exit); n--)
        {
            if (!ReferenceEquals(exit.Server, server) || !GridScanner.Alive(exit.Body) || !GridScanner.Alive(exit.Craft.Entity) || exit.Body.TryGet<Keen.Game2.Simulation.WorldObjects.Shared.SeatableComponent>()?.CurrentSeat != null)
                continue;
            if (now < exit.From)
            {
                Exits.Enqueue(exit);
                continue;
            }
            if (Beside(server, exit.Craft) is not { } beside)
            {
                Log.Write($"No free place next to \"{exit.Craft.Name}\": they stay where the game let them out.");
                continue;
            }
            exit.Body.Data.Teleport(beside);
            exit.Body.Data.TryWrite<RigidBodyData>(default);
            Stood.Add((beside.Position, now + 4));
        }
    }

    /// <summary>A place to stand right next to a craft that is down, looking away from it; in space beside its hull. Null when there is none.</summary>
    private static WorldTransform? Beside(Session server, Craft craft)
    {
        Vector3D middle = GridScanner.Bounds(craft.Entity)?.Center ?? craft.Entity.Data.GetWorldTransform().Position;
        var down = craft.InSpace ? null : Army.PlanetUp(server, middle, reach: 1);
        Vector3D up = down ?? UpOf(craft);
        var own = craft.Grid.GetAllGridsInShip().ToArray();
        var walls = own.Where(GridScanner.Alive).Select(GridScanner.Bounds).OfType<OrientedBoundingBoxD>().ToList();
        var others = All.Values.Where(c => GridScanner.Alive(c.Entity) && !own.Contains(c.Entity)).Select(c => GridScanner.Bounds(c.Entity)).OfType<OrientedBoundingBoxD>()
            .Where(b => (b.Center - middle).Length() - b.HalfExtent.Length() < craft.Wide + 40).ToList();
        Vector3D a = (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)up), b = Vector3D.Cross(up, a);
        int places = Math.Clamp((int)(Math.PI * (craft.Wide + ExitGap)), 12, 36);
        for (int i = 0; i < places; i++)
        {
            double angle = 2 * Math.PI * ((i + 1) / 2 * (i % 2 == 0 ? 1 : -1)) / places;
            Vector3D way = a * Math.Cos(angle) + b * Math.Sin(angle), foot = middle - up * Math.Max(craft.Half - 1, 0);
            double far = 1;
            while (far < craft.Wide + 30 && walls.Any(w => w.Distance(middle + way * far) < ExitGap || w.Distance(foot + way * far) < ExitGap))
                far += 0.75;
            if (down == null)
            {
                // Nothing to stand on, but nothing in between either: a rock it is parked at.
                Vector3D free = middle + way * far;
                if (Army.Below(server, craft.Entity, middle, -way) is { } rock && (rock - middle).Length() < far + 2
                    || walls.Any(w => w.Distance(free) < 1) || others.Any(o => o.Distance(free) < 1.5) || Stood.Any(s => (s.At - free).Length() < ExitApart))
                    continue;
                return new WorldTransform(free, Quaternion.CreateFromForwardUp((Vector3)way, (Vector3)up));
            }
            // The ground there, or the roof it stands on.
            if (Army.Below(server, craft.Entity, foot + way * far + up * 2, up) is not { } firm || Math.Abs(Vector3D.Dot(firm - foot, up)) > 6)
                continue;
            if (OreWorld.UnderWater(server, firm) || walls.Any(w => w.Distance(firm + up) < 1) || others.Any(o => o.Distance(firm + up) < 1) || Stood.Any(s => (s.At - firm).Length() < ExitApart))
                continue;
            return new WorldTransform(firm + up * 0.2, Quaternion.CreateFromForwardUp((Vector3)way, (Vector3)up));
        }
        return null;
    }

    private static readonly List<(SeatComponent Seat, double Until)> Reserved = new();

    /// <summary>Server thread. Puts somebody who stands next to it into a free seat.</summary>
    public static void Seat(int id, Entity body)
    {
        double now = RtsView.Now;
        Reserved.RemoveAll(r => r.Until < now);
        if (All.Values.FirstOrDefault(c => c.Id == id) is not { } craft || !GridScanner.Alive(craft.Entity))
            return;
        var free = PassengerSeats(craft).Where(s => !s.HasPilot && Reserved.All(r => !ReferenceEquals(r.Seat, s))).ToList();
        if (free.FirstOrDefault(s => s.CanSeat(body)) is not { } seat)
        {
            string why = free.Count == 0 ? "all its seats are taken" : free.All(s => s.Entity.TryGet<PowerableBlockComponent>() is { Supplied: false }) ? "its seats have no electricity" : "its free seats are damaged or unfinished";
            Log.Write($"Nobody can get into \"{craft.Name}\": {why} ({free.Count} free).");
            if (SideText.TeamOf(craft.Side) == RtsView.Mine)
                BuildTool.Say($"Nobody can get into \"{craft.Name}\": {why}.", 5);
            return;
        }
        Reserved.Add((seat, now + 2)); // two can arrive at once
        _ = Tell(seat.TrySetPilotAsync(body), $"Somebody gets into \"{craft.Name}\"");
        craft.Riders++;
    }

    private static async System.Threading.Tasks.Task Tell(Keen.VRage.Library.Threading.Task<bool> done, string what)
    {
        try { Log.Write($"{what}: {(await done ? "done" : "refused by the game")}."); }
        catch (Exception ex) { Log.Write($"{what}: {ex.Message}"); }
    }

    /// <summary>Server thread. The nearest building of one side with containers.</summary>
    /// <param name="withRoom">Only one that can take more parts into cargo containers of its own, and that is not being ground down itself.</param>
    /// <param name="refused">Not these.</param>
    public static (Entity Entity, CubeGridComponent Grid)? Depot(Vector3D at, double reach, Team hostile, bool withRoom = false, IReadOnlySet<Entity>? refused = null) =>
        All.Values.Where(c => !c.Moves && c.Side == hostile.Side && GridScanner.Alive(c.Entity) && (c.Entity.Data.GetWorldTransform().Position - at).Length() < reach
                && refused?.Contains(c.Entity) != true
                && (withRoom ? !Wrecks.Has(c.Entity) && Inventories(c.Grid, n => n == GridRules.ContainerBlock, own: true).Any(i => (double)i.Mass.Current < (double)i.Mass.Max * 0.98) : Containers(c.Grid).Count > 0))
            .OrderBy(c => (c.Entity.Data.GetWorldTransform().Position - at).LengthSquared()).Select(c => ((Entity, CubeGridComponent)?)(c.Entity, c.Grid)).FirstOrDefault();

    /// <summary>Server thread. The containers of all buildings of one side, each once.</summary>
    public static List<InventoryComponent> Storages(Team hostile) => All.Values.Where(c => !c.Moves && c.Side == hostile.Side && GridScanner.Alive(c.Entity) && Built(c, hostile))
        .SelectMany(c => Inventories(c.Grid, GridRules.IsContainer, own: true)).Distinct().ToList();

    /// <summary>Server thread. Where the machines of all buildings of one side put what they made, before it goes into a container.</summary>
    public static List<InventoryComponent> Products(Team team)
    {
        var found = new List<InventoryComponent>();
        foreach (var building in All.Values.Where(c => !c.Moves && c.Side == team.Side && GridScanner.Alive(c.Entity) && Built(c, team)))
            building.Grid.VisitAllBlocksWithComponent<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent>(m =>
            {
                if (m.OutputInventory is { } made)
                    found.Add(made);
            }, includeSubgrids: false);
        return found;
    }

    /// <summary>The camps of the renegades are the locals' too, but what lies in those is for whoever finds it.</summary>
    private static bool Built(Craft c, Team team) => team != Team.Locals || WorldState.RivalOf(team) is { } them && c.Entity.Data.GetWorldTransform().Position is var at && them.Spots.Any(s => (s.At - at).Length() < s.Wide + 30);

    /// <summary>Server thread. The tanks for oxygen and hydrogen in all buildings of one side.</summary>
    public static List<ResourceContainerComponent> Tanks(Team hostile)
    {
        var found = new List<ResourceContainerComponent>();
        foreach (var building in All.Values.Where(c => !c.Moves && c.Side == hostile.Side && GridScanner.Alive(c.Entity)))
            building.Grid.VisitAllBlocksWithComponent<ResourceContainerComponent>(t =>
            {
                if (Costs.IsGas(t.ResourceType.Guid))
                    found.Add(t);
            }, includeSubgrids: false);
        return found;
    }

    public static List<InventoryComponent> Containers(CubeGridComponent grid) => Inventories(grid, GridRules.IsContainer);

    /// <summary>
    /// The containers a building works with. <paramref name="All"/> are also those of what is docked to it, by a connector of either kind,
    /// so liquids only start from <paramref name="Own"/>; from there liquid connectors lead on.
    /// </summary>
    public sealed record Stock(List<InventoryComponent> All, List<InventoryComponent> Own)
    {
        public List<InventoryComponent> For(ItemDefinition item) => BlockCopies.Liquids.Contains(item.Guid) ? Own : All;
    }

    /// <summary>Server thread.</summary>
    public static Stock StockOf(CubeGridComponent grid) => new(Containers(grid), Economy.Parts(grid).SelectMany(p => Inventories(p, GridRules.IsContainer, own: true)).ToList());

    /// <summary>
    /// What the blocks of a whole ship or building can hold things in. A block may have several inventories, so the
    /// game files them under names of their own, and asking a block or a grid for "the" inventory finds nothing.
    /// </summary>
    /// <param name="own">Only of this grid itself, not of what is joined to it.</param>
    public static List<InventoryComponent> Inventories(CubeGridComponent grid, Func<string, bool>? of = null, bool own = false)
    {
        var found = new List<InventoryComponent>();
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            if (of == null || of((string)b.Definition.UIData.Name ?? ""))
                foreach (var inventory in b.Entity.All<InventoryComponent>())
                    found.Add(inventory);
        }, includeSubgrids: !own);
        return found;
    }

    /// <summary>Server thread. Somebody who sits in a transport gets out. If that is up in the air it comes down first, and then everybody does.</summary>
    public static void LetOut(Entity body)
    {
        if (_server is not { } server)
            return;
        foreach (var craft in All.Values.Where(c => (!c.Moves || c.Riders > 0 || c.Piloted) && GridScanner.Alive(c.Entity)))
        {
            if (Seats(craft).FirstOrDefault(s => s.HasPilot && ReferenceEquals(s.Pilot, body)) is not { } seat)
                continue;
            Vector3D middle = GridScanner.Bounds(craft.Entity)?.Center ?? craft.Entity.Data.GetWorldTransform().Position;
            if (craft.Air && Army.GroundAt(server, middle) is { } ground && (middle - ground).Length() > craft.Half + 4)
            {
                if (!ForPassengers(seat))
                {
                    // Nobody else would land it.
                    BuildTool.Say($"Land \"{craft.Name}\" first: nobody else can steer it while you do.", 4);
                    return;
                }
                if (craft.Order.Kind != OrderKind.Unload)
                    Give(craft.Id, new Order(OrderKind.Unload, default));
                BuildTool.Say($"\"{craft.Name}\" lands first, then everybody gets out.", 4);
            }
            else
                _ = GetsOut(craft, seat);
            return;
        }
    }

    /// <summary>Takes people in, or lets them out. Standing on the ground, or still in space.</summary>
    /// <returns>True when it is done.</returns>
    private static bool Transfer(Craft craft, double now)
    {
        bool load = craft.Order.Kind == OrderKind.Load;
        Vector3D middle = GridScanner.Bounds(craft.Entity)?.Center ?? craft.Entity.Data.GetWorldTransform().Position;
        if (load && craft.Called)
        {
            int coming = Army.Coming(craft.Id);
            craft.Doing = $"Waiting for {coming} {(coming == 1 ? "soldier" : "soldiers")} to come aboard";
            return coming == 0 || now > craft.WaitUntil;
        }
        var said = new List<string>();
        var seats = PassengerSeats(craft);
        if (load)
        {
            int free = seats.Count(s => !s.HasPilot), called = free == 0 ? 0 : Army.Call(SideText.TeamOf(craft.Side), craft.Id, middle, CallReach, free);
            if (called > 0)
                said.Add($"{called} {(called == 1 ? "soldier comes" : "soldiers come")} aboard");
            else if (seats.Count > 0)
                said.Add(free == 0 ? "all seats are taken" : $"no soldier within {CallReach:0} m");
            (craft.Called, craft.WaitUntil) = (called > 0, now + SecondsToBoard);
        }
        else
        {
            int left = 0;
            foreach (var seat in seats)
                if (seat.HasPilot && seat.Pilot != null)
                {
                    _ = GetsOut(craft, seat);
                    left++;
                }
            if (left > 0)
                said.Add($"{left} got out");
        }
        string told = $"\"{craft.Name}\": {(said.Count == 0 ? load ? "has no passenger seats" : "nobody sits in it" : string.Join(", ", said))}.";
        BuildTool.Say(told, 5);
        Log.Write(told);
        return !craft.Called;
    }

    /// <param name="only">Just this, or null for everything.</param>
    private static double Move(List<InventoryComponent> from, List<InventoryComponent> into, ItemDefinition? only = null)
    {
        double moved = 0;
        foreach (var source in from)
            foreach (var item in source.Items.ToArray().Select(i => i.Definition).Distinct().Where(i => only == null || i.Guid == only.Guid).ToList())
                foreach (var target in into)
                {
                    var there = source.CountItem(item);
                    if (there <= 0)
                        break;
                    source.TransferByDef(target, item, null, there, allowPartial: true);
                    moved += (double)(there - source.CountItem(item));
                }
        return moved;
    }

    // ------------------------------------------------------------------ the autopilot

    private static void Think(Session server, Craft craft, double now)
    {
        if (craft.Piloted)
        {
            // Whoever sits in it steers.
            PutAway(craft);
            craft.Route.Set(null);
            craft.Held = craft.Stays = craft.Rises = false;
            craft.Hover = null;
            craft.Doing = "Somebody steers it";
            return;
        }
        if (craft.Order.Kind == OrderKind.Stop)
        {
            if (craft.Held)
                Halt(craft);
            else if (now < craft.SettlesUntil)
                Settle(craft, now);
            else if (craft.Air)
                KeepHeight(server, craft, now);
            if (!craft.Held && craft.Doing is "Somebody steers it" or "" or Waiting)
                craft.Doing = Waits(craft);
            if (craft.Repairs && craft.Welders > 0 && now >= craft.SearchAt && !(craft.Landed && !craft.Wheeled))
            {
                craft.SearchAt = now + 2;
                if (HurtNear(craft, craft.Entity.Data.GetWorldTransform().Position) is { } hurt)
                {
                    craft.Route.Set(hurt);
                    Begin(server, craft);
                }
            }
            return;
        }
        var data = craft.Entity.Data;
        if (!data.TryGet<RigidBodyData>(out var body) || !data.TryGet<RigidBodyMassProperties>(out var mass) || mass.InvMass == 0)
            return;
        // Landed: its thrusters stay off. It drives on its wheels, or it stays where it is until it is told to hover.
        if (craft.Landed && !craft.Wheeled && craft.Order.Kind is not (OrderKind.Land or OrderKind.Load or OrderKind.Unload))
        {
            End(server, craft, "Landed. Press Land again to hover, then it flies");
            return;
        }
        if (!craft.Held && craft.Air && !data.Has<DampeningData>())
            data.Set<DampeningData>(default);
        craft.Held = true;

        var stands = data.GetWorldTransform();
        Vector3D middle = GridScanner.Bounds(craft.Entity)?.Center ?? stands.Position;
        Vector3D gravity = data.TryGet<GravityEffectData>(out var pull) ? (Vector3D)pull.GravitySum : Vector3D.Zero;
        bool onPlanet = gravity.Length() > 0.05 && Army.GroundAt(server, middle) != null;
        craft.InSpace = !onPlanet;
        var flier = new Flier(stands.Orientation, craft.Pilot, (Vector3D)body.LinearVelocity, 1 / mass.InvMass, Vector3D.Zero, Vector3D.Zero, gravity.Length());
        Vector3D up = gravity.Length() > 0.05 ? -Vector3D.Normalize(gravity) : flier.World(new Vector3D(0, 1, 0));

        // Whom to fight, and whether they are close enough.
        if (craft.Order.Kind != OrderKind.Grind && craft.Target != null && !(GridScanner.Alive(craft.Target) && (craft.Target.TryGet<CharacterLifeComponent>() is not { } life || life.IsAlive)))
            craft.Target = null;
        if (craft.Order.Kind == OrderKind.Attack && (craft.Target == null || craft.Reach <= 0))
        {
            End(server, craft, craft.Target == null ? "Nothing left to attack" : "Has no turrets to attack with");
            return;
        }
        if (craft.Order.Kind is OrderKind.AttackMove or OrderKind.Patrol && craft.Reach > 0 && now >= craft.LookAt)
        {
            craft.LookAt = now + 0.7;
            craft.Target = Army.Foes(SideText.TeamOf(craft.Side)).Where(f => GridScanner.Alive(f.Entity) && (!f.Grid || f.Entity.TryGetDirectChilds().Length >= MinBlocks))
                .Select(f => (f.Entity, Away: (Army.AimAt(f.Entity) - middle).Length())).Where(f => f.Away < craft.Reach * 0.8).OrderBy(f => f.Away).Select(f => f.Entity).FirstOrDefault();
        }
        if (craft.Order.Kind is OrderKind.Build or OrderKind.Repair or OrderKind.Grind or OrderKind.Harvest or OrderKind.Store or OrderKind.Fetch)
        {
            if (!HasJob(craft))
            {
                // The next building site is not far, or it comes down.
                bool built = craft.Order.Kind == OrderKind.Build;
                if (craft.Order.Repeats && craft.Target == null) // a building of its haul patrol is gone
                {
                    Log.Write($"\"{craft.Name}\": a building of its haul patrol is gone.");
                    craft.Route.Set(null);
                    craft.Doing = "The haul patrol is over, a building of it is gone";
                    PutAway(craft);
                    return;
                }
                if (craft.Route.Next.Count > 0)
                    End(server, craft, Waiting);
                else if ((built && craft.Welders > 0 && craft.Builds ? Construction.Near(middle, NextSite, SideText.TeamOf(craft.Side)) : null) is { } next)
                    craft.Route.Set(new Order(OrderKind.Build, next.At, next.Id, Auto: true));
                else if (craft.Repairs && craft.Welders > 0 && HurtNear(craft, middle) is { } hurt)
                    craft.Route.Set(hurt);
                else if (craft.Air && !craft.Stays && onPlanet)
                    craft.Route.Set(new Order(OrderKind.Land, default, Auto: true)); // it sets down to wait, its thrusters stay on
                else
                    End(server, craft, built ? "Nothing left to build" : "Nothing left to do there");
                if (craft.Order.Kind != OrderKind.Stop)
                    Begin(server, craft);
                return;
            }
            Vector3D to = craft.JobAt, side = Steering.Along(to, middle, up);
            // Out of the way of a building that is to appear there.
            double beside = craft.JobWide + craft.Wide + (craft.Order.Kind == OrderKind.Build ? 8 : 3);
            // What flies stays above it, so for that only the way along the ground counts.
            bool near = craft.WorksAt is { } what && GridScanner.Bounds(what) is { } edge && edge.Distance(middle) < craft.Wide + 8 || (craft.WorksAt == null || craft.Air) && side.Length() < beside + (craft.Parked ? 8 : 5);
            if (near)
                Strike(craft, middle, now);
            else
                PutAway(craft, keepsJob: true);
            if (craft.Air)
            {
                // Right above its middle any side will do.
                Vector3D out_ = side.Length() > 1 ? side : Steering.Along(Vector3D.Zero, flier.World(new Vector3D(0, 0, -1)), up);
                if (out_.Length() > 0.1)
                    to += Vector3D.Normalize(out_) * beside;
                Fly(server, craft, data, flier, middle, to, up, onPlanet, near, now);
            }
            else
                Drive(server, craft, data, flier, middle, to, up, near, now);
            return;
        }
        bool here = craft.Order.Kind is OrderKind.TakeOff or OrderKind.Land or OrderKind.Load or OrderKind.Unload;
        Vector3D goal = here ? craft.Here : craft.Order.At;
        bool fights = false;
        if (craft.Target is { } target)
        {
            goal = Army.AimAt(target);
            Vector3D away = Steering.Along(goal, middle, up);
            double keep = Math.Max(Army.Wide(target) + craft.Wide + 8, craft.Reach * 0.55);
            fights = (goal - middle).Length() < Math.Max(craft.Reach * 0.75, keep + 5);
            // Those that fly go round it and are hard to hit; the others stand and shoot.
            if (craft.Air && away.Length() > 1)
            {
                Vector3D out_ = Vector3D.Normalize(away);
                goal += fights ? Vector3D.Normalize(out_ + Vector3D.Cross(up, out_) * 0.45) * keep : out_ * keep;
            }
        }
        if (craft.Air)
            Fly(server, craft, data, flier, middle, goal, up, onPlanet, fights, now);
        else
            Drive(server, craft, data, flier, middle, goal, up, fights, now);
    }

    private static void Drive(Session server, Craft craft, Keen.VRage.DCS.Accessors.DEntityContext data, Flier flier, Vector3D middle, Vector3D goal, Vector3D up, bool fights, double now)
    {
        Vector3D way = Steering.Along(middle, goal, up), forward = flier.World(new Vector3D(0, 0, -1));
        double speed = Vector3D.Dot(flier.Speed, forward);
        if (fights)
        {
            craft.Doing = craft.Job ?? $"Attacking {Army.NameOf(craft.Target!)}";
            Brake(data, craft, speed);
            Hold(craft, speed);
            (craft.Mark, craft.MarkAt) = (middle, now + 4);
            return;
        }
        if (craft.Order.Kind is OrderKind.Load or OrderKind.Unload)
        {
            Brake(data, craft, speed);
            Hold(craft, speed);
            if (Math.Abs(speed) < 0.5 && Transfer(craft, now))
                End(server, craft, Waiting);
            return;
        }
        if (craft.Order.Kind is OrderKind.Land or OrderKind.TakeOff || craft.Target == null && craft.Job == null && way.Length() < Math.Max(4, craft.Wide * 0.7))
        {
            End(server, craft, Waiting);
            return;
        }
        if (Vector3D.Dot(flier.World(new Vector3D(0, 1, 0)), up) < 0.3)
        {
            craft.Doing = "Has tipped over, press Flip";
            return;
        }
        Go(craft);
        // Not getting anywhere: back out for a moment and try again.
        if (now > craft.MarkAt)
        {
            if ((middle - craft.Mark).Length() < 1.5)
                craft.BackUntil = now + 3;
            (craft.Mark, craft.MarkAt) = (middle, now + (craft.BackUntil > now ? 6 : 4));
        }
        var target = craft.WorksAt;
        Vector3D to = Piloting.Around(middle, goal, up, All.Values.Where(c => !ReferenceEquals(c, craft) && !ReferenceEquals(c.Entity, target) && GridScanner.Alive(c.Entity)).Select(c => Round(c.Entity, craft.Wide + 2)));
        way = Steering.Along(middle, to, up);
        craft.Backs = Piloting.Backs(way, up, forward, craft.Backs);
        var (wheel, pedal) = Piloting.Drive(way, up, forward, speed, craft.Backs || now < craft.BackUntil);
        craft.Doing = Goes(craft);
        Press(craft, data, (Vector3)new Place(Vector3D.Zero, craft.Pilot).Direction(new Vector3D(wheel, 0, -pedal)), Vector3.Zero);
    }

    private const double NextSite = 300; // metres

    /// <summary>To the next thing that is damaged, but not to itself.</summary>
    private static Order? HurtNear(Craft craft, Vector3D at) =>
        Rebuilding.Near(at, NextSite, SideText.TeamOf(craft.Side), craft.Entity) is { } hurt ? new Order(OrderKind.Repair, hurt, Auto: true) : null;

    /// <summary>Finds out what there is to do where it was sent.</summary>
    private static bool HasJob(Craft craft)
    {
        craft.Job = null;
        if (PicksUp(craft.Order))
        {
            if (!craft.Carries || craft.Mended)
                return false;
            if (craft.Hauls && Brings(craft, craft.Entity.Data.GetWorldTransform().Position))
                return true;
            (craft.Job, craft.JobAt, craft.JobWide) = ("Picking up what lies on the ground", craft.Order.At, 0);
            return true;
        }
        if (craft.Order.Kind is OrderKind.Store or OrderKind.Fetch)
        {
            if (!craft.Carries || craft.Mended || craft.Target == null || GridScanner.Bounds(craft.Target) is not { } there)
                return false;
            string name = Army.NameOf(craft.Target);
            bool loads = craft.Order.Kind == OrderKind.Fetch;
            (craft.Job, craft.JobAt, craft.JobWide) = (craft.WaitsUntil > 0 ? loads ? $"Waiting for goods at {name}" : $"Waiting until something fits into {name}" : loads ? $"Loading from {name}" : $"Unloading into {name}",
                there.Center, new Vector3D(there.HalfExtent.X, 0, there.HalfExtent.Z).Length());
            return true;
        }
        if (craft.Order.Kind == OrderKind.Harvest)
            return Harvests(craft);
        bool builds = craft.Order.Kind == OrderKind.Build;
        if (builds ? craft.Welders == 0 : (craft.Order.Kind == OrderKind.Repair ? craft.Welders : craft.Grinders) == 0 || craft.Target == null)
            return false;
        if (builds)
        {
            if (Construction.Find(craft.Order.Person) is not { } site)
                return false;
            (craft.Job, craft.JobAt, craft.JobWide) = ($"Building \"{site.Name}\"", site.At, site.Wide);
            return true;
        }
        if (craft.Order.Kind == OrderKind.Grind)
        {
            Vector3D at = craft.Entity.Data.GetWorldTransform().Position;
            Wrecks.Begin(craft.Target!);
            if (!Wrecks.Stands(craft.Target!) && Wrecks.Next(craft.Target!, at) is { } rest)
                craft.Target = rest;
            // Full, or nothing left to grind: to a storage with it.
            if (craft.Unloads && !craft.Hauls && !craft.Loot.Lost && craft.Loot.Carried > 0 && !Wrecks.Stands(craft.Target!))
                craft.Hauls = true;
            if (craft.Hauls && Brings(craft, at))
                return true;
            if (!Wrecks.Stands(craft.Target!))
                return false;
        }
        if (craft.Mended || craft.Target == null || GridScanner.Bounds(craft.Target) is not { } box)
            return false;
        (craft.Job, craft.JobAt, craft.JobWide) = ($"{(craft.Order.Kind != OrderKind.Repair ? "Grinding down" : craft.Lacks != null ? "Can't repair" : "Repairing")} {Army.NameOf(craft.Target!)}{(craft.Lacks != null ? $", {craft.Lacks}" : "")}",
            box.Center, new Vector3D(box.HalfExtent.X, 0, box.HalfExtent.Z).Length());
        return true;
    }

    /// <summary>To the nearest storage with room, or the next one when that is full or can't be reached.</summary>
    /// <returns>False when it is all there, or there is nowhere to bring it.</returns>
    private static bool Brings(Craft craft, Vector3D at)
    {
        if (craft.Loot.Carried > 0 && (craft.Depot is not { } known || !GridScanner.Alive(known.Entity)))
            Next();
        else if (craft.Depot is { } far && RtsView.Now > craft.HaulUntil)
        {
            Log.Write($"{Army.NameOf(craft.Entity)}: can't get to {Army.NameOf(far.Entity)}, looks for another storage.");
            craft.Refused.Add(far.Entity);
            Next();
        }

        void Next()
        {
            craft.Depot = Depot(at, HaulReach, SideText.TeamOf(craft.Side), withRoom: true, craft.Refused);
            // Water and oil go into liquid containers, and conveyors can lead on to where there is room.
            if (craft.Order.Kind == OrderKind.Harvest && (craft.Depot == null || craft.Order.DigsWith == Army.Pump))
                craft.Depot = Depot(at, HaulReach, SideText.TeamOf(craft.Side), withRoom: false, craft.Refused);
            craft.HaulUntil = RtsView.Now + 90 + (craft.Depot is { } to ? (to.Entity.Data.GetWorldTransform().Position - at).Length() / 3 : 0);
        }
        if (craft.Loot.Carried > 0 && craft.Depot is { } depot && GridScanner.Bounds(depot.Entity) is { } storage)
        {
            (craft.Job, craft.JobAt, craft.JobWide) = ($"Bringing {craft.Loot.Carried} pieces to {Army.NameOf(depot.Entity)}", storage.Center, new Vector3D(storage.HalfExtent.X, 0, storage.HalfExtent.Z).Length());
            return true;
        }
        (craft.Hauls, craft.Depot, craft.Loot.Lost) = (false, null, craft.Loot.Carried > 0);
        craft.Refused.Clear();
        return false;
    }

    /// <summary>What there is to do at the ore: dig, or bring away what it has when it is full or everything is dug up.</summary>
    private static bool Harvests(Craft craft)
    {
        var order = craft.Order;
        int tools = order.DigsWith == Army.Pump ? craft.Pumps : craft.Drills;
        if (tools == 0 || craft.Mended || order.Ore is not { } ore)
            return false;
        Vector3D at = craft.Entity.Data.GetWorldTransform().Position;
        if (craft.Hauls)
        {
            if (Brings(craft, at))
                return true;
            // It never throws ore away.
            (craft.NoRoom, craft.Loot.Lost, craft.TryAt) = (craft.Loot.Lost, false, RtsView.Now + Army.HaulAgain);
        }
        if (craft.Full && craft.Loot.Stow(Holds(craft), at))
            craft.Full = false;
        if (craft.Dig is { Rest: null } empty && empty.Bank < 1)
        {
            if (!craft.Unloads || craft.NoRoom || craft.Loot.Carried == 0)
                return false;
            craft.Hauls = true;
            if (Brings(craft, at))
                return true;
            craft.Loot.Lost = false;
            return false;
        }
        double perMinute = Rate(craft, tools);
        (craft.Job, craft.JobAt, craft.JobWide) = (!craft.Full ? FormattableString.Invariant($"Digging {BlockCatalog.Text(ore.DisplayName)}, {perMinute:0} per minute")
            : !craft.Unloads ? "Full, Unload is off" : craft.NoRoom ? $"Full, and no storage with room is within {HaulReach:0} m" : craft.Loot.Carried == 0 ? "Nothing on it has room for this" : "Full", order.At, 1);
        return true;
    }

    /// <summary>One drill block is as fast as several miners, as with welders.</summary>
    private static double Rate(Craft craft, int tools) =>
        RtsView.Rules.MinerPerMinute * RtsView.Rules.CraftToolSpeed * tools * OreMap.SpeedAt(craft.Dig?.Rest?.Depth ?? craft.Order.Depth, RtsView.Rules.HalfSpeedDepth);

    /// <summary>Digs ore up next to it, as people do, and puts it into its containers.</summary>
    private static void Scoop(Craft craft, Vector3D at, double now)
    {
        double passed = now - craft.StrokeAt;
        if (passed < 0.5 || _server is not { } server || craft.Order.Ore is not { } ore || Army.PlanetUp(server, at) is not { } up)
            return;
        craft.StrokeAt = now;
        if (craft.Full)
        {
            if (craft.Route.Next.Count > 0 && (!craft.Unloads || craft.NoRoom || craft.Loot.Carried == 0))
                craft.Mended = true; // on to what else it was told
            else if (craft.Unloads && now >= craft.TryAt)
                craft.Hauls = true;
            return;
        }
        Vector3D spot = craft.Order.At;
        if (craft.Dig == null)
        {
            if (Ores.At(spot, up) is not { } found || !ReferenceEquals(found.Item, ore))
            {
                // The ground is still being looked at, or somebody else was faster.
                if (craft.TryAt == 0)
                    craft.TryAt = now + 20;
                craft.Mended = now > craft.TryAt && Ores.Knows(spot);
                return;
            }
            (craft.Dig, craft.TryAt) = (Dig.Of(found.Body), 0);
        }
        if (!ReferenceEquals(craft.DugFrom, Ores.LastSearch) && Ores.Knows(spot))
        {
            craft.DugFrom = Ores.LastSearch;
            craft.Dig.Rest = Mining.Rest(craft.Dig, Ores.Bodies, spot, up, double.PositiveInfinity);
            // What drives leaves the ground it stands on, or it falls into its own hole.
            if (!craft.Air)
                craft.Dig.Rest = Mining.Spare(craft.Dig.Rest, Army.GroundAt(server, at) ?? spot, up, craft.Wide + 1);
        }
        craft.Dig.Wait(Rate(craft, craft.Order.DigsWith == Army.Pump ? craft.Pumps : craft.Drills), Math.Min(passed, 1));
        Mines.Work(server, craft.Dig, ore, Army.GroundAt(server, at) ?? spot, up, craft.Wide + 1, shaft: false);
        int due = Mines.Due(craft.Dig);
        craft.Loot.Add(ore, due);
        var holds = Holds(craft);
        if (craft.Loot.Stow(holds, at))
            return;
        craft.Full = true;
        int all = holds.Sum(h => (int)(double)h.CountItem(ore));
        craft.Loot.Dug(ore, all, all); // also what it had before the world was loaded
    }

    /// <summary>It is to pick up what lies on the ground, not to load from a building.</summary>
    private static bool PicksUp(Order order) => order is { Kind: OrderKind.Fetch, Person: 0 };

    private const double PickReach = 10; // metres around the place clicked

    /// <summary>One floating item after the other goes into its containers. When full, and at the end, it unloads if it does that by itself.</summary>
    private static void Gather(Craft craft, Vector3D at, double now)
    {
        if (now - craft.StrokeAt < 0.5 || _server is not { } server)
            return;
        craft.StrokeAt = now;
        var own = Containers(craft.Grid);
        var lying = Army.Lying(server, craft.Order.At, at, PickReach);
        if (lying != null && Army.Lift(server, lying, own, craft.Loot) != null)
            return;
        if (craft.Unloads && !craft.Loot.Lost)
        {
            if (lying != null)
                craft.Loot.Own(own, Army.IsTool);
            if (craft.Loot.Carried > 0)
            {
                craft.Hauls = true;
                return;
            }
        }
        craft.Mended = true;
        if (craft.Side == Side.Yours)
            BuildTool.Say($"\"{craft.Name}\": {(lying == null ? "nothing more lies there to pick up" : craft.Unloads ? $"full, and no storage with room is within {HaulReach:0} m" : "full, and Unload is not automatic")}.", 5);
    }

    /// <summary>Works with its tools on what is next to it.</summary>
    private static void Strike(Craft craft, Vector3D at, double now)
    {
        if (PicksUp(craft.Order) && !craft.Hauls)
        {
            Gather(craft, at, now);
            return;
        }
        if (!PicksUp(craft.Order) && craft.Order.Kind is OrderKind.Store or OrderKind.Fetch)
        {
            if (now - craft.StrokeAt < 0.5 || craft.Target?.TryGet<CubeGridComponent>() is not { } building)
                return;
            craft.StrokeAt = now;
            bool loads = craft.Order.Kind == OrderKind.Fetch;
            var (own, theirs) = (Containers(craft.Grid), Containers(building));
            double moved = loads ? Move(theirs, own, craft.Order.Ore) : Move(own, theirs);
            if (moved <= 0 && craft.Order.Repeats)
            {
                if (craft.WaitsUntil == 0)
                    craft.WaitsUntil = now + SecondsToWait;
                if (now < craft.WaitsUntil)
                    return;
            }
            craft.Mended = true;
            string told = moved <= 0 ? $"\"{craft.Name}\": {(loads ? $"{Army.NameOf(craft.Target)} has {(craft.Order.Ore is { } only ? $"no {BlockCatalog.Text(only.DisplayName)}" : "nothing")} that fits in" : $"nothing to unload, or {Army.NameOf(craft.Target)} is full")}."
                : $"\"{craft.Name}\": {moved:0} {(loads ? "taken from" : "brought to")} {Army.NameOf(craft.Target)}.";
            if (!craft.Order.Repeats && craft.Side == Side.Yours)
                BuildTool.Say(told, 5);
            if (moved > 0 || !craft.Order.Repeats)
                Log.Write(told);
            return;
        }
        if (craft.Hauls)
        {
            PutAway(craft, keepsJob: true);
            if (now - craft.StrokeAt < 0.5)
                return;
            craft.StrokeAt = now;
            craft.HaulUntil = now + 30; // it is there
            if (craft.Depot is { } depot && craft.Loot.Unload(Holds(craft), depot.Grid) == 0 && craft.Loot.Carried > 0)
            {
                craft.Refused.Add(depot.Entity); // the next one then
                craft.Depot = null;
            }
            return;
        }
        if (craft.Order.Kind == OrderKind.Harvest)
        {
            Scoop(craft, at, now);
            return;
        }
        if (craft.Lit.Count == 0)
            craft.Grid.VisitAllBlocksWithComponent<IntegrityBlockToolComponent>(t =>
            {
                // Only so one sees them at work. They go off again when it leaves.
                if (t.Entity.TryGet<PowerableBlockComponent>() is { Enabled: false } tool && t.Entity.TryGet<CubeBlockComponent>() is { } block
                    && GridRules.IsWelder((string)block.Definition.UIData.Name ?? "") == (craft.Order.Kind != OrderKind.Grind))
                {
                    tool.Enabled = true;
                    craft.Lit.Add(tool);
                }
            });
        double passed = now - craft.StrokeAt;
        if (passed < 0.5)
            return;
        craft.StrokeAt = now;
        double seconds = Math.Min(passed, 1) * RtsView.Rules.CraftToolSpeed * (craft.Order.Kind == OrderKind.Grind ? craft.Grinders : craft.Welders);
        if (craft.Order.Kind == OrderKind.Build)
            Construction.Help(craft.Order.Person, seconds);
        else if (craft.Target?.TryGet<CubeGridComponent>() is { } grid)
        {
            if (craft.Order.Kind == OrderKind.Grind)
            {
                Army.TakeApart(craft.Target, grid, at, seconds, craft.Loot, SideText.TeamOf(craft.Side));
                if (!craft.Loot.Stow(Holds(craft), GridScanner.Bounds(craft.Target)?.Center ?? at) && !craft.Loot.Lost)
                    (craft.Hauls, craft.Loot.Lost) = (craft.Unloads, !craft.Unloads);
            }
            else
            {
                Team hostile = SideText.TeamOf(craft.Side);
                craft.Mended = !Army.Mend(grid, at, seconds, hostile, out string? lacks);
                bool leaves = craft.Order.Auto && lacks != null && lacks != Rebuilding.InTheWay;
                craft.Mended |= leaves; // it looks for other work until there is enough again
                if (lacks != null && craft.Lacks == null && !hostile && (!leaves || Rebuilding.Rest(craft.Target)))
                    BuildTool.Say($"Can't repair {Army.NameOf(craft.Target)}, {lacks}.", 6);
                craft.Lacks = lacks;
            }
        }
    }

    private const double HaulReach = 2000; // metres

    /// <summary>Where it keeps what it grinds off or digs up: its containers, then the tools themselves.</summary>
    private static List<InventoryComponent> Holds(Craft craft)
    {
        var holds = Containers(craft.Grid);
        holds.AddRange(Inventories(craft.Grid, n => GridRules.IsGrinder(n) || GridRules.IsDrill(n)));
        return holds;
    }

    private static void PutAway(Craft craft, bool keepsJob = false)
    {
        foreach (var tool in craft.Lit)
            if (GridScanner.Alive(tool.Entity))
                tool.Enabled = false;
        craft.Lit.Clear();
        if (!keepsJob)
            (craft.Job, craft.Mended, craft.Lacks) = (null, false, null);
    }

    private static string Goes(Craft craft) => craft.Job != null ? $"On the way, then: {char.ToLowerInvariant(craft.Job[0])}{craft.Job[1..]}" : craft.Target != null ? $"Attacking {Army.NameOf(craft.Target)}"
        : craft.Order.Kind switch { OrderKind.AttackMove => "Advancing", OrderKind.Patrol => "On patrol", _ => "On the way" };

    private static (Vector3D At, double Radius) Round(Entity entity, double more) =>
        GridScanner.Bounds(entity) is { } box ? (box.Center, new Vector3D(box.HalfExtent.X, 0, box.HalfExtent.Z).Length() + more) : (entity.Data.GetWorldTransform().Position, more);

    /// <summary>Against the way it rolls, which the wheels take as braking.</summary>
    private static void Brake(Keen.VRage.DCS.Accessors.DEntityContext data, Craft craft, double speed) =>
        Press(craft, data, (Vector3)new Place(Vector3D.Zero, craft.Pilot).Direction(new Vector3D(0, 0, Math.Abs(speed) < 0.3 ? 0 : Math.Sign(speed))), Vector3.Zero);

    private static void Fly(Session server, Craft craft, Keen.VRage.DCS.Accessors.DEntityContext data, Flier flier, Vector3D middle, Vector3D goal, Vector3D up, bool onPlanet, bool fights, double now)
    {
        if (!data.TryGet<MaxThrustData>(out var most))
        {
            craft.Doing = "Its thrusters don't work";
            return;
        }
        flier = flier with { Plus = (Vector3D)most.Regular.Positive, Minus = (Vector3D)most.Regular.Negative };
        double lift = flier.Push(new Vector3D(0, 1, 0));
        if (flier.Gravity > 0.05 && lift < flier.Gravity * 1.02)
        {
            craft.Doing = lift <= 0 ? "Its thrusters have no power" : "Too heavy to fly here";
            Press(craft, data, Vector3.Zero, Vector3.Zero);
            // Standing there with too much on board, it still has to be possible to take that out.
            if (craft.Order.Kind is OrderKind.Load or OrderKind.Unload && flier.Speed.Length() < 0.5 && Transfer(craft, now))
                End(server, craft, Waiting);
            return;
        }
        Vector3D wanted, look;
        bool shifts = craft.Order.Kind is OrderKind.Load or OrderKind.Unload, landing = shifts || craft.Order.Kind == OrderKind.Land;
        // More to come after this: it flies through, without landing or stopping.
        bool passes = craft.Target == null && craft.Job == null && !landing && craft.Order.Kind != OrderKind.TakeOff && craft.Route.Next.Count > 0;
        // Up into space: told so with the last height, or sent somewhere out there (an asteroid, another planet's moon) if it can fly in space.
        bool goalInSpace = !landing && craft.Order.Kind != OrderKind.TakeOff && craft.Target == null && craft.Job == null && Army.PlanetUp(server, goal, reach: 1) == null;
        bool toSpace = double.IsInfinity(craft.Height) || goalInSpace && GridRules.ReachesSpace(craft.Drive);
        if (!onPlanet)
        {
            // Out of the planet's reach it is free of it: from now on it flies straight to wherever it is sent, in space or down to any planet or moon.
            if (double.IsInfinity(craft.Height))
            {
                craft.Height = 0;
                Log.Write($"\"{craft.Name}\" is in space.");
            }
            Vector3D way = goal - middle;
            // Told to land: down into the reach of the nearest planet first.
            if (craft.Order.Kind == OrderKind.Land && Army.PlanetUp(server, middle) is { } back)
                way = -back * 500;
            if (shifts && flier.Speed.Length() < 1)
            {
                Press(craft, data, Vector3.Zero, Vector3.Zero);
                if (Transfer(craft, now))
                    End(server, craft, Waiting);
                return;
            }
            if (!shifts && craft.Target == null && craft.Job == null && way.Length() < (passes ? Math.Max(10, craft.Wide) : 4))
            {
                End(server, craft, Waiting);
                return;
            }
            wanted = Piloting.Glide(flier, way);
            look = fights ? (craft.Job != null ? craft.JobAt : Army.AimAt(craft.Target!)) - middle : way;
            up = Vector3D.Zero; // none in space
            craft.Doing = fights && craft.Job != null ? craft.Job : Goes(craft);
        }
        else
        {
            Vector3D way = Steering.Along(middle, goal, up);
            if (now >= craft.ProbeAt)
            {
                craft.ProbeAt = now + SecondsBetweenProbes;
                Probe(server, craft, middle, way, up, flier.Speed);
                // A goal high up is not the ground: go there, and stay.
                double above = Army.GroundAt(server, goal) is { } below ? Vector3D.Dot(goal - below, up) : 0;
                bool here = landing || craft.Order.Kind == OrderKind.TakeOff;
                craft.High = craft.Target == null && craft.Job == null && !here && above > 60;
                craft.Cruise = craft.Job != null ? Math.Max(craft.Usual, craft.Target != null ? above : 0) : craft.High ? above : Math.Max(craft.Height > 0 ? craft.Height : craft.Usual, craft.Target != null ? above : 0);
            }
            if (toSpace && !landing)
                craft.Cruise = double.PositiveInfinity; // all the way out of the planet's reach
            double height = Vector3D.Dot(middle - craft.Floor, up) - craft.Half;
            if (passes && way.Length() < Math.Max(12, craft.Wide))
            {
                End(server, craft, Waits(craft));
                return;
            }
            bool there = craft.Target == null && craft.Job == null && !passes && way.Length() < Math.Max(2.5, craft.Wide * 0.25), up_ = craft.High || craft.Stays || toSpace && !landing, land = there && !up_;
            if (there && up_ && Math.Abs(height - craft.Cruise) < 3)
            {
                End(server, craft, Waits(craft));
                return;
            }
            if (land)
            {
                // Down, or standing on something for a while.
                bool still = height < craft.Wide + 6 && flier.Speed.Length() < 0.3;
                craft.StillSince = !still ? 0 : craft.StillSince == 0 ? now : craft.StillSince;
                if (height < 0.4 || still && now - craft.StillSince > 1.5)
                {
                    if (shifts)
                    {
                        Press(craft, data, Vector3.Zero, Vector3.Zero);
                        craft.StillSince = now - 2; // stays down while people get in
                        if (!Transfer(craft, now))
                            return;
                    }
                    // Told to land: it stays down with its thrusters off until it is told to hover.
                    if (craft.Order is { Kind: OrderKind.Land, Auto: false })
                        SetDown(craft);
                    End(server, craft, craft.Landed ? "Landed" : Waiting);
                    if (craft.Order.Kind == OrderKind.Stop)
                        craft.SettlesUntil = now + SecondsToSettle;
                    return;
                }
            }
            wanted = Piloting.Cruise(flier, way, up, height, craft.Cruise, land, toSpace && !land ? Piloting.FastFlight : 10);

            look = fights ? Steering.Along(middle, craft.Job != null ? craft.JobAt : Army.AimAt(craft.Target!), up) : land || way.Length() < 5 ? Vector3D.Zero : way;
            craft.Doing = fights && craft.Job != null ? craft.Job : land ? "Landing" : toSpace && craft.Target == null && craft.Job == null ? "Climbing to space" : craft.Target == null && height < craft.Cruise * 0.5 ? "Taking off" : craft.Order.Kind == OrderKind.TakeOff ? height > craft.Cruise ? "Going down" : "Climbing" : Goes(craft);
        }
        if (fights)
            wanted *= 0.5; // steady enough to hit something
        Press(craft, data, (Vector3)Piloting.Thrust(flier, wanted), (Vector3)Piloting.Spin(flier, look, up));
    }

    // ------------------------------------------------------------------ upright again

    /// <summary>
    /// Moves it, with its wheels, what hangs on it and who sits in it, the way the game's fast travel does: upright, onto
    /// fairly level ground some way off, so that it does not fall back into the hole it was in.
    /// </summary>
    private static void SetUpright(Session server, Craft craft, double now)
    {
        craft.FlipAt = 0;
        void Fails(string why)
        {
            Log.Write($"\"{craft.Name}\" can't be set upright: {why}.");
            if (SideText.TeamOf(craft.Side) == RtsView.Mine)
                BuildTool.Say($"\"{craft.Name}\" can't be set upright: {why}.", 5);
        }
        var stands = craft.Entity.Data.GetWorldTransform();
        Vector3D middle = GridScanner.Bounds(craft.Entity)?.Center ?? stands.Position;
        if (Army.PlanetUp(server, middle, reach: 1) is not { } up || server.TryGet<IFindConnectedEntities>() is not { } finder)
        {
            Fails("there is no ground below it");
            return;
        }
        if (craft.Grid.ParkingBrakes.Any(b => b.IsParked && b is not WheelCornerModuleComponent))
        {
            Fails("it is still locked to something");
            return;
        }
        var parts = new List<Entity>();
        using (var found = Keen.VRage.Library.Memory.Buffer.Inline8<Entity>("CombatEngineersFlip"))
        {
            finder.FindConnectedEntities(craft.Entity, found, new IFindConnectedEntities.SearchArguments { IncludeRoot = true, IncludeConstrained = true, IncludeSeatable = true });
            foreach (var one in found)
                parts.Add(one);
        }
        if (parts.Any(p => p.TryGet<CubeGridComponent>() != null && GridScanner.Fixed(p)))
        {
            Fails("it hangs on a building");
            return;
        }
        // Only what can move: never the ground.
        parts.RemoveAll(p => !GridScanner.Alive(p) || p.TryGet<CharacterLifeComponent>() == null && !(p.Data.TryGet<RigidBodyMassProperties>(out var mass) && mass.InvMass > 0));

        // All of it, along the axes of its cockpit.
        var old = new Place(stands.Position, stands.Orientation);
        Place eyes = old * new Place(Vector3D.Zero, craft.Pilot), seen = eyes.Inverse;
        Vector3D low = new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity), high = -low;
        var corners = new Vector3D[8];
        foreach (var part in parts)
            if (GridScanner.Bounds(part) is { } box)
            {
                box.GetCorners(corners);
                foreach (var corner in corners)
                {
                    Vector3D p = seen.Point(corner);
                    low = new(Math.Min(low.X, p.X), Math.Min(low.Y, p.Y), Math.Min(low.Z, p.Z));
                    high = new(Math.Max(high.X, p.X), Math.Max(high.Y, p.Y), Math.Max(high.Z, p.Z));
                }
            }
        if (parts.Count == 0 || low.X > high.X || FreeSpot(server, craft, parts, middle, up, high - low) is not { } spot)
        {
            Fails("there is no level and free ground around it");
            return;
        }
        Vector3 heading = (Vector3)eyes.Direction(new Vector3D(0, 0, -1));
        var turn = new Place(Vector3D.Zero, SitePlanner.Upright(heading, (Vector3)spot.Up, 0));
        Vector3D foot = new((low.X + high.X) / 2, low.Y, (low.Z + high.Z) / 2);
        var there = new Place(spot.At - turn.Direction(foot), turn.Turn) * new Place(Vector3D.Zero, craft.Pilot).Inverse;
        foreach (var (part, goes) in parts.Select(p => (p, there * (old.Inverse * PlaceOf(p)))).ToList())
        {
            part.Data.Teleport(new WorldTransform(goes.At, goes.Turn));
            part.Data.TryWrite<RigidBodyData>(default);
        }
        // It comes to rest by itself, and then its brakes go on.
        craft.Tipped = craft.Stays = craft.Parked = craft.Rises = false;
        craft.Hover = null;
        (craft.Held, craft.SettlesUntil, craft.Doing) = (true, now + SecondsToSettle, Waiting);
        craft.Entity.TryGet<GridPhysicsComponent>()?.SetAlwaysActive(true);
        if (craft.Air && craft.Order.Kind == OrderKind.Stop) // not told anything new meanwhile
        {
            // Its dampeners would hold it there, half a metre up.
            craft.Route.Set(new Order(OrderKind.Land, default, Auto: true));
            Begin(server, craft);
        }
        Log.Write($"\"{craft.Name}\" was set upright {(spot.At - middle).Length():0} m away, {parts.Count} parts.");
    }

    private static Place PlaceOf(Entity entity) => entity.Data.GetWorldTransform() is var at ? new Place(at.Position, at.Orientation) : Place.Same;

    /// <summary>The nearest free and fairly level place around it, half a metre above the ground, and how the ground leans there.</summary>
    private static (Vector3D At, Vector3D Up)? FreeSpot(Session server, Craft craft, List<Entity> parts, Vector3D middle, Vector3D up, Vector3D size)
    {
        double wide = new Vector3D(size.X, 0, size.Z).Length() / 2, step = wide * 0.7, least = double.PositiveInfinity;
        var taken = server.GetEntitiesOfType<CubeGridComponent>().Where(e => GridScanner.Alive(e) && !parts.Contains(e)).Select(GridScanner.Bounds).OfType<OrientedBoundingBoxD>()
            .Where(b => (b.Center - middle).Length() - b.HalfExtent.Length() < wide * 8 + 60).ToList();
        Vector3D a = (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)up), b = Vector3D.Cross(up, a);
        (Vector3D, Vector3D)? best = null;
        for (int ring = 0; ring < 4; ring++)
            for (int i = 0; i < 12; i++)
            {
                double angle = (i + ring * 0.5) * Math.PI / 6, away = Math.Max(12, wide * 2 + 6) + ring * (wide + 4);
                if (Army.GroundAt(server, middle + (a * Math.Cos(angle) + b * Math.Sin(angle)) * away) is not { } ground || OreWorld.UnderWater(server, ground))
                    continue;
                var heights = new List<double>(9);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        // What is really there: holes that were dug, rocks, trees.
                        if (Army.Below(server, craft.Entity, ground + (a * x + b * z) * step + up * 12, up) is { } firm)
                            heights.Add(Vector3D.Dot(firm - ground, up));
                if (heights.Count < 9 || taken.Any(t => t.Distance(ground) < wide + 2))
                    continue;
                Vector3D leans = Sight.Leaning(heights, step, up, a, b);
                double tilt = Math.Acos(Math.Clamp(Vector3D.Dot(leans, up), -1, 1)) * 180 / Math.PI, middling = heights.Average(), rough = 0;
                for (int n = 0; n < 9; n++)
                    rough = Math.Max(rough, heights[n] - middling - Vector3D.Dot((a * (n / 3 - 1) + b * (n % 3 - 1)) * step, -(leans - up * Vector3D.Dot(leans, up)) / Vector3D.Dot(leans, up)));
                double bad = rough * 3 + tilt / 5 + Math.Max(0, -middling) + ring;
                if (tilt > 25 || rough > 2.5 || bad >= least)
                    continue;
                (best, least) = ((ground + up * middling + leans * (rough + 0.5), leans), bad);
            }
        return best;
    }

    /// <summary>Hangs on a rotor, piston or hinge of another grid: it is part of that craft, not one of its own.</summary>
    private static bool Attached(CubeGridComponent grid)
    {
        bool on = false;
        grid.VisitAllBlocksWithComponent<MechanicalTopComponent>(top => on |= top.IsConnected, includeSubgrids: false);
        return on;
    }

    /// <summary>The highest ground and the highest roof below it and on the next seconds of its way, along "up".</summary>
    private static void Probe(Session server, Craft craft, Vector3D middle, Vector3D way, Vector3D up, Vector3D speed)
    {
        // Its own parts on rotors and pistons, and what is docked to it, are not in its way.
        var own = craft.Grid.GetAllGridsInShip().ToHashSet();
        // Its underside: also what hangs below it, a drill head on a rotor.
        double half = craft.HalfOwn;
        Span<Vector3D> corners = stackalloc Vector3D[8];
        foreach (var part in own)
            if (!ReferenceEquals(part, craft.Entity) && part.TryGet<CubeGridComponent>() is { } partGrid && Attached(partGrid) && GridScanner.Bounds(part) is { } box)
            {
                box.GetCorners(corners);
                foreach (var corner in corners)
                    half = Math.Max(half, Math.Min(Vector3D.Dot(middle - corner, up), craft.HalfOwn + 50));
            }
        craft.Half = half;
        double far = way.Length(), ahead = Math.Min(far, 30 + speed.Length() * 4), floor = double.NegativeInfinity;
        Vector3D along = far < 1 ? Vector3D.Zero : way / far;
        for (int i = 0; i <= 4; i++)
        {
            Vector3D at = middle + along * (ahead * i / 4);
            if (Army.GroundAt(server, at) is { } ground)
                floor = Math.Max(floor, Vector3D.Dot(ground - middle, up));
        }
        foreach (var other in All.Values)
        {
            if (ReferenceEquals(other, craft) || own.Contains(other.Entity) || !GridScanner.Alive(other.Entity) || GridScanner.Bounds(other.Entity) is not { } box)
                continue;
            Vector3D off = Steering.Along(middle, box.Center, up);
            double next = Math.Clamp(Vector3D.Dot(off, along), 0, ahead);
            if ((off - along * next).Length() < new Vector3D(box.HalfExtent.X, 0, box.HalfExtent.Z).Length() + craft.Wide + 2)
                floor = Math.Max(floor, Vector3D.Dot(box.Center - middle, up) + box.HalfExtent.Y);
        }
        craft.Floor = middle + up * (double.IsInfinity(floor) ? -craft.Half - ClearOfGround : floor);
    }

    private static void Press(Craft craft, Keen.VRage.DCS.Accessors.DEntityContext data, Vector3 push, Vector3 spin)
    {
        data.Set(new ControlReferenceOrientation { Orientation = craft.Pilot });
        data.Set(new ControlData { Movement = push });
        data.Set(new AngularControlData { TargetAngularVelocity = spin });
        craft.Entity.TryGet<GridPhysicsComponent>()?.SetAlwaysActive(true); // the physics would put it to sleep
    }

    private const double SecondsBetweenHeights = 2, SinksMost = 0.4, SankTooFar = 40;

    /// <summary>In the game what hovers on its dampeners sinks slowly, above all with wheels. Looks every two seconds, and climbs back to where it was.</summary>
    private static void KeepHeight(Session server, Craft craft, double now)
    {
        if (!craft.Rises && now < craft.HoverAt)
            return;
        craft.HoverAt = now + SecondsBetweenHeights;
        var data = craft.Entity.Data;
        Vector3D gravity = data.TryGet<GravityEffectData>(out var pull) ? (Vector3D)pull.GravitySum : Vector3D.Zero;
        if (gravity.Length() < 0.05 || !data.TryGet<RigidBodyData>(out var body) || !data.TryGet<RigidBodyMassProperties>(out var mass) || mass.InvMass == 0)
        {
            (craft.Hover, craft.Rises) = (null, false);
            return;
        }
        var stands = data.GetWorldTransform();
        Vector3D up = -Vector3D.Normalize(gravity), middle = GridScanner.Bounds(craft.Entity)?.Center ?? stands.Position;
        double sank = craft.Hover is { } place ? Vector3D.Dot(place - middle, up) : 0;
        if (craft.Hover == null || sank > SankTooFar)
        {
            // Told to hover, or stopped on its way with nothing right below it. What stands on the ground may sink into it.
            craft.Rises = false;
            if (!craft.Stays)
                Probe(server, craft, middle, Vector3D.Zero, up, Vector3D.Zero);
            craft.Hover = craft.Stays || Vector3D.Dot(middle - craft.Floor, up) - craft.Half > 3 ? middle : null;
            return;
        }
        if (!craft.Rises)
        {
            if (sank < SinksMost)
                return;
            (craft.Rises, craft.RisesUntil) = (true, now + 20);
        }
        var flier = new Flier(stands.Orientation, craft.Pilot, (Vector3D)body.LinearVelocity, 1 / mass.InvMass, Vector3D.Zero, Vector3D.Zero, gravity.Length());
        if (data.TryGet<MaxThrustData>(out var most))
            flier = flier with { Plus = (Vector3D)most.Regular.Positive, Minus = (Vector3D)most.Regular.Negative };
        bool weak = flier.Push(new Vector3D(0, 1, 0)) < flier.Gravity * 1.02;
        if (weak || sank < 0.1 || now > craft.RisesUntil)
        {
            craft.Rises = false;
            craft.Held = true; // the dampeners bring it to a stop
            if (weak || sank >= 0.1)
                craft.HoverAt = now + 10;
            return;
        }
        if (!data.Has<DampeningData>())
            data.Set<DampeningData>(default);
        Press(craft, data, (Vector3)Piloting.Thrust(flier, up * Math.Clamp(sank * 0.6, 0.4, 5)), (Vector3)Piloting.Spin(flier, Vector3D.Zero, up));
    }

    /// <summary>Hands off the sticks. Dampeners hold what flies; wheels get their brakes.</summary>
    private static void Halt(Craft craft)
    {
        var data = craft.Entity.Data;
        double speed = data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity.Length() : 0;
        if (!craft.Air && speed > 0.5)
        {
            Vector3D forward = new Place(Vector3D.Zero, data.GetWorldTransform().Orientation).Direction(new Place(Vector3D.Zero, craft.Pilot).Direction(new Vector3D(0, 0, -1)));
            Brake(data, craft, Vector3D.Dot((Vector3D)body.LinearVelocity, forward));
            return;
        }
        Press(craft, data, Vector3.Zero, Vector3.Zero);
        if (craft.Air && speed > 0.5)
            return; // the dampeners are still at it
        craft.Entity.TryGet<GridPhysicsComponent>()?.SetAlwaysActive(false);
        if (!craft.Air)
            Park(craft.Grid);
        craft.Held = false;
        // What it was doing when it was told to stop.
        if (!craft.Doing.StartsWith("Nothing", StringComparison.Ordinal) && !craft.Doing.StartsWith("Has no", StringComparison.Ordinal))
            craft.Doing = Waits(craft);
    }
}
