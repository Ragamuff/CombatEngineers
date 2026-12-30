using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.BehaviorTree.Nodes;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using Keen.VRage.AI;
using Keen.VRage.AI.BehaviorTree.Components;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>An order. Target: where the grid or person to attack stood when it was given. Ore: what to dig up, and how deep it is.</summary>
/// <param name="Person">Whom to attack, or the number of the transport to board.</param>
/// <param name="Queued">After everything else they were told to do.</param>
/// <param name="Repeats">Part of a haul patrol: loading here and unloading there, over and over.</param>
/// <param name="Auto">Nobody told them, they went to work by themselves.</param>
internal sealed record Order(OrderKind Kind, Vector3D At, int Person = 0, ItemDefinition? Ore = null, double Depth = 0, bool Queued = false, bool Auto = false, bool Repeats = false)
{
    public static bool ComesBack(Order order) => order.Kind == OrderKind.Patrol || order.Repeats;

    /// <summary>The second point of a patrol that has only one yet: the place of the order before it, or where the unit is. None for a haul patrol.</summary>
    public Order? Home(Order? last, Vector3D here) => Repeats ? null : this with { At = last is { HasPlace: true } ? last.At : here };

    /// <summary>What digs it up by hand: the pump for water and oil, else the drill.</summary>
    public Guid DigsWith => Ore != null && (Ore.Guid == BlockCopies.Water || Ore.Guid == BlockCopies.Oil) ? Army.Pump : Army.Drill;

    /// <summary>At says where it leads to.</summary>
    public bool HasPlace => Kind is not (OrderKind.Stop or OrderKind.TakeOff or OrderKind.Land or OrderKind.Load or OrderKind.Unload);
}

/// <summary>A person of the army, or a hostile one, as last seen on the server side. Never changed, only replaced.</summary>
internal sealed record Person(int Id, string Name, Side Side, Vector3D At, float Health, float MaxHealth, string Doing, Order Order)
{
    /// <summary>Trained here, so it takes orders from its side. Not the people the game itself has put there.</summary>
    public bool Obeys { get; init; }
    /// <summary>What they were trained as: one of the names in Army. Empty for the others.</summary>
    public string Kind { get; init; } = "";
    /// <summary>What they do after that.</summary>
    public IReadOnlyList<Order> Next { get; init; } = Array.Empty<Order>();
    /// <summary>Sits in a transport.</summary>
    public bool Aboard { get; init; }
    /// <summary>Goes to building sites without being told, if it is somebody who can build.</summary>
    public bool Builds { get; init; }
    /// <summary>The same for damaged buildings and crafts.</summary>
    public bool Repairs { get; init; }
    /// <summary>A grinder brings what was ground off to a storage.</summary>
    public bool Unloads { get; init; }
    /// <summary>A medic goes to the wounded without being told.</summary>
    public bool Heals { get; init; }
}

/// <summary>What the commander's body is to do now. The game moves the player's body on the client side, so CommanderMind carries it out.</summary>
/// <param name="Go">The next point, straight there. Null: stay. <paramref name="Face"/>: what to look at, else where they go.</param>
/// <param name="Flies">With the jetpack, otherwise on foot.</param>
internal sealed record Errand(Vector3D? Go, Vector3D? Face, bool Flies);

/// <summary>
/// Soldiers and what people do on the server side: training, walking there, shooting. Characters of the game's
/// own NPCs without their behaviour; this is their brain, and the commander's too. Only the commander's
/// body is moved on the client side (CommanderMind).
/// </summary>
internal static partial class Army
{
    public const int CommanderId = -1;
    public const string Rifleman = "Rifleman", Militia = "Militiaman", Rocketeer = "Rocket soldier", Medic = "Medic", Miner = "Miner", Welder = "Welder", Grinder = "Grinder";

    public static readonly Guid Pump = ToolCopies.PumpTool;
    public static readonly Guid Rifle = new("eb2e3c27-2542-4274-adfc-a1c82dab9b47"), Drill = new("13bef13e-8601-40c4-99f9-99bc7029d2a7"), Pistol = new("a063048b-bdc9-4f7c-a5d1-0f77eef376c6"),
        RocketLauncher = new("a2b476b8-6a2c-4df9-b200-96b81785a8ff"), HandWelder = new("668fc994-a7bc-4cf5-a0af-1fff82f2bde4"), HandGrinder = new("efacf7cd-db36-4176-a899-7ec973733a51");

    /// <summary>What one can train.</summary>
    /// <param name="Weapon">In their hands, <paramref name="Tool"/>: what they take out to work.</param>
    /// <param name="Suit">They are known by its colour after loading: the one of the blue side. <paramref name="Red"/>: of the red one.</param>
    public sealed record Kind(string Name, string Group, Guid Weapon, Guid? Tool, Func<RuleSettings, double> Seconds, ColorSRGB Suit, ColorSRGB Red, string About)
    {
        /// <summary>Of the locals: the blue one's red and blue, but yellow; every kind its own.</summary>
        public ColorSRGB Yellow => new((byte)Math.Min(255, 190 + Suit.R / 4), (byte)(150 + Suit.G / 4), (byte)(Suit.B / 8));
        public ColorSRGB SuitOf(Team team) => team == Team.Locals ? Yellow : SideText.NameOf(team) == "Red" ? Red : Suit;
    }

    public static readonly IReadOnlyList<Kind> Kinds = new Kind[]
    {
        new(Militia, "Militia", Pistol, null, r => r.MilitiaSeconds, new ColorSRGB(92, 120, 48), new ColorSRGB(150, 58, 58), "Carries a pistol, good against people but not against buildings and crafts"),
        new(Rifleman, "Infantry", Rifle, null, r => r.RiflemanSeconds, new ColorSRGB(38, 92, 168), new ColorSRGB(170, 24, 24), "Carries a rifle"),
        new(Rocketeer, "Infantry", RocketLauncher, null, r => r.RocketSoldierSeconds, new ColorSRGB(176, 78, 30), new ColorSRGB(128, 18, 18), "Carries a rocket launcher, good against buildings and crafts"),
        new(Medic, "Infantry", Pistol, null, r => r.MedicSeconds, new ColorSRGB(238, 238, 238), new ColorSRGB(240, 172, 172), "Heals people on foot, one at a time. Carries a pistol"),
        new(Miner, DesignGroups.Workers, Pistol, Drill, r => r.WorkerSeconds, new ColorSRGB(128, 132, 138), new ColorSRGB(142, 44, 20), "Digs up ore and brings it to the nearest container, with a drill, or a pump for water and oil. Carries a pistol"),
        new(Welder, DesignGroups.Workers, Pistol, HandWelder, r => r.WorkerSeconds, new ColorSRGB(60, 150, 160), new ColorSRGB(112, 22, 52), "Right click a building site or something damaged. Carries a pistol"),
        new(Grinder, DesignGroups.Workers, Pistol, HandGrinder, r => r.WorkerSeconds, new ColorSRGB(122, 72, 132), new ColorSRGB(88, 10, 12), "Right click a hostile grid: takes it apart. Carries a pistol"),
    };

    /// <summary>The leader of a side the computer plays. Nobody can train them.</summary>
    public const string Chief = "Commander";
    private static readonly Kind Leader = new(Chief, "", Rifle, null, _ => 0, new ColorSRGB(20, 60, 230), new ColorSRGB(235, 20, 30), "Leads their side");

    public static Kind KindOf(string name) => name == Chief ? Leader : Kinds.First(k => k.Name == name);

    /// <summary>Somebody in the engineer's own suit, with a jetpack. Everybody of both sides; the colour of the suit says what they are.</summary>
    private static readonly Guid Engineer = new("38df3352-aaa4-47a0-a6a6-38b42af72aac");

    /// <summary>What people looked like in older saves; the last two had no jetpack.</summary>
    private static readonly (Guid Body, string Kind, Team Hostile, bool Flies)[] Bodies =
    {
        (new("080e10f3-3fcb-4574-98f5-644ff98dd8d1"), Rifleman, false, true), (new("036cdf36-5e82-43e5-9c01-1ad80e2b664c"), Militia, false, true),
        (new("d28ca97c-7d0e-4ba0-863c-18dc74ab3e73"), Rifleman, true, true), (new("f2d6b560-45ba-4737-a8a4-0c5eea6d17d0"), Militia, true, true),
        (new("7b3e044c-73f8-43ff-9844-4815b6d8c27a"), Rifleman, false, false), (new("63038124-f2b2-4649-b3b6-234dd8186e3a"), Militia, false, false),
    };

    /// <summary>People have several inventories, this is the one that opens with the bag.</summary>
    private static readonly StringId Backpack = StringId.Get("Inventory");

    private const int TicksBetween = 6;
    private const double SightPerson = 90, SightGrid = 150, SecondsBetweenLooks = 0.7, SecondsWithoutWay = 4, RocketNear = 9;
    // Metres. The game only finds ways inside the area it knows around a person, so far goals are reached in hops.
    private const double FlyFrom = 60, LongestHop = 400, ShortestHop = 40;

    /// <summary>One of those who take orders, of either side.</summary>
    private sealed class Fighter
    {
        public int Id;
        public string Name = "";
        public Kind? Kind;              // null: the commander
        public bool Hovers;             // hangs in the air to reach something up there
        public Guid? Holds;             // the tool they should have out instead of their weapon
        public bool Equipped;           // it was changed before
        public Guid Drawn;              // what the commander took out last, when, and how often in a row it was gone again
        public double DrawnAt;
        public int Lost;
        public double UnsettledAt;      // since when the game itself is changing it, 0: it is not
        public Entity? Mends;           // what a welder repairs, or a grinder takes apart
        public string? Lacks;           // why they can't repair it now
        public bool Outside;            // steps away from it, they may be what is in the way
        public Entity? Wrecks;          // the part of it a grinder was last at
        public (Entity Entity, CubeGridComponent Grid)? Depot; // where they unload
        public Dig? Dig;
        public object? DugFrom;         // the search of the ground their deposit was last compared with
        public bool Hauls;              // on the way to a container with a full bag
        public readonly HashSet<Entity> Refused = new(); // storages that took nothing, or that they can't get to
        public double HaulUntil;        // then they try another one
        public readonly Loot Loot = new(); // what a grinder or miner has on them
        public bool Builds = true;      // goes to building sites by themselves
        public bool Repairs;            // goes to what is damaged by themselves
        public bool Heals = true;       // a medic goes to the wounded by themselves
        public bool Unloads;            // a grinder or miner brings what they got to a storage
        public int FullWith;            // pieces a miner had when the bag was full
        public double WorkedAt, BusyUntil;
        public bool Shows;              // they move as if their tool was running
        public Vector3D Perch, Sank;    // where they hang in the air; where they were a moment ago on the way down
        public double SankAt;
        public Team Hostile, Flies;
        public double Hop = LongestHop;
        public Vector3D Last;           // where they were when their way was last looked at
        public Entity Body = null!;
        public readonly Route<Order> Route = new(Order.ComesBack);
        public Order Order => Route.Now ?? Idle;
        public bool Aboard;
        public double HaulWait;                  // until when they wait at a building of their haul patrol
        public Entity? Target;
        public bool Chosen;             // told to attack it, not just seen
        public bool Walking, Fires;
        public double LookAt, MoveAt;   // when to do it next
        public readonly Retry Ways = new(); // when they may ask the game for a way again
        public bool Over;               // got stuck on foot: flies over it, however close it is
        public bool Rests;              // came to rest on the way down, maybe on a roof
        public bool Cruises, Lands;     // flies a long way straight, without the game finding one; comes down from that
        public double SteerAt, Lift, LiftUntil, GamesWayUntil;
        public readonly Queue<Vector3D> Escape = new(); // first back from what is in the way, then up
        public double EscapeUntil, WaitUntil;           // for the next point of that; stands still until then
        public Vector3D StuckAt;                        // where it began
        public int BackedOff, Failed, Stood;            // how often there; stood: on foot
        public Vector3D Going, Goal;    // the hop they are on, and where it all leads
        public string Doing = "";
    }

    private static readonly Order Idle = new(OrderKind.Stop, default);

    /// <param name="Home">The building they are trained in.</param>
    private sealed record Trainee(string Kind, double Ready, WorldTransform At, Team Hostile, Vector3D Home);
    private static int _sent; // to rally points

    // Server thread.
    private static readonly Dictionary<Entity, Fighter> Ours = new();
    private static readonly Dictionary<Entity, int> Hostiles = new();
    private static readonly List<(Entity Entity, bool Grid)>[] Everyone = { new(), new(), new() }, Against = { new(), new(), new() }; // of each side, and all whom it shoots at

    private static List<(Entity Entity, bool Grid)> FoesOf(Fighter f) => Foes(f.Hostile);

    /// <summary>Server thread. Whom one side shoots at.</summary>
    public static List<(Entity Entity, bool Grid)> Foes(Team hostile) => Against[hostile.Index];

    /// <summary>Server thread. People and grids of one side.</summary>
    public static List<(Entity Entity, bool Grid)> Own(Team team) => Everyone[team.Index];

    /// <summary>Server thread. Somebody by their number.</summary>
    public static Entity? BodyOf(int id) => id == CommanderId ? _commander?.Body ?? Everyone[0].FirstOrDefault(f => !f.Grid && !Ours.ContainsKey(f.Entity) && GridScanner.Alive(f.Entity) && f.Entity.TryGet<NPCComponent>() == null).Entity
        : Ours.Values.FirstOrDefault(o => o.Id == id)?.Body ?? Hostiles.FirstOrDefault(h => h.Value == id).Key;
    private static Session? _server;
    private static Fighter? _commander;
    private static int _ticks, _lastId;
    private static double _lastRead;

    private static readonly object Gate = new();
    private static readonly List<(int Id, Order Order)> Orders = new(); // under Gate
    private static Trainee[] _training = Array.Empty<Trainee>();        // replaced as a whole, under Gate
    private static volatile Person[] _people = Array.Empty<Person>();
    private static Vector3D[]? _commanderAt; // replaced as a whole; null while the view is off
    private static volatile string _commanderDoing = "";
    private static volatile Order? _commanderEnded;
    private static Errand? _way;              // server thread, worked out while they think
    private static volatile Errand? _errand;
    private static readonly List<(int Id, bool On)> Builders = new(); // under Gate

    public static IReadOnlyList<Person> People => _people;

    /// <summary>Server thread. Everybody who lives and is not inside a craft.</summary>
    public static IEnumerable<(Entity Body, int Id, Team Hostile)> Outside
    {
        get
        {
            if (_commander is { } c && Living(c.Body))
                yield return (c.Body, c.Id, false);
            foreach (var f in Ours.Values)
                if (!f.Aboard && Living(f.Body))
                    yield return (f.Body, f.Id, f.Hostile);
            foreach (var (body, id) in Hostiles)
                if (Living(body))
                    yield return (body, id, SideText.TeamOf(Sides.Of(_server!, body)));
        }
    }

    /// <summary>The last order of the commander that is done as far as this side can tell. The same object they were given.</summary>
    public static Order? CommanderEnded => _commanderEnded;

    public static string CommanderDoing => _commanderDoing;

    /// <summary>Any thread. Null: nothing, their body is left alone.</summary>
    public static Errand? CommanderErrand => _errand;

    /// <summary>Any thread. Whether a welder goes to building sites without being told.</summary>
    public static void BuildAlone(int id, bool on)
    {
        lock (Gate) Builders.Add((id, on));
    }

    /// <summary>Any thread. Whether a grinder brings what was ground off to a storage.</summary>
    public static void Unload(int id, bool on)
    {
        lock (Gate) Unloaders.Add((id, on));
    }

    /// <summary>Any thread. Whether a welder goes to damaged buildings and crafts without being told.</summary>
    public static void RepairAlone(int id, bool on)
    {
        lock (Gate) Repairers.Add((id, on));
    }

    /// <summary>Any thread. Whether a medic goes to the wounded without being told.</summary>
    public static void HealAlone(int id, bool on)
    {
        lock (Gate) Healers.Add((id, on));
    }

    private static readonly List<(int Id, bool On)> Unloaders = new(), Repairers = new(), Healers = new(); // under Gate
    private static volatile bool _commanderAboard;

    /// <summary>Any thread. The commander sits in a seat, of whatever kind.</summary>
    public static bool CommanderAboard => _commanderAboard;
    private static volatile bool _commanderBuilds, _commanderUnloads, _commanderRepairs;
    private static Order? _commanderAsk; // work the commander could go to by themselves

    /// <summary>Any thread. Whether the commander goes to building sites and to what is damaged by themselves, and brings what they ground off to a storage. All start off.</summary>
    public static bool CommanderBuilds => _commanderBuilds;
    public static bool CommanderUnloads => _commanderUnloads;
    public static bool CommanderRepairs => _commanderRepairs;

    /// <summary>Any thread, once. Work for the commander, who has nothing to do.</summary>
    public static Order? TakeCommanderAsk() => Interlocked.Exchange(ref _commanderAsk, null);

    /// <summary>Any thread. Where the commander is, null while they act by themselves.</summary>
    public static void Commander(Vector3D? at) => Volatile.Write(ref _commanderAt, at is { } a ? new[] { a } : null);

    /// <summary>Any thread.</summary>
    public static void Give(int id, Order order)
    {
        lock (Gate) Orders.Add((id, order));
    }

    // ------------------------------------------------------------------ training

    /// <summary>Any thread. A building makes one after the other, whatever it is.</summary>
    public static void Train(string kind, double seconds, WorldTransform at, Team hostile, Vector3D home)
    {
        double free = Workshop.BusyUntil(home);
        lock (Gate)
        {
            double start = _training.Where(t => Cable.Near(t.Home, home)).Select(t => t.Ready).Append(RtsView.Now).Append(free).Max();
            Volatile.Write(ref _training, _training.Append(new Trainee(kind, start + seconds, at, hostile, home)).ToArray());
        }
    }

    /// <summary>Any thread. When a building has made everybody it was told to; 0 when there is nobody.</summary>
    public static double BusyUntil(Vector3D home) => Volatile.Read(ref _training).Where(t => Cable.Near(t.Home, home)).Select(t => t.Ready).DefaultIfEmpty(0).Max();

    /// <summary>Any thread. Something the building was to make before them is not made after all.</summary>
    public static void Sooner(Vector3D home, double gone, double seconds)
    {
        lock (Gate)
            Volatile.Write(ref _training, _training.Select(t => Cable.Near(t.Home, home) ? t with { Ready = Yard.Sooner(t.Ready, gone, seconds, RtsView.Now) } : t).ToArray());
    }

    /// <summary>Any thread. Takes back the last one of a kind that a building was told to train; false when none is in training there.</summary>
    public static bool Untrain(string kind, Team hostile, Vector3D home)
    {
        Trainee? last;
        lock (Gate)
        {
            last = _training.Where(t => t.Kind == kind && t.Hostile == hostile && Cable.Near(t.Home, home)).MaxBy(t => t.Ready);
            if (last == null)
                return false;
            Volatile.Write(ref _training, _training.Where(t => !ReferenceEquals(t, last)).ToArray());
        }
        double seconds = KindOf(kind).Seconds(RtsView.Rules);
        Sooner(last.Home, last.Ready, seconds);
        Workshop.Sooner(last.Home, last.Ready, seconds);
        return true;
    }

    /// <summary>How many of a kind are being trained, and when the next one is ready in seconds.</summary>
    /// <param name="home">Only in this building.</param>
    public static (int Count, double Next) InTraining(string kind, Team hostile, Vector3D? home = null)
    {
        var mine = Volatile.Read(ref _training).Where(t => t.Kind == kind && t.Hostile == hostile && (home is not { } at || Cable.Near(t.Home, at))).ToList();
        return (mine.Count, mine.Count == 0 ? 0 : Math.Max(0, mine.Min(t => t.Ready) - RtsView.Now));
    }

    private static double _finishedAt; // server thread

    private static void Finish(Session server)
    {
        List<Trainee> ready;
        double passed = Math.Max(0, RtsView.Now - _finishedAt);
        _finishedAt = RtsView.Now;
        lock (Gate)
        {
            // Without electricity the training stands still.
            if (_training.Any(t => !t.Hostile && UnitPower.DarkAt(t.Home)))
                Volatile.Write(ref _training, _training.Select(t => !t.Hostile && UnitPower.DarkAt(t.Home) ? t with { Ready = t.Ready + passed } : t).ToArray());
            ready = _training.Where(t => t.Ready <= RtsView.Now).ToList();
            if (ready.Count > 0)
                Volatile.Write(ref _training, _training.Except(ready).ToArray());
        }
        foreach (var t in ready)
        {
            var kind = KindOf(t.Kind);
            if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(Engineer, out var body)
                || !Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(kind.Weapon, out var weapon))
            {
                Log.Write($"{t.Kind}: the game has no body or weapon for them.");
                continue;
            }
            // Ours stay friendly NPCs: the game gives those all the ammunition they need.
            var made = Spawn(server, body, t, weapon);
            Take(made, t.Kind, t.Hostile, flies: true);
            if (WorldState.RallyAt(t.Home) is { } rally && Ours.TryGetValue(made, out var recruit))
            {
                Vector3D place = Steering.Around(rally, (Vector3D)t.At.Orientation.GetUp(), _sent++ % 16, 2);
                recruit.Route.Set(new Order(OrderKind.Move, GroundAt(server, place) ?? place));
                Begin(recruit);
            }
            Log.Write($"{t.Kind} trained{(t.Hostile ? $" for the {SideText.NameOf(t.Hostile).ToLowerInvariant()}" : "")}.");
        }
    }

    /// <summary>Like the game's own SpawnNPC, only that ours get a suit in the colour of what they are.</summary>
    private static Entity Spawn(Session server, PrefabDefinition body, Trainee t, PrefabDefinition weapon)
    {
        var kind = KindOf(t.Kind);
        var builder = body.Get();
        // The game's NPC body comes with a rifle in the bag and loot that fills it at random: ours carry only their own things.
        foreach (var part in builder.ObjectBuilders)
            if (part is Keen.Game2.Simulation.GameSystems.Loot.SpawnWithLootServerObjectBuilder loot)
                loot.Generated = true;
            else if (part is InventoryObjectBuilder bag)
                bag.Items?.Clear();
        builder.OB<CharacterMovementComponent, CharacterMovementComponentObjectBuilder>().MovementState = CharacterMovementState.Ground;
        builder.OB<SkinComponent, SkinComponentObjectBuilder>().SuitColor = kind.SuitOf(t.Hostile);
        var made = server.Scene.EntitySerializer.BuildFrom(default, builder);
        made.Data.Set((DebugName)t.Kind);
        made.Data.GetWritePtr<WorldTransform>() = t.At;
        server.AddEntityToScene(made);
        Sides.Give(server, made, t.Hostile);
        Carry(made, kind);
        made.TryGet<ToolsComponent>()?.EquipToolDirect(weapon);
        server.Get<IAI>().InvalidateArea(new BoundingBoxD(t.At.Position - 50.0, t.At.Position + 50.0));
        return made;
    }

    /// <summary>The items of their weapon and their tool, in their bag: what they carry, and all of it. A miner digs with a drill or pumps.</summary>
    private static void Carry(Entity body, Kind kind)
    {
        if (body.TryGet<InventoryComponent>(Backpack) is not { } bag
            || !Singleton<DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.WorldObjects.Characters.ToolsConfiguration>(ToolCopies.Tools, out var tools))
            return;
        var wanted = new List<Guid> { kind.Weapon };
        if (kind.Tool is { } tool)
            wanted.Add(tool);
        if (kind.Name == Miner)
            wanted.Add(Pump);
        foreach (var id in wanted)
            if (Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(id, out var prefab) && tools.ItemPrefabs.TryGetValue(prefab, out var item) && bag.CountItem(item) <= 0)
                bag.AddItemByDef(item, null, 1, allowPartial: true);
    }

    private static void Take(Entity body, string kind, Team hostile, bool flies)
    {
        Ours[body] = new Fighter { Id = ++_lastId, Name = kind == Chief ? SideText.Commander(hostile) : hostile ? $"{SideText.NameOf(hostile)} {kind.ToLowerInvariant()}".Replace("Locals ", "Local ") : kind, Kind = KindOf(kind), Body = body, Hostile = hostile, Flies = flies, Unloads = kind is Miner or Welder or Grinder };
        Hostiles.Remove(body);
    }

    // ------------------------------------------------------------------ every tick

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        // Everybody has a turn every few ticks, but not all in the same one.
        int turn = ++_ticks % TicksBetween;
        double now = RtsView.Now;
        if (turn != 0)
        {
            if (Ours.Count > 0 && ReferenceEquals(server, _server))
                ThinkAll(server, turn, now);
            return;
        }
        if (!ReferenceEquals(server, _server))
        {
            _server = server;
            Ours.Clear();
            Equipped.Clear();
            Hostiles.Clear();
            foreach (var list in Everyone.Concat(Against))
                list.Clear();
            _commander = null;
            Players.Clear();
            Array.Clear(Fallen);
            _people = Array.Empty<Person>();
            lock (Gate)
            {
                Orders.Clear();
                Unloaders.Clear();
                Repairers.Clear();
                Healers.Clear();
                Builders.Clear();
                Leaving.Clear();
                _training = Array.Empty<Trainee>();
            }
            _lastRead = 0;
        }
        if (!FactoryWorld.IsOurs(server))
            return;
        SendOff(server);
        Finish(server);
        if (now - _lastRead > 1)
        {
            _lastRead = now;
            Look(server);
        }
        EquipNow(server);
        FindCommander(server);
        Obey(server);
        ThinkAll(server, turn, now);
        if (_commander is { } c)
        {
            _way = null;
            (c.Builds, c.Unloads, c.Repairs) = (_commanderBuilds, _commanderUnloads, _commanderRepairs);
            Think(server, c, now);
            _errand = _way;
            _commanderDoing = c.Doing;
            _commanderAboard = c.Aboard;
        }
        else
        {
            _errand = null;
            _commanderAboard = false;
        }
        var people = new List<Person>();
        foreach (var f in Ours.Values.Where(f => Living(f.Body))) // not who was shot just now
            people.Add(Seen(f.Body, f.Id, f.Name, f.Hostile.Side, f.Doing, f.Order) with { Kind = f.Kind?.Name ?? "", Obeys = true, Next = f.Route.Next, Aboard = f.Aboard, Builds = f.Builds, Unloads = f.Unloads, Repairs = f.Repairs, Heals = f.Heals });
        foreach (var (body, id) in Hostiles)
            if (Living(body))
                people.Add(Seen(body, id, Sides.Of(_server!, body) == Side.Locals ? "Renegade" : "Hostile", Sides.Of(_server!, body), "", new Order(OrderKind.Stop, default)));
        _people = people.ToArray();
        if (now - _toldAt >= SecondsBetweenTimings)
        {
            string text = Timers.All.Take(); // also without people, so the next ones start from nothing
            if (Ours.Count > 0)
                Log.Write($"Timing: {Ours.Count} people, {Ours.Values.Count(f => f.Order.Kind != OrderKind.Stop)} with orders, {Ours.Values.Count(f => f.Target != null)} fighting. ms on average (longest): {text}");
            _toldAt = now;
        }
    }

    private const double SecondsBetweenTimings = 10;
    private static double _toldAt;

    /// <summary>Those whose turn it is. Somebody who has just died is left out until Look forgets them.</summary>
    private static void ThinkAll(Session server, int turn, double now)
    {
        foreach (var f in Ours.Values.Where(f => f.Id % TicksBetween == turn).ToArray())
            if (Living(f.Body))
                Think(server, f, now);
    }

    private static bool Needed(Fighter f) => f.Order.Kind != OrderKind.Stop || f.Target != null || f.Hovers || f.Walking || f.Fires;

    /// <summary>
    /// The game puts everybody far from the commander to sleep, again and again. Those with something to do are woken each time.
    /// That is dear, but keeping them awake instead (2026-12-24) went with soldiers who got a way and then stood still.
    /// </summary>
    private static void Wake(AIControllerComponent brain)
    {
        if (!brain.IsAsleep)
            return;
        brain.SetAsleep(false);
        Timers.All.Count("woken");
    }

    private static Person Seen(Entity body, int id, string name, Side side, string doing, Order order)
    {
        var life = body.TryGet<CharacterLifeComponent>();
        return new Person(id, name, side, body.Data.GetWorldTransform().Position, life?.Health ?? 0, life?.MaxHealth ?? 0, doing, order);
    }

    private static bool Living(Entity body) => GridScanner.Alive(body) && body.TryGet<CharacterLifeComponent>() is { IsAlive: true };

    private static readonly HashSet<Entity> Players = new(); // server thread: commanders who lived a moment ago
    private static readonly bool[] Fallen = new bool[Team.Count];

    /// <summary>Any thread. The commander of a side the computer plays was killed. Told once.</summary>
    public static bool Fell(Team team)
    {
        bool fell = Volatile.Read(ref Fallen[team.Index]);
        Volatile.Write(ref Fallen[team.Index], false);
        return fell;
    }

    private static readonly List<int> Leaving = new(); // under Gate

    /// <summary>Any thread. They get into a ship nobody sees and fly to another planet.</summary>
    public static void Leave(IEnumerable<int> ids)
    {
        lock (Gate) Leaving.AddRange(ids);
    }

    private static void SendOff(Session server)
    {
        int[] ids;
        lock (Gate)
        {
            if (Leaving.Count == 0)
                return;
            ids = Leaving.ToArray();
            Leaving.Clear();
        }
        foreach (var f in Ours.Values.Where(f => ids.Contains(f.Id)).ToArray())
        {
            Ours.Remove(f.Body);
            if (GridScanner.Alive(f.Body))
                server.MarkEntityForClose(f.Body); // not its DEntity: that only wipes the data under a living body, and the game crashes
        }
    }

    /// <summary>Who and what there is: soldiers from a saved world, and everything hostile.</summary>
    private static void Look(Session server)
    {
        foreach (var gone in Ours.Keys.Where(b => !Living(b)).ToList())
        {
            if (Ours[gone] is { Kind.Name: Chief } chief && GridScanner.Alive(gone)) // the body is there, so it was not only unloaded
                Volatile.Write(ref Fallen[chief.Hostile.Index], true);
            Ours.Remove(gone);
        }
        foreach (var gone in Hostiles.Keys.Where(b => !Living(b)).ToList())
            Hostiles.Remove(gone);
        foreach (var list in Everyone.Concat(Against))
            list.Clear();
        foreach (var body in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (!Living(body))
            {
                // Only somebody who was seen alive: a loaded world may still have an old body.
                if (Players.Remove(body))
                    Ending.Lost();
                continue;
            }
            if (body.TryGet<NPCComponent>() == null && Sides.Of(server, body) == Side.Yours)
                Players.Add(body);
            // Whose they are is only known once the world's own file is read.
            if (!Ours.ContainsKey(body) && WorldState.Knows(server) && body.TryGet<NPCComponent>() != null && KindOf(body) is { } kind)
            {
                var team = SideText.TeamOf(Sides.Of(server, body));
                Take(body, kind.Kind, team, kind.Flies);
                Dress(server, body, KindOf(kind.Kind), team);
            }
            if (Ours.TryGetValue(body, out var fighter))
            {
                Everyone[fighter.Hostile.Index].Add((body, false));
                continue;
            }
            var side = Sides.Of(server, body);
            if (side == Side.Yours)
                Everyone[0].Add((body, false));
            else if (side is Side.Hostile or Side.Locals)
            {
                Everyone[SideText.TeamOf(side).Index].Add((body, false));
                if (!Hostiles.ContainsKey(body))
                    Hostiles[body] = ++_lastId;
            }
        }
        foreach (var grid in server.GetEntitiesOfType<CubeGridComponent>())
            if (GridScanner.Alive(grid))
                switch (Sides.Of(server, grid))
                {
                    case Side.Yours: Everyone[0].Add((grid, true)); break;
                    case Side.Hostile: Everyone[1].Add((grid, true)); break;
                    case Side.Locals: Everyone[2].Add((grid, true)); break;
                }
        foreach (var team in Team.All)
            foreach (var other in Team.All)
                if (team != other)
                    Against[team.Index].AddRange(Everyone[other.Index]);
    }

    /// <summary>Suits miners wore before theirs became grey, in older saves: of the blue side, and of the locals.</summary>
    private static readonly ColorSRGB[] OldMiner = { new(196, 160, 32), new(239, 190, 4) };

    /// <summary>Gives somebody from an older save the suit they would get today.</summary>
    private static void Dress(Session server, Entity body, Kind kind, Team team)
    {
        if (body.TryGet<SkinComponent>() is not { } skin || !OldMiner.Any(o => o.PackedValue == skin.SuitColor.PackedValue) || body.TryGetOwner() is not { } owner)
            return;
        // The game takes it for the owner's own choice of a suit, so that is put back.
        var own = server.Get<IPerPlayerData>().GetPerPlayerData<PlayerCharacterData>(owner);
        var was = own.SuitColor;
        skin.SuitColor = kind.SuitOf(team);
        own.SuitColor = was;
    }

    /// <summary>One of our soldiers out of a saved world. The game uses the same renegades itself, but tells those what to do.</summary>
    private static (string Kind, bool Flies)? KindOf(Entity body)
    {
        if (ControllerOf(_server!, body)?.Entity.TryGet<BehaviorTreeComponent>()?.TreeDefinition != null || body.TryGet<BehaviorTreeComponent>()?.TreeDefinition != null)
            return null;
        var made = body.GetComposition();
        if (Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(Engineer, out var engineer) && engineer.Composition == made && body.TryGet<SkinComponent>() is { } skin)
            foreach (var kind in Kinds.Append(Leader))
                if (skin.SuitColor.PackedValue is var worn && (worn == kind.Suit.PackedValue || worn == kind.Red.PackedValue || worn == kind.Yellow.PackedValue))
                    return (kind.Name, true);
                else if (kind.Name == Miner && OldMiner.Any(o => o.PackedValue == worn))
                    return (Miner, true);
        foreach (var kind in Bodies)
            if (Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(kind.Body, out var prefab) && prefab.Composition == made)
                return (kind.Kind, kind.Flies);
        return null;
    }

    private static void FindCommander(Session server)
    {
        if (Volatile.Read(ref _commanderAt) is not { } near)
        {
            if (_commander != null)
                CeaseFire(_commander);
            _commander = null;
            return;
        }
        if (_commander != null && Living(_commander.Body))
            return;
        _commander = null;
        foreach (var body in server.GetEntitiesOfType<CharacterComponent>())
            if (body.TryGet<NPCComponent>() == null && Living(body) && (body.Data.GetWorldTransform().Position - near[0]).Length() < 10)
            {
                _commander = new Fighter { Id = CommanderId, Name = "Commander", Body = body, Flies = true };
                Equip(body);
                return;
            }
    }

    /// <summary>Rifle, welder, grinder, drill and pump, as things in the commander's bag.</summary>
    private static readonly Guid[] Kit = { new("759a8207-9953-4b2d-bd78-8ec3d2e6fe8c"), new("c61a5156-5ff7-4ab5-85ef-4942c4cd47d8"), new("90ad9e76-53d6-4a5a-8347-8373070751ab"), new("0ad65a3f-1d03-4db5-bbed-7738b20b6eac"), ToolCopies.PumpItem };

    private static volatile bool _equip;

    /// <summary>Any thread. The player is there: their tools go into their bag with the next tick, also outside the command view.</summary>
    public static void EquipPlayers() => _equip = true;

    private static readonly HashSet<Entity> Equipped = new(); // server thread

    private static void EquipNow(Session server)
    {
        if (!_equip)
            return;
        _equip = false;
        foreach (var body in server.GetEntitiesOfType<CharacterComponent>())
            if (body.TryGet<NPCComponent>() == null && Living(body) && Equipped.Add(body))
                Equip(body);
    }

    /// <summary>The commander has one from the start.</summary>
    public static bool InKit(Guid item) => Kit.Contains(item);

    /// <summary>Gives the commander what they need for their orders, if they don't have it.</summary>
    private static void Equip(Entity body)
    {
        var bags = new List<InventoryComponent>();
        foreach (var bag in body.All<InventoryComponent>())
            bags.Add(bag);
        foreach (var id in Kit)
            if (Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(id, out var tool) && bags.All(b => b.CountItem(tool) <= 0) && body.TryGet<InventoryComponent>(Backpack) is { } into)
            {
                into.AddItemByDef(tool, null, 1, allowPartial: true);
                Log.Write($"The commander gets {tool.DebugNameShort}.");
            }
    }

    /// <summary>Any thread. How many times as much the commander can take as anybody else.</summary>
    public static float Toughness => Hooks.Tough.On ? Math.Max(1, RtsView.Rules.CommanderHealth) : 1;

    /// <summary>What a hit does to somebody. Players in our worlds take more, and their shield takes the first of it; what kills at once still does.</summary>
    public static float Softened(Entity body, float damage) =>
        damage < 1e6f && body.TryGet<NPCComponent>() == null && Sessions.Server is { } server && ReferenceEquals(body.Scene, server.Scene) && FactoryWorld.IsOurs(server) ? Research.Shielded(damage) / Toughness : damage;

    private static void Obey(Session server)
    {
        (int Id, Order Order)[] orders;
        (int Id, bool On)[] builders, unloaders, repairers, healers;
        lock (Gate)
        {
            orders = Orders.ToArray();
            Orders.Clear();
            builders = Builders.ToArray();
            Builders.Clear();
            unloaders = Unloaders.ToArray();
            Unloaders.Clear();
            repairers = Repairers.ToArray();
            Repairers.Clear();
            healers = Healers.ToArray();
            Healers.Clear();
        }
        foreach (var (id, on) in unloaders)
            if (id == CommanderId)
                _commanderUnloads = on;
            else if (Ours.Values.FirstOrDefault(f => f.Id == id) is { } grinder)
                grinder.Unloads = on;
        foreach (var (id, on) in builders)
            if (id == CommanderId)
                _commanderBuilds = on; // where they walk takes care of the rest
            else if (Ours.Values.FirstOrDefault(f => f.Id == id) is { } builder)
            {
                builder.Builds = on;
                if (!on)
                    CallBack(builder, OrderKind.Build);
            }
        foreach (var (id, on) in repairers)
            if (id == CommanderId)
                _commanderRepairs = on;
            else if (Ours.Values.FirstOrDefault(f => f.Id == id) is { } mender)
            {
                mender.Repairs = on;
                if (!on)
                    CallBack(mender, OrderKind.Repair);
            }
        foreach (var (id, on) in healers)
            if (Ours.Values.FirstOrDefault(f => f.Id == id) is { } medic)
            {
                medic.Heals = on;
                if (!on)
                    CallBack(medic, OrderKind.Heal);
            }

        // Away from where they went by themselves.
        void CallBack(Fighter f, OrderKind kind)
        {
            if (f.Order is not { Auto: true } order || order.Kind != kind)
                return;
            f.Route.Set(null);
            Begin(f);
            MovementOf(server, f.Body)?.Stop();
        }
        foreach (var (id, order) in orders)
        {
            if (id == CommanderId && _commander == null && Volatile.Read(ref _commanderAt) != null)
            {
                lock (Gate) Orders.Add((id, order)); // the view was opened just now
                continue;
            }
            if ((id == CommanderId ? _commander : Ours.Values.FirstOrDefault(f => f.Id == id)) is not { } f)
                continue;
            if (f.Aboard && (id != CommanderId || order.Kind == OrderKind.Unload))
            {
                if (order.Kind == OrderKind.Unload)
                    Fleet.LetOut(f.Body);
                continue; // everything else only on their own feet
            }
            if (order.Kind == OrderKind.Unload)
                continue;
            if (f.Id == CommanderId)
                f.Route.Set(order.Kind == OrderKind.Stop ? null : order); // the line of orders is kept where they walk
            else if (!f.Route.Take(order.Kind == OrderKind.Stop ? null : order, order.Queued, last => order.Home(last, f.Body.Data.GetWorldTransform().Position)))
                continue;
            Begin(f);
            if (f.Id != CommanderId && MovementOf(server, f.Body) is { } walk)
                walk.Stop();
        }
    }

    /// <summary>Gets ready for the order they have now. One that has become pointless is left out.</summary>
    private static void Begin(Fighter f)
    {
        CeaseFire(f);
        f.Target = null;
        f.Chosen = false;
        f.LookAt = f.MoveAt = 0;
        f.Cruises = f.Lands = f.Over = false;
        f.GamesWayUntil = f.WaitUntil = 0;
        f.Escape.Clear();
        f.BackedOff = f.Failed = f.Stood = 0;
        f.Ways.Reset();
        f.Walking = false;
        f.Hop = LongestHop;
        f.Hauls = f.Loot.Lost = false;
        f.FullWith = 0;
        f.HaulWait = 0;
        f.Dig = null;
        f.Mends = null;
        f.Lacks = null;
        f.Outside = false;
        f.Wrecks = null;
        f.Depot = null;
        f.Refused.Clear();
        f.WorkedAt = RtsView.Now;
        if (f.Order is not { Kind: OrderKind.Attack } order)
            return;
        f.Target = order.Person != 0 ? BodyOf(order.Person) : GridAt(FoesOf(f), order.At);
        f.Chosen = f.Target != null;
        if (!f.Chosen)
            End(f);
    }

    /// <summary>The order is done, on to the next one. What the commander does next is decided where they walk.</summary>
    private static void End(Fighter f)
    {
        if (f.Id == CommanderId)
        {
            _commanderEnded = f.Route.Now;
            f.SteerAt = RtsView.Now + 0.3; // the next one may be on its way here
            f.Route.Set(null);
        }
        else
            f.Route.Done();
        Begin(f);
    }

    /// <summary>Server thread. The grid that was clicked here, also when it has moved on a little.</summary>
    public static Entity? GridAt(List<(Entity Entity, bool Grid)> foes, Vector3D at) =>
        foes.Where(e => e.Grid && GridScanner.Alive(e.Entity) && (e.Entity.Data.GetWorldTransform().Position - at).Length() < 300).Select(e => e.Entity)
            .MinBy(e => (e.Data.GetWorldTransform().Position - at).LengthSquared());

    /// <summary>Server thread. What somebody or something that is shot at is called, in quotes if it is a name.</summary>
    public static string NameOf(Entity target)
    {
        if (target.TryGet<CubeGridComponent>() is { } grid)
            return $"\"{grid.DisplayName}\"";
        if (target.TryGet<CubeBlockComponent>() is { } block)
            return $"\"{block.Grid.DisplayName}\"";
        if (Ours.TryGetValue(target, out var known))
            return $"a {known.Name.ToLowerInvariant()}";
        return _commander != null && ReferenceEquals(target, _commander.Body) ? "the commander" : "a hostile person";
    }

    /// <summary>Server thread. Sends up to so many of one side to a transport, the closest first.</summary>
    /// <returns>How many are coming.</returns>
    public static int Call(Team hostile, int ship, Vector3D at, double reach, int most)
    {
        int called = 0;
        foreach (var f in Ours.Values.Where(f => f.Hostile == hostile && !f.Aboard && Living(f.Body)).Select(f => (Fighter: f, Away: (f.Body.Data.GetWorldTransform().Position - at).Length()))
            .Where(f => f.Away < reach).OrderBy(f => f.Away).Take(most).Select(f => f.Fighter).ToList())
        {
            f.Route.Set(new Order(OrderKind.Board, at, ship, Auto: true));
            Begin(f);
            called++;
        }
        return called;
    }

    /// <summary>Server thread. How many are still on their way to this transport.</summary>
    public static int Coming(int ship) => Ours.Values.Count(f => f.Order.Kind == OrderKind.Board && f.Order.Person == ship);

    // ------------------------------------------------------------------ the brain

    private static void Think(Session server, Fighter f, double now)
    {
        bool commander = f.Id == CommanderId;
        f.Aboard = f.Body.TryGet<SeatableComponent>()?.CurrentSeat != null;
        if (f.Aboard)
        {
            if (f.Fires)
                CeaseFire(f);
            if (!commander) // theirs waits until they get out
            {
                f.Route.Set(null);
                f.Target = null;
                f.Chosen = false;
            }
            f.Walking = f.Hovers = f.Cruises = f.Lands = f.Over = false;
            f.Doing = "On board";
            return;
        }
        Vector3D at = f.Body.Data.GetWorldTransform().Position;
        var gun = ShootAtTargetNode.FindGunTool(f.Body);
        var order = f.Order;

        // What to shoot at: what they were told to, else what is close enough. Just walking, they don't stop for it.
        if (f.Target != null && !(GridScanner.Alive(f.Target) && (f.Target.TryGet<CharacterLifeComponent>() is not { } life || life.IsAlive)))
        {
            // A grinder goes on with what is left of it.
            f.Target = f.Chosen && f.Wrecks is { } gone ? Wrecks.Next(gone, at) : null;
            if (f.Chosen && f.Target == null)
            {
                End(f);
                order = f.Order;
            }
        }
        if (!commander && order.Kind == OrderKind.Stop && f.Target == null)
            MakeRoom(f);
        if (commander || f.Kind?.Tool != null || f.Kind?.Name == Medic)
        {
            bool busy = Work(server, f, now);
            Hands(f);
            Show(f, now);
            if (busy)
                return;
        }
        else if (f.Kind?.Weapon == Pistol)
            Hands(f);
        order = f.Order;
        if (!f.Chosen && now >= f.LookAt)
        {
            f.LookAt = now + SecondsBetweenLooks;
            f.Target = order.Kind is OrderKind.Move or OrderKind.Harvest or OrderKind.Board ? null : FoesOf(f).Where(e => GridScanner.Alive(e.Entity) && !(e.Grid && f.Kind?.Weapon == Pistol)) // a pistol does nothing to a grid
                .Select(e => (e.Entity, Away: (AimAt(e.Entity) - at).Length() - Wide(e.Entity), e.Grid)).Where(e => e.Away < (e.Grid ? SightGrid : SightPerson))
                .OrderBy(e => e.Grid).ThenBy(e => e.Away).Select(e => e.Entity).FirstOrDefault(e => Clear(server, f.Body, e));
        }

        bool fires = false;
        // A rocket that goes off right before them hits them too: a few steps back first.
        Vector3D? back = f.Target is { } close && f.Kind?.Name == Rocketeer && (GridScanner.Bounds(close)?.Distance(at) ?? 99) < RocketNear
            ? at + Vector3D.Normalize(Steering.Along(AimAt(close), at, (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp()) + new Vector3D(0.01, 0, 0.01)) * RocketNear : null;
        if (f.Target is { } target && gun != null && back == null)
        {
            Vector3D aim = AimAt(target);
            double reach = Math.Min(gun.LoadedProjectile?.Range ?? 100, f.Chosen ? SightGrid : double.MaxValue) * 0.8 + Wide(target);
            if ((aim - at).Length() < reach && Clear(server, f.Body, target))
            {
                fires = true;
                if (!commander && MovementOf(server, f.Body) is { } turn)
                {
                    // In the air they stay where they are, as long as they can hit it from there.
                    if (f.Walking && !f.Hovers)
                        turn.Stop();
                    f.Walking = false;
                    if (!f.Hovers)
                        turn.SetFacingOverride(aim);
                }
                UpperBodyAim.AimAt(f.Body, aim);
                gun.AimPoint = aim;
                Vector3D look = (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetForward(), way = Vector3D.Normalize(aim - at);
                // Not through their own shoulder: first turn round.
                gun.IsShooting = commander || Vector3D.Dot(look, way) > 0.6;
            }
        }
        if (!fires && f.Fires)
            CeaseFire(f);
        f.Fires = fires;

        var ride = order.Kind == OrderKind.Board ? Fleet.Transport(order.Person) : null;
        if (order.Kind == OrderKind.Board && (ride == null || order.Auto && (ride.Value.At - at).Length() > 200))
        {
            End(f); // it left without them
            order = f.Order;
        }
        // What flies is out of reach from the ground: fly up until it is just within range.
        bool rises = false;
        if (f.Target is { } flying && f.Chosen && order.Kind == OrderKind.Attack)
        {
            Vector3D aim = AimAt(flying), top = (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp();
            double reach = Math.Min(gun?.LoadedProjectile?.Range ?? 100, SightGrid) * 0.8 + Wide(flying);
            bool high = Above(server, flying, aim, top) > Steering.High;
            if (high && f.Flies && (fires ? f.Hovers : Steering.Along(at, aim, top).Length() < reach + 80))
            {
                rises = true;
                // Not a new place every moment, or they never come to rest.
                if (!f.Hovers || !fires && (f.Perch - aim).Length() > reach || (f.Perch - aim).Length() < reach * 0.3)
                    f.Perch = Steering.Perch(at, aim, top, reach);
                if (GroundAt(server, f.Perch) is { } ground && Vector3D.Dot(f.Perch - ground, top) is < 4 and var low)
                    f.Perch += top * (4 - low);
                rises = Hover(server, f, f.Perch, aim);
            }
        }
        Vector3D? go = fires ? null : back != null ? back : order.Kind switch
        {
            OrderKind.Move or OrderKind.AttackMove or OrderKind.Patrol or OrderKind.Harvest => order.At,
            OrderKind.Attack when f.Target is { } far => Above(server, far, AimAt(far), (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp()) > Steering.High ? GroundAt(server, AimAt(far)) ?? AimAt(far) : AimAt(far),
            OrderKind.Board => ride!.Value.At,
            _ => null,
        };
        double stop = back != null ? 2.5 : order.Kind == OrderKind.Attack ? 25 : order.Kind == OrderKind.Board ? ride!.Value.Wide + 9 : 2.5; // there is often no way right up to it
        Vector3D up = (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp();
        // Below a rock they were sent onto is not there yet.
        bool there = go is { } goal && Steering.Along(at, goal, up).Length() < stop && !(f.Flies && Vector3D.Dot(goal - at, up) > OnTop && Raised(server, f, goal, up) > OnTop);
        if (there && order.Kind == OrderKind.Board && Math.Abs(Vector3D.Dot(ride!.Value.At - at, up)) > ride.Value.Wide + 10)
        {
            // Still up in the air: they wait below it.
            Walk(server, f, null, stop, now);
            f.WorkedAt = now;
            f.Doing = "Waiting for the transport to land";
            return;
        }
        if (there && order.Kind is OrderKind.Move or OrderKind.AttackMove or OrderKind.Patrol or OrderKind.Board && there)
        {
            if (order.Kind == OrderKind.Board)
                Fleet.Seat(order.Person, f.Body);
            End(f);
            order = f.Order;
            go = null;
        }
        if (!rises)
        {
            Walk(server, f, there ? null : go, stop, now, stop < 5 ? 0 : stop + 10 + (order.Kind == OrderKind.Attack && f.Target is { } big ? Wide(big) : 0));
            if (commander && fires)
                Face(server, f, AimAt(f.Target!));
        }
        if (commander && order.Kind == OrderKind.Harvest && there)
        {
            // With something else to do they go and do that.
            if (!Dig(server, f, now, RtsView.Rules.CommanderMiningPerMinute))
                if (f.Unloads && !f.Loot.Lost && f.Loot.Carried > 0)
                    f.Hauls = true;
                else
                    _commanderEnded = f.Order;
        }
        else
            f.WorkedAt = now;
        f.Doing = fires ? $"Shooting at {NameOf(f.Target!)}" : order.Kind switch
        {
            OrderKind.Move => "On the way", OrderKind.AttackMove => "Advancing, shoots at what is hostile", OrderKind.Attack when f.Target != null => $"Attacking {NameOf(f.Target)}",
            OrderKind.Patrol => "On patrol", OrderKind.Board => "Going aboard",
            OrderKind.Harvest => there ? f.Doing.StartsWith("On ", StringComparison.Ordinal) || f.Doing == "" ? "Digging" : f.Doing : "On the way to the ore",
            _ => "Waiting for orders",
        };
    }

    private static double _stillAt; // when to write the next one down

    private static void Walk(Session server, Fighter f, Vector3D? go, double stop, double now, double lands = 0)
    {
        AIMovementComponent? walk = null; // the commander has none
        if (f.Id == CommanderId)
            f.Hovers |= f.Order.Kind != OrderKind.Stop && Jets(f); // also when it was the player who took off
        else
        {
            if (ControllerOf(server, f.Body) is not { } brain)
                return;
            // The game puts people to sleep who are far from the commander. Not those with something to do.
            if (go != null || Needed(f))
                Wake(brain);
            else if (brain.IsAsleep)
                return;
            walk = brain.Entity.TryGet<AIMovementComponent>();
            if (walk is not { IsControllingEntity: true })
                return;
        }
        if (go == null && f.Hovers)
        {
            if (walk == null && !f.Cruises && f.Order.Kind == OrderKind.Stop && now < f.SteerAt)
            {
                _way = _errand;
                return;
            }
            f.Cruises = f.Lands = false;
            ComeDown(server, f, walk, now);
            return;
        }
        if (go is not { } goal)
        {
            // One who is just coming down lands first.
            if (f.Walking && walk?.IsLandingPending == true)
                return;
            if (f.Walking)
                walk?.Stop();
            f.Walking = false;
            return;
        }
        if (Cruise(server, f, walk, goal, lands, now))
            return;
        if (walk == null && GroundAt(server, f.Body.Data.GetWorldTransform().Position) == null)
        {
            _way = new Errand(goal, null, true); // in space
            return;
        }
        // Down first, wherever they are up there: the rest of the way starts on the ground.
        if (f.Hovers)
        {
            ComeDown(server, f, walk, now);
            return;
        }
        if (walk == null)
        {
            Tread(server, f, goal, now);
            return;
        }
        if (walk.IsNavigationWarmingUp)
            return;
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D at = stands.Position, up = (Vector3D)stands.Orientation.GetUp();
        bool changed = (goal - f.Goal).Length() > 3;
        // The next hop is chosen a little before the last one ends, so they don't land in between.
        bool next = !changed && (f.Going - goal).Length() > 1 && Steering.Along(at, f.Going, up).Length() < 25;
        // Also when what they follow moves: not a new way every moment. A new order clears Walking.
        if (f.Walking && !next && now < f.MoveAt)
            return;
        bool stuck = f.Walking && !changed && !next && (at - f.Last).Length() < 2;
        if (f.Walking && !changed && !next && !stuck && walk.IsMoveUnderWay)
        {
            (f.Last, f.MoveAt, f.Stood) = (at, now + SecondsWithoutWay, 0);
            return;
        }
        // Shooting stops them, and so they would ask anew each time they lose sight of somebody.
        if (!f.Ways.Ready(now))
            return;
        if (stuck)
        {
            Timers.All.Count("stood still");
            // Asking for a way again and again takes long and does not help: over it.
            if (f.Flies && ++f.Stood >= 2 && now >= f.WaitUntil)
            {
                (f.Stood, f.Over, f.Walking, f.GamesWayUntil) = (0, true, false, 0);
                walk.Stop();
                return;
            }
            if (now >= _stillAt)
            {
                _stillAt = now + 5;
                Log.Write($"{f.Name} {f.Id} stands still, {Steering.Along(at, goal, up).Length():0} m to go in hops of {f.Hop:0} m: under way {walk.IsMoveUnderWay}, mode {walk.CurrentMode}, blocked {walk.LastMoveBlocked}.");
            }
        }
        f.Hop = stuck ? f.Hop <= ShortestHop ? LongestHop : f.Hop / 2 : changed ? LongestHop : f.Hop;
        (f.Goal, f.Last, f.MoveAt) = (goal, at, now + (changed ? 1.5 : SecondsWithoutWay));
        walk.ClearFacingOverride();
        if (f.Flies && (walk.Capabilities & AIMovementType.Flight) == 0)
            walk.SetCapabilities(AIMovementType.Flight | AIMovementType.Grounded);
        double far = Steering.Along(at, goal, up).Length();
        PathRequestResult found;
        do
        {
            Vector3D to = Steering.Hop(at, goal, up, f.Hop);
            bool last = (to - goal).Length() < 0.1;
            if (!last)
                to = GroundAt(server, to) ?? to;
            f.Going = to;
            // Far away they fly, like the commander does. Close by the game takes the way on foot if there is one.
            ForcedFlight? fly = f.Flies && far > FlyFrom ? new ForcedFlight(last ? FlightLandingStyle.Hero : FlightLandingStyle.Gentle, last ? 4 : 0) : null;
            found = walk.MoveTo(to, allowPartialPath: true, arriveDistance: (float)stop * 0.5f, flight: fly);
            if (found != PathRequestResult.Ok && fly != null)
                found = walk.MoveTo(to, allowPartialPath: true, arriveDistance: (float)stop * 0.5f);
        }
        while (found != PathRequestResult.Ok && (f.Hop /= 2) >= ShortestHop);
        f.Hop = Math.Max(f.Hop, ShortestHop);
        f.Ways.Asked(now, found == PathRequestResult.Ok);
        Timers.All.Count(found == PathRequestResult.Ok ? "ways found" : "ways refused");
        if (!f.Walking || found != PathRequestResult.Ok)
            Log.Write($"{f.Name} {f.Id}: {(f.Flies && far > FlyFrom ? "flies" : "walks")} {far:0} m in hops of {f.Hop:0} m, {found}.");
        f.Walking = true;
    }

    /// <summary>
    /// The commander on foot: straight on, and over it when that doesn't work. The game finds ways on foot only for its own NPCs.
    /// </summary>
    private static void Tread(Session server, Fighter f, Vector3D goal, double now)
    {
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D at = stands.Position;
        if (!f.Walking || now >= f.MoveAt)
        {
            // Nor do they walk off a roof.
            f.Over = f.Walking && (at - f.Last).Length() < 2 || GroundAt(server, at) is { } below && Vector3D.Dot(at - below, (Vector3D)stands.Orientation.GetUp()) > 4;
            (f.Last, f.MoveAt, f.Walking) = (at, now + SecondsStuck, true);
        }
        _way = new Errand(goal, null, false);
    }

    /// <summary>Their jetpack is on.</summary>
    private static bool Jets(Fighter f) => f.Body.TryGet<CharacterMovementComponent>()?.CurrentMovementState == CharacterMovementState.Jetpack;

    /// <summary>Flies straight to a point and stays there.</summary>
    private static bool Hold(Fighter f, AIMovementComponent? walk, Vector3D to, Vector3D face)
    {
        if (walk == null)
        {
            _way = new Errand(to, face, true);
            return true;
        }
        if ((walk.Capabilities & AIMovementType.Flight) == 0)
            walk.SetCapabilities(AIMovementType.Flight | AIMovementType.Grounded);
        return walk.HoldInAir(to, null, face);
    }

    private const double SecondsStuck = 2; // on foot
    private const double SecondsBetweenSteers = 0.3, SecondsOnGamesWay = 10, MostLift = 48, SecondsForEscape = 4, EscapeUp = 14;
    private const int MostBackOffs = 3; // at one place

    private const double OnTop = 3; // metres above the ground: on a rock

    /// <summary>How far above the ground of the planet the place is they were sent to. 0 in space, and for what they work on or attack.</summary>
    private static double Raised(Session server, Fighter f, Vector3D place, Vector3D up) =>
        f.Order.Kind is OrderKind.Move or OrderKind.AttackMove or OrderKind.Patrol && (place - f.Order.At).Length() < 0.5 && GroundAt(server, place) is { } ground ? Math.Max(0, Vector3D.Dot(place - ground, up)) : 0;

    /// <summary>
    /// Flies somebody a long way straight over the ground. The game's own flights need a map of the air all along the way,
    /// for each one of them: that is slow to make, and they stand still until it is there.
    /// </summary>
    /// <param name="lands">So far from the goal they come down and walk the rest. 0: right above it.</param>
    /// <returns>False if they have to go the game's way.</returns>
    private static bool Cruise(Session server, Fighter f, AIMovementComponent? walk, Vector3D goal, double lands, double now)
    {
        if (f.Over)
            lands = 0;
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D at = stands.Position, up = (Vector3D)stands.Orientation.GetUp();
        if (PlanetUp(server, at) is { } away)
            up = away;
        double far = Steering.Along(at, goal, up).Length();
        if (f.Flies && walk != null && GroundAt(server, at) == null && GroundAt(server, goal) == null)
            return Float(server, f, walk, at, goal, up, lands, now);
        // Onto a rock they always fly, and high enough to come down on it.
        double raised = f.Flies ? Raised(server, f, goal, up) : 0;
        bool onto = raised > OnTop;
        if (onto)
            lands = 0;
        else
            raised = 0;
        if (f.Lands || f.Cruises && far <= lands)
        {
            (f.Cruises, f.Lands) = (false, f.Hovers);
            if (f.Hovers)
                ComeDown(server, f, walk, now);
            f.Over = false;
            return f.Lands = f.Hovers;
        }
        if ((f.BackedOff > 0 || f.Failed > 0) && (at - f.StuckAt).Length() > 40)
            f.BackedOff = f.Failed = 0; // that is behind them
        if (f.Flies && now < f.WaitUntil && far > FlyFrom)
        {
            if (walk == null)
                _way = _errand;
            return true;
        }
        if (!f.Flies || now < f.GamesWayUntil || !f.Cruises && !f.Over && !onto && far < Math.Max(FlyFrom, lands + 20))
            return f.Cruises = false;
        if (f.Cruises && now < f.SteerAt)
        {
            if (walk == null)
                _way = _errand; // still the same
            return true;
        }
        if (!f.Cruises)
        {
            (f.Last, f.MoveAt, f.Lift) = (at, now + SecondsWithoutWay, 0);
            f.Escape.Clear();
            walk?.ClearFacingOverride();
            Log.Write($"{f.Name} {f.Id}: flies {far:0} m straight.");
        }
        else if (f.Escape.TryPeek(out var free))
        {
            f.SteerAt = now + SecondsBetweenSteers;
            (f.Last, f.MoveAt) = (at, now + SecondsWithoutWay);
            if ((at - free).Length() > 1.5 && now < f.EscapeUntil)
                return Hold(f, walk, free, at + Steering.Along(at, goal, up) + up) || Give("cannot fly");
            f.Escape.Dequeue();
            f.EscapeUntil = now + SecondsForEscape;
            if (f.Escape.Count == 0 && GroundAt(server, at) is { } under)
                // They stay up there until they are past it.
                (f.Lift, f.LiftUntil) = (Math.Clamp(Vector3D.Dot(at - under, up) - Steering.Cruise, 0, MostLift), now + 6);
            f.SteerAt = now;
            return true;
        }
        else if (now >= f.MoveAt)
        {
            if ((at - f.Last).Length() < 2)
            {
                if (far > FlyFrom || onto)
                    return BackOff() || Give("does not get on");
                f.Lands = true; // close enough to walk the rest
                ComeDown(server, f, walk, now);
                return true;
            }
            (f.Last, f.MoveAt) = (at, now + SecondsWithoutWay);
        }
        f.SteerAt = now + SecondsBetweenSteers;
        if (Steering.Ahead(at, goal, up, p => GroundAt(server, p), Math.Max(f.Lift, raised)) is not { } to)
            return Give("no ground below");
        // Over a building or a ship in the way, unless there is a roof above them.
        // What they come down in front of is not in the way.
        Vector3D chest = at + up, ahead = to - at;
        if (Blocked(server, f.Body, chest, chest + ahead * Math.Clamp((far - lands) / Math.Max(ahead.Length(), 0.1), 0, 1)))
        {
            // Off a high rock: level, until the way down is free.
            Vector3D level = Steering.Level(at, goal, up, far - lands);
            if (level.LengthSquared() > 1 && !Blocked(server, f.Body, chest, chest + level))
                to = at + level;
            else
            {
                // How high they are above what is below them: a rock can be higher than any building.
                double height = GroundAt(server, at) is { } below ? Vector3D.Dot(at - below, up) : 0, over = Below(server, f.Body, at, up) is { } firm ? Vector3D.Dot(at - firm, up) : height;
                if (over > Steering.Cruise + MostLift + raised || Blocked(server, f.Body, chest, chest + up * 10))
                    return BackOff() || Give("something is in the way");
                // A bit above where they are now, and kept until they are past it.
                (f.Lift, f.LiftUntil) = (Math.Max(0, height - Steering.Cruise + 6), now + 4);
                to = at + up * 8;
            }
        }
        else if (now >= f.LiftUntil)
            f.Lift = Math.Max(0, f.Lift - 1);
        if (!Hold(f, walk, to, at + Steering.Along(at, goal, up) + up))
            return Give("cannot fly");
        (f.Cruises, f.Hovers, f.Walking) = (true, true, false);
        (f.Sank, f.SankAt, f.Rests) = (default, 0, false);
        return true;

        // Away from it a bit, to where nothing is above them, and then up.
        bool BackOff()
        {
            if (f.BackedOff >= MostBackOffs)
                return false;
            Vector3D chest = at + up;
            foreach (var spot in Steering.BackOff(at, goal, up, Math.Min(f.BackedOff + f.Failed, 5)))
            {
                if (Blocked(server, f.Body, chest, spot + up) || Blocked(server, f.Body, spot + up, spot + up * (EscapeUp + 3)))
                    continue;
                if (f.BackedOff++ == 0 && f.Failed == 0)
                    f.StuckAt = at;
                f.Escape.Clear();
                f.Escape.Enqueue(spot);
                f.Escape.Enqueue(spot + up * EscapeUp);
                (f.EscapeUntil, f.SteerAt, f.Cruises, f.Hovers, f.Walking) = (now + SecondsForEscape, now, true, true, false);
                if (walk == null)
                    _way = _errand;
                Timers.All.Count("backed off");
                Log.Write($"{f.Name} {f.Id}: backs off {(spot - at).Length():0} m and goes over it, {far:0} m to go.");
                return true;
            }
            return false;
        }

        bool Give(string why)
        {
            f.Escape.Clear();
            // The game's way, that takes it long. After that they wait before they try again, and now and then ask the game once more.
            if (f.Failed++ == 0 && f.BackedOff == 0)
                f.StuckAt = at;
            f.BackedOff = 0;
            if (f.Failed % 4 != 1 && far > FlyFrom)
            {
                f.WaitUntil = now + Steering.Patience(f.Failed - 1);
                Log.Write($"{f.Name} {f.Id}: waits {f.WaitUntil - now:0} s, {why}. {far:0} m to go.");
                Timers.All.Count("not straight");
                // Up there or down here, where they are.
                f.Walking = false;
                return f.Cruises = f.Hovers = Hold(f, walk, at, at + Steering.Along(at, goal, up) + up);
            }
            Log.Write($"{f.Name} {f.Id}: goes the game's way for a while, {why}. {far:0} m to go.");
            Timers.All.Count("not straight");
            f.GamesWayUntil = now + SecondsOnGamesWay;
            f.Ways.Reset();
            return f.Cruises = f.Over = false;
        }
    }

    /// <summary>In space: straight to it, and over what is in the way. There is no ground to go by.</summary>
    private static bool Float(Session server, Fighter f, AIMovementComponent walk, Vector3D at, Vector3D goal, Vector3D up, double lands, double now)
    {
        if (f.Cruises && now < f.SteerAt)
            return true;
        f.SteerAt = now + SecondsBetweenSteers;
        Vector3D way = goal - at;
        double far = way.Length(), ahead = Math.Min(far - lands - 1, 20);
        bool blocked = ahead > 1 && Blocked(server, f.Body, at + up, at + up + way * (ahead / far));
        if (!Hold(f, walk, blocked ? at + up * 8 : goal, at + way + up))
            return false;
        if (!f.Cruises)
            Log.Write($"{f.Name} {f.Id}: floats {far:0} m.");
        (f.Cruises, f.Hovers, f.Walking, f.Lands) = (true, true, false, false);
        return true;
    }

    /// <summary>Something other than one of our people stands between two places.</summary>
    private static bool Blocked(Session server, Entity self, Vector3D from, Vector3D to)
    {
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = (Vector3)(to - from) };
        args.IgnoredEntities.Add(self.DEntity);
        server.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        args.Dispose();
        foreach (var hit in buffer)
            return !Ours.Keys.Any(b => b.DEntity == hit.Body);
        return false;
    }

    private const double LooksDown = 80;

    /// <summary>What one would land on: ground, rock or roof. Null when nothing is near below.</summary>
    public static Vector3D? Below(Session server, Entity self, Vector3D at, Vector3D up)
    {
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = at + up, Direction = (Vector3)(up * -(LooksDown + 1)) };
        args.IgnoredEntities.Add(self.DEntity);
        server.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        args.Dispose();
        foreach (var hit in buffer)
            return Ours.Keys.Any(b => b.DEntity == hit.Body) ? null : hit.Position;
        return null;
    }

    /// <summary>The planet's surface above or below a place.</summary>
    public static Vector3D? GroundAt(Session server, Vector3D at)
    {
        if (server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is not { } closest || closest.Distance >= closest.Planet.Component.MaxAltimeterRadius)
            return null;
        var local = (Vector3)WorldTransform.TransformInv(at, closest.Planet.Transform);
        return closest.Planet.Component.QuerySurfacePosition(local, out Vector3 surface) ? WorldTransform.Transform((Vector3D)surface, closest.Planet.Transform) : null;
    }

    /// <summary>Away from the centre of the nearest planet, if it is within so many times its reach (the end of its altimeter); null in deep space.</summary>
    public static Vector3D? PlanetUp(Session server, Vector3D at, double reach = 3)
    {
        if (server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is not { } closest || closest.Distance >= closest.Planet.Component.MaxAltimeterRadius * reach)
            return null;
        Vector3D away = at - closest.Planet.Transform.Position;
        return away.Length() < 1 ? null : Vector3D.Normalize(away);
    }

    private static void CeaseFire(Fighter f)
    {
        f.Fires = false;
        if (!GridScanner.Alive(f.Body))
            return;
        if (ShootAtTargetNode.FindGunTool(f.Body) is { } gun)
        {
            gun.IsShooting = false;
            gun.AimPoint = null;
        }
        UpperBodyAim.Release(f.Body, 0.5f);
        if (f.Id != CommanderId && _server is { } server)
            if (!f.Hovers)
                MovementOf(server, f.Body)?.ClearFacingOverride();
    }

    // ------------------------------------------------------------------ helpers

    private static AIControllerComponent? ControllerOf(Session server, Entity body) =>
        body.Data.TryGet<AIControllerData>(out var held) ? Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, held.Controller))?.TryGet<AIControllerComponent>() : null;

    private static AIMovementComponent? MovementOf(Session server, Entity body) =>
        ControllerOf(server, body)?.Entity.TryGet<AIMovementComponent>() is { IsControllingEntity: true } walk ? walk : null;

    public static Vector3D AimAt(Entity target)
    {
        if (target.TryGet<CubeGridComponent>() != null)
            return GridScanner.Bounds(target)?.Center ?? target.Data.GetWorldTransform().Position;
        var stands = target.Data.GetWorldTransform();
        return stands.Position + (Vector3D)stands.Orientation.GetUp() * 1.1;
    }

    public static double Wide(Entity target) => target.TryGet<CubeGridComponent>() != null && GridScanner.Bounds(target) is { } box ? box.Size.Length() / 2 : 0;

    /// <summary>Nothing stands between them.</summary>
    private static bool Clear(Session server, Entity from, Entity to)
    {
        Vector3D eye = CharacterComponent.GetEyePosition(from), aim = AimAt(to);
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = eye, Direction = (Vector3)(aim - eye) };
        args.IgnoredEntities.Add(from.DEntity); // not through a "using" variable, that would add to a copy
        server.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        args.Dispose();
        foreach (var hit in buffer)
            return hit.Body == to.DEntity || (hit.Position - aim).Length() < Math.Max(1, Wide(to));
        return true;
    }
}
