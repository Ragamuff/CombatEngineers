using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>What is remembered about the computer opponent. Never changed, only replaced.</summary>
/// <param name="People">Who lives in its outpost, also those at work. Below 0: the outpost never stood yet.</param>
/// <param name="Wave">Attacks so far, <paramref name="Wait"/>: seconds until the next one at the earliest.</param>
/// <param name="Spots">Where its buildings went, and from there to the farthest corner.</param>
/// <param name="Away">Where the soldiers are that it sent out, to know them again when the world is loaded.</param>
internal sealed record Rival(double People, int Wave, double Wait, int Trained, bool Beaten, IReadOnlyList<(Vector3D At, double Wide)> Spots, IReadOnlyList<Vector3D> Away)
{
    public LeaderState Leader { get; init; }
    /// <summary>Messages its commander has sent to the player: one with every attack on them.</summary>
    public int Told { get; init; }
    /// <summary>Attacks in the air.</summary>
    public IReadOnlyList<Coming> Coming { get; init; } = Array.Empty<Coming>();
    /// <summary>Where crafts of earlier ones came down.</summary>
    public IReadOnlyList<Vector3D> Landed { get; init; } = Array.Empty<Vector3D>();
    /// <summary>Where transports stand that have not left yet.</summary>
    public IReadOnlyList<Vector3D> Transports { get; init; } = Array.Empty<Vector3D>();
}

/// <summary>An attack on its way to the other planet.</summary>
/// <param name="Left">Seconds until it lands.</param>
/// <param name="Crafts">Keys of the designs.</param>
internal sealed record Coming(double Left, Vector3D At, Troop Who, IReadOnlyList<string> Crafts);

/// <summary>
/// A side the computer plays: a base on starting patches of its own, soldiers, and attacks that get bigger. The locals
/// live near the player and walk; the main enemy is on the other planet, so its soldiers land near what they attack.
/// It does what a player does: it places designs from the bar, pays for them, and its stations dig real ore.
/// Not as in the player's base: nothing has to be connected, and its smelter turns any ore into any part.
/// Client scene, also while the command view is closed.
/// </summary>
internal sealed class Opponent
{
    private const double SecondsBetween = 2, Territory = 1000, SecondsToLoad = 30, SecondsUntilBeaten = 90, SecondsToSettle = 15, SecondsOfFlight = 300, SecondsToPrepare = 25, SecondsOnGround = 150, SecondsAhead = 480;

    private static readonly Opponent[] All = Team.Rivals.Select(t => new Opponent(t)).ToArray();
    private readonly Team _team;
    private Opponent(Team team) => _team = team;

    /// <summary>Client scene, also while the command view is closed.</summary>
    public static void World(Session client)
    {
        foreach (var one in All)
            one.Step(client);
        Allies.Step(client);
    }

    /// <summary>Its soldiers have to fly to the player.</summary>
    private bool Flies => _team == Team.Enemy && !WorldState.Setup.Near;
    private string Name => _team == Team.Locals ? "The locals" : $"The {SideText.NameOf(_team).ToLowerInvariant()} side";
    private string Verb(string one, string many) => _team == Team.Locals ? many : one;

    /// <summary>Soldiers on their way to the other planet.</summary>
    private sealed record Flight(double Lands, Vector3D At, Troop Who, IReadOnlyList<string> Crafts)
    {
        public Vector3D? Place; // known shortly before
    }
    private readonly List<(Vector3D At, double Leaves)> _transports = new();
    private double _holdUntil; // crafts wait for the soldiers, who are slower
    private readonly List<Flight> _flights = new();
    private readonly List<Vector3D> _landed = new(); // where crafts were put down

    private Session? _session;
    private double _next, _last, _awakeAt, _seenAt, _settleUntil, _refreshAt, _searchAt;
    private bool _seen; // something of its base was there since the world was loaded
    private readonly HashSet<int> Sent = new();
    private readonly List<Vector3D> Lost = new(); // where soldiers were on their way when the world was saved
    private (Wish Wish, Design Design, WorldTransform Place, Task<EntityBundle?> Load)? _placing;
    private string _told = "";
    private string? _lastKind; // of building that was attacked
    private int _rounds; // so that militia go somewhere else every time

    private volatile IReadOnlyDictionary<Guid, int> _savesFor = Costs.Nothing;

    /// <summary>Any thread. The price of the building its smelter is to make parts for; nothing without a smelter that runs.</summary>
    public static IReadOnlyDictionary<Guid, int> SavesFor(Team team) => All.First(o => o._team == team)._savesFor;

    private void Step(Session client)
    {
        double now = RtsView.Now;
        if (!ReferenceEquals(client, _session))
        {
            _session = client;
            (_next, _last, _awakeAt, _seenAt, _settleUntil) = (0, 0, 0, 0, 0);
            _placing = null;
            _savesFor = Costs.Nothing;
            _seen = false;
            Sent.Clear();
            Lost.Clear();
            _flights.Clear();
            _landed.Clear();
            _transports.Clear();
            _holdUntil = _groundUntil = 0;
            _lastKind = null;
            AreaLoader.RequestOpponent(_team, null);
            AreaLoader.RequestLanding(null);
        }
        if (now < _next)
            return;
        _next = now + SecondsBetween;
        double passed = _last == 0 ? 0 : Math.Min(now - _last, 5);
        _last = now;
        if (!FactoryWorld.LoadingOurs || DebugMenu.OpponentSleeps || RtsView.Rules.OpponentMetres <= 0
            || Sessions.Server is not { } server || !WorldState.Knows(server) || !WorldState.Setup.Has(_team) || _team == Team.Locals && !Hooks.ThirdSide.On
            || OreWorld.OpponentOf(client, _team) is not { } place)
            return;
        // It begins when the player has settled down.
        if (WorldState.RivalOf(_team) == null)
        {
            if (!WorldState.Centres.Any(c => c.Running))
                return;
            // The main enemy builds up its base first.
            WorldState.SetRival(_team, new Rival(-1, 0, OpponentRules.FirstMinutes(RtsView.Rules, Flies, WorldState.Setup.PauseOf(_team)) * 60, 0, false, Array.Empty<(Vector3D, double)>(), Array.Empty<Vector3D>()));
            Log.Write($"{Name}: begins at {place.At}.");
        }
        var me = WorldState.RivalOf(_team)!;
        if (Flies)
            Depart(); // also when nothing is left of its base
        if (me.Beaten)
        {
            _flights.Clear();
            AreaLoader.RequestOpponent(_team, null);
            return;
        }
        if (_awakeAt == 0)
        {
            _awakeAt = _seenAt = now;
            Lost.AddRange(me.Away);
            _flights.AddRange(me.Coming.Select(c => new Flight(now + SecondsToLoad + Math.Max(5, c.Left), c.At, c.Who, c.Crafts)));
            _landed.AddRange(me.Landed);
            _transports.AddRange(me.Transports.Select(t => (t, now + SecondsToLoad + SecondsOnGround)));
            if (me.Transports.Count > 0)
                AreaLoader.RequestLanding(me.Transports[0]);
            AreaLoader.RequestOpponent(_team, place.At);
        }
        if (now < _awakeAt + SecondsToLoad)
            return; // what it has already may only be appearing now
        if (!Designs.Complete)
        {
            if (now > _refreshAt)
            {
                _refreshAt = now + 20;
                Designs.Refresh(client, RtsView.Rules);
            }
            return;
        }

        var all = Fleet.Ships;
        var mine = all.Where(s => s.Side == _team.Side && !s.Moves && (s.At - place.At).Length() < Territory
            // A camp of the renegades close by is not what the locals built.
            && (Flies || me.Spots.Any(o => (o.At - s.At).Length() < o.Wide + 30))).ToList();
        var ready = mine.Where(s => s.Category.Complete).ToList();
        var sites = WorldState.Sites.Where(s => s.Hostile == _team && (s.At - place.At).Length() < Territory).ToList();
        _seen |= mine.Count > 0;
        // After loading, a base that never showed up counts as gone only while somebody of the player stands there.
        if (mine.Count > 0 || sites.Count > 0 || _placing != null || !_seen && !Army.People.Any(p => Foe(p.Side) && (p.At - place.At).Length() < 300))
            _seenAt = now;
        else if (me.People >= 0 && now > _seenAt + SecondsUntilBeaten)
        {
            WorldState.SetRival(_team, me with { Beaten = true });
            _savesFor = Costs.Nothing;
            BuildTool.Say($"{Name} {Verb("is", "are")} beaten: nothing is left of the base!", 30);
            Log.Write($"{Name}: beaten.");
            if (_team == Team.Enemy && me.Leader != LeaderState.Dead)
                Ending.Won($"Nothing is left of the base of {SideText.Commander(_team)}.");
            return;
        }
        me = Lead(place, me, ready);
        if (me.People >= 0 && mine.Count == 0 && sites.Count == 0 && _placing == null)
            return; // gone, or only not there at the moment
        // Where a building was destroyed is room for another.
        if (sites.Count == 0 && _placing == null && now > _settleUntil && now > _awakeAt + SecondsUntilBeaten
            && me.Spots.Where(s => mine.Any(m => (m.At - s.At).Length() < s.Wide + 2)).ToArray() is var still && still.Length < me.Spots.Count)
            me = me with { Spots = still };

        var mined = place.Patches.Where(p => mine.Any(s => Steering.Along(p.At, s.At, place.Up).Length() < NearPatch && OpponentRules.Is(s.Category.Title, OpponentRules.Station))).Select(p => p.Name).ToList();
        bool Has(string kind) => ready.Any(s => OpponentRules.Is(s.Category.Title, kind));
        bool power = Has(OpponentRules.Boiler) && Has(OpponentRules.Power);
        if (Has(OpponentRules.Outpost))
            me = me with
            {
                People = me.People < 0 ? RtsView.Rules.OutpostBeds : me.People + PopulationRules.PeoplePerMinute(0, OpponentRules.Supplied(mined, power), RtsView.Rules) * passed / 60,
            };
        double free = Math.Max(0, me.People) - ready.Sum(s => s.Category.Workers) - sites.Sum(s => s.Workers);
        me = me with { Wait = Math.Max(0, me.Wait - passed) };

        if (sites.Count > 0)
            _settleUntil = now + SecondsToSettle; // until the finished building is counted
        int kept = 0;
        if (sites.Count == 0 && now > _settleUntil)
            me = Build(client, place, me, mine, mined, power && Has(OpponentRules.Smelter), free, out kept);
        // Nobody is trained before it is known how many people the next building needs.
        if (sites.Count == 0 && _placing == null && now > _settleUntil)
            me = Train(place, me, ready, all, free - kept);
        me = Command(place, me, all, Has(OpponentRules.Outpost), Has(OpponentRules.Barracks));
        Land(client);
        WorldState.SetRival(_team, me);
    }

    private bool Foe(Side side) => SideText.Foes(side, _team.Side);

    /// <summary>Its commander: there as soon as the outpost stands, never leaves it, and is not replaced.</summary>
    private Rival Lead(OpponentPlace home, Rival me, List<Ship> ready)
    {
        if (me.Leader == LeaderState.Dead)
            return me;
        if (Army.Fell(_team))
        {
            string who = SideText.Commander(_team);
            Log.Write($"{Name}: {who} is dead.");
            if (_team == Team.Enemy)
                Ending.Won($"{who} is dead, and the war is over.");
            else
                BuildTool.Say($"{who}, who led the locals, is dead. They will not attack any more.", 20);
            WorldState.SetRival(_team, me with { Leader = LeaderState.Dead }); // the step may end before it is written
            return me with { Leader = LeaderState.Dead };
        }
        if (Army.People.Any(p => p.Side == _team.Side && p.Kind == Army.Chief))
            return me.Leader == LeaderState.Lives ? me : me with { Leader = LeaderState.Lives };
        if (me.Leader == LeaderState.Awaited && Army.InTraining(Army.Chief, _team).Count == 0 && ready.Find(s => OpponentRules.Is(s.Category.Title, OpponentRules.Outpost)) is { } outpost)
        {
            var (at, up, way) = Beside(home, me, outpost, me.Trained);
            Army.Train(Army.Chief, 0, new WorldTransform(at, Quaternion.CreateFromForwardUp(way, up)), _team, outpost.At);
        }
        return me;
    }

    // ------------------------------------------------------------------ building

    /// <param name="kept">People the next building needs, who are not to be trained meanwhile.</param>
    private Rival Build(Session client, OpponentPlace home, Rival me, List<Ship> mine, List<string> mined, bool smelts, double free, out int kept)
    {
        kept = 0;
        if (_placing is { } placing)
        {
            if (!placing.Load.IsCompleted)
                return me;
            _placing = null;
            if (!placing.Load.IsCompletedSuccessfully || placing.Load.Result is not { } bundle)
            {
                Tell($"\"{placing.Design.Name}\" can't be loaded.");
                return me;
            }
            // Its first outpost is free, like the player's.
            if (Construction.Begin(bundle, placing.Design, placing.Place, (Vector3D)RtsView.UpAt(placing.Place.Position), _team, free: placing.Wish.Kind == OpponentRules.Outpost) is not { } site)
                return me;
            Tell($"builds \"{site.Name}\" ({placing.Design.Category.Title}).");
            _savesFor = Costs.Nothing;
            _settleUntil = RtsView.Now + SecondsToSettle;
            return me with { Spots = me.Spots.Append((placing.Place.Position, site.Wide)).ToArray() };
        }
        if (OpponentRules.Next(mine.Select(s => s.Category.Title).ToList(), mined, me.People >= 0, kind => Designs.All.Any(d => Fits(d, kind))) is not { } wish)
        {
            _savesFor = Costs.Nothing;
            return me;
        }
        var design = Designs.All.Where(d => Fits(d, wish.Kind)).MinBy(Treasury.KilosOf);
        if (design == null)
        {
            Tell($"there is no design of a {wish.Kind.ToLowerInvariant()}.");
            return me;
        }
        if (wish.Kind != OpponentRules.Outpost)
        {
            kept = design.Category.Workers;
            if (Treasury.MissingFor(design, _team) is not { } missing)
                return me; // not counted yet
            _savesFor = smelts && missing.Count > 0 ? Treasury.PriceOf(design, _team) : Costs.Nothing;
            if (missing.Count > 0)
            {
                Tell($"saves for a {wish.Kind.ToLowerInvariant()}.");
                return me;
            }
            if (free < kept)
                return me;
        }
        if (RtsView.Now < _searchAt)
            return me;
        if (PlaceFor(client, home, me, wish, design) is not { } at)
        {
            Tell($"finds no place for a {wish.Kind.ToLowerInvariant()}{(wish.Ore == null ? "" : $" on {wish.Ore}")}.");
            _searchAt = RtsView.Now + 60; // looking for one is dear
            return me;
        }
        _placing = (wish, design, at, Task.Run(design.Load));
        return me;
    }

    private static bool Fits(Design d, string kind) => d is { Renegade: false, AsBuilding: true, IsTool: false, Category.Complete: true } && OpponentRules.Is(d.Category.Title, kind);

    /// <summary>Who attacks next, of those it can train and has researched.</summary>
    private Troop WaveOf(Rival me, bool outpost, bool barracks) =>
        me.Leader == LeaderState.Dead ? default : OpponentRules.Wave(me.Wave, outpost, barracks, Research.Knows(ResearchRules.Rifles, _team), Research.Knows(ResearchRules.Rockets, _team)).Times(WorldState.Setup.SizeOf(_team), Most - 10);

    /// <summary>Two sides at once share what the game can take.</summary>
    private static int Most => WorldState.Setup.Locals ? OpponentRules.MostSoldiers * 5 / 8 : OpponentRules.MostSoldiers;

    /// <summary>On its patch, or the flattest place around the middle of the base.</summary>
    private WorldTransform? PlaceFor(Session client, OpponentPlace home, Rival me, Wish wish, Design design)
    {
        var box = design.Bounds;
        double half = Math.Max(box.Max.X - box.Min.X, box.Max.Z - box.Min.Z) / 2, round = new Vector3D(box.Max.X - box.Min.X, 0, box.Max.Z - box.Min.Z).Length() / 2;
        var standing = client.GetEntitiesOfType<CubeGridComponent>().Select(GridScanner.Bounds).OfType<OrientedBoundingBoxD>().Where(b => (b.Center - home.At).Length() < Territory).ToList();
        Vector3D up = home.Up, side = (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)up), front = Vector3D.Cross(up, side);
        Vector3D middle = wish.Ore == null ? home.At : home.Patches.First(p => p.Name == wish.Ore).At;
        WorldTransform? best = null;
        double flattest = double.PositiveInfinity;
        foreach (double away in wish.Ore != null ? new[] { 0.0, 4 } : wish.Kind == OpponentRules.Outpost ? new[] { 0.0, 20, 40 } : new[] { 40.0, 60, 80, 100 })
        {
            for (int i = 0; i < (away == 0 ? 1 : 12); i++)
            {
                double angle = i * Math.PI / 6;
                Vector3D aim = middle + (side * Math.Cos(angle) + front * Math.Sin(angle)) * away;
                Vector3 there = RtsView.UpAt(aim);
                if (RtsView.NaturalGround(aim, there) is not { } foot)
                    continue;
                // Not on ore, and with a way between the buildings.
                if (wish.Ore == null && (home.Patches.Any(p => Steering.Along(p.At, foot, up).Length() < round + 14) || me.Spots.Any(s => Steering.Along(s.At, foot, up).Length() < s.Wide + round + 4)))
                    continue;
                var turn = SitePlanner.Upright(away < 10 ? (Vector3)front : (Vector3)(foot - home.At), there, 0); // looks outwards
                var heights = new List<double>(9);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        if (RtsView.NaturalGround(foot + (Vector3D)(turn * new Vector3((float)(x * half), 0, (float)(z * half))), there) is { } ground)
                            heights.Add(Vector3D.Dot(ground - foot, (Vector3D)there));
                if (heights.Count < 9)
                    continue;
                var (underside, steep) = SitePlanner.Stand(heights, 2 * half, true, RtsView.Rules.MaxSlopeDegrees);
                double rough = heights.Max() - heights.Min();
                if (steep || rough >= flattest)
                    continue;
                var place = new WorldTransform(SitePlanner.Origin(foot + (Vector3D)there * (underside - design.Under), turn, box), turn);
                var body = Construction.Box(design, place);
                if (standing.Any(s => body.Intersects(in s)) || Construction.Blocks(body) != null)
                    continue;
                (best, flattest) = (place, rough);
                if (rough < 1)
                    return best; // no need to look further
            }
            if (best != null && (wish.Ore != null || flattest < 2.5))
                break;
        }
        return best;
    }

    // ------------------------------------------------------------------ soldiers

    /// <summary>Metres from the middle of a patch to the origin of the station on it, which is one of its corners. Patches are much further from each other.</summary>
    private const double NearPatch = 45;

    private bool Fights(Person p) => p.Side == _team.Side && p.Obeys && p.Kind is Army.Militia or Army.Rifleman or Army.Rocketeer;

    private static readonly string[] Kinds = { Army.Militia, Army.Rifleman, Army.Rocketeer }; // as in a Troop

    private static Troop TroopOf(IEnumerable<Person> people)
    {
        var counts = people.GroupBy(p => p.Kind).ToDictionary(g => g.Key, g => g.Count());
        return new Troop(counts.GetValueOrDefault(Army.Militia), counts.GetValueOrDefault(Army.Rifleman), counts.GetValueOrDefault(Army.Rocketeer));
    }

    private Rival Train(OpponentPlace home, Rival me, List<Ship> ready, IReadOnlyList<Ship> all, double free)
    {
        if (free < 1 || Army.People.Count(p => Fights(p) && Belongs(p, home)) >= Most)
            return me;
        var barracks = ready.Where(s => OpponentRules.Is(s.Category.Title, OpponentRules.Barracks)).ToList();
        var outpost = ready.Find(s => OpponentRules.Is(s.Category.Title, OpponentRules.Outpost));
        // Only as many as the next attack takes besides those still out there, and a few guards.
        if (OpponentRules.Lacks(OpponentRules.Rest(WaveOf(me, outpost != null, barracks.Count > 0), TroopOf(Fighting(Army.People.Where(Fights), all))), TroopOf(Army.People.Where(p => Fights(p) && Belongs(p, home) && !Sent.Contains(p.Id))), outpost != null) is not { } lacks)
            return me;
        string kind = Kinds[lacks];
        var from = lacks == 0 ? outpost : barracks.Count > 0 ? barracks[me.Trained % barracks.Count] : null;
        if (from == null || Army.InTraining(kind, _team).Count > 0)
            return me;
        var (at, up, way) = Beside(home, me, from, me.Trained);
        Army.Train(kind, Army.KindOf(kind).Seconds(RtsView.Rules), new WorldTransform(at, Quaternion.CreateFromForwardUp(way, up)), _team, from.At);
        return me with { Trained = me.Trained + 1, People = me.People - 1 };
    }

    /// <summary>Where somebody comes out of a building, in rows of eight.</summary>
    private static (Vector3D At, Vector3 Up, Vector3 Way) Beside(OpponentPlace home, Rival me, Ship from, int number)
    {
        double wide = me.Spots.Where(s => Cable.Near(s.At, from.At)).Select(s => s.Wide).DefaultIfEmpty(15).Max();
        Vector3 up = RtsView.UpAt(from.At);
        Vector3D way = Vector3D.Normalize(Steering.Along(home.At, from.At, (Vector3D)up) + (Vector3D)Vector3.CalculatePerpendicularVector(up) * 0.01), aside = Vector3D.Cross(way, (Vector3D)up);
        Vector3D at = from.At + way * (wide + 3) + aside * ((number % 8 - 3.5) * 1.8);
        at = (RtsView.NaturalGround(at, up) ?? at) + (Vector3D)up * 0.3;
        return (at, up, (Vector3)way);
    }

    /// <summary>Its own, not those the player put somewhere else for the renegades.</summary>
    private bool Belongs(Person p, OpponentPlace home) => Sent.Contains(p.Id) || (p.At - home.At).Length() < Territory;

    private Rival Command(OpponentPlace home, Rival me, IReadOnlyList<Ship> all, bool outpost, bool barracks)
    {
        if (DebugMenu.Renegades && _team == Team.Enemy)
            return me; // the player commands them now
        // Those who were on their way when the world was saved go on.
        foreach (var one in Lost.Count == 0 ? Array.Empty<Person>() : Army.People.Where(p => Fights(p) && !Belongs(p, home)).ToArray())
        {
            int i = Lost.FindIndex(l => (l - one.At).Length() < 150);
            if (i < 0)
                continue;
            Lost.RemoveAt(i);
            Sent.Add(one.Id);
        }
        var soldiers = Army.People.Where(p => Fights(p) && Belongs(p, home)).ToList();
        Sent.IntersectWith(soldiers.Select(s => s.Id));
        me = me with
        {
            Coming = _flights.Select(f => new Coming(Math.Max(0, f.Lands - RtsView.Now), f.At, f.Who, f.Crafts)).ToArray(), Landed = _landed.ToArray(), Transports = _transports.Select(t => t.At).ToArray(),
            Away = soldiers.Where(s => Sent.Contains(s.Id)).Select(s => s.At).Concat(Lost).ToArray(),
        };
        // The locals only want what the player has; the main enemy goes for both, but not for every camp of the renegades.
        var localsAt = _session is { } world ? OreWorld.OpponentOf(world, Team.Locals)?.At : null;
        var targets = all.Where(s => Foe(s.Side) && !s.Moves && !s.Category.Line && s.Category.Group != "Wreck" && (!Flies ? s.Side == Side.Yours : (s.At - home.At).Length() > Territory && (s.Side != Side.Locals || localsAt is { } there && (s.At - there).Length() < Territory))).ToList();
        foreach (var craft in all)
            if (craft.Side == _team.Side && craft is { Moves: true, Armed: true, Order.Kind: OrderKind.Stop } && _landed.Exists(l => (l - craft.At).Length() < 1500) && !_transports.Exists(t => (t.At - craft.At).Length() < 40)
                && targets.MinBy(t => (t.At - craft.At).LengthSquared()) is { } prey && (RtsView.Now > _holdUntil || soldiers.Any(s => Sent.Contains(s.Id) && (s.At - prey.At).Length() < 700)))
                Fleet.Give(craft.Id, new Order(OrderKind.Attack, prey.At));
        // Those who got where they were sent go for the next building.
        foreach (var one in soldiers)
            if (Sent.Contains(one.Id) && one.Order.Kind == OrderKind.Stop && one.Doing == "Waiting for orders" && targets.MinBy(t => (t.At - one.At).LengthSquared()) is { } next)
                // Pistols do nothing to a building: they look for people, else they go round it.
                Army.Give(one.Id, one.Kind == Army.Militia ? new Order(OrderKind.AttackMove, Ground(Army.People.Where(p => Foe(p.Side) && (p.At - one.At).Length() < 400).MinBy(p => (p.At - one.At).LengthSquared())?.At ?? next.At, one.Id + ++_rounds))
                    : (next.At - one.At).Length() < 120 ? new Order(OrderKind.Attack, next.At) : new Order(OrderKind.AttackMove, Ground(next.At, one.Id)));
        var idle = soldiers.Where(s => !Sent.Contains(s.Id) && s.Order.Kind == OrderKind.Stop).ToList();
        if (Army.People.Where(p => Foe(p.Side) && (p.At - home.At).Length() < 400).MinBy(p => (p.At - home.At).LengthSquared()) is { } intruder)
        {
            foreach (var one in idle)
                if ((one.At - intruder.At).Length() > 60)
                    Army.Give(one.Id, new Order(OrderKind.AttackMove, Ground(intruder.At, one.Id)));
            return me; // nobody leaves now
        }
        var wave = WaveOf(me, outpost, barracks);
        // Those who are left of earlier attacks count, so only the rest comes from home. They stay where they fight.
        var away = Fighting(soldiers, all);
        var rest = OpponentRules.Rest(wave, TroopOf(away));
        // With as many as it may have it can't wait for more.
        bool full = soldiers.Count >= Most;
        if (me.Wait > 0 || wave.Count == 0 || targets.Count == 0 || !full && OpponentRules.Lacks(rest, TroopOf(idle), outpost: false) != null)
            return me;
        // The others stay and guard the base.
        idle = Kinds.Zip(new[] { rest.Militia, rest.Rifles, rest.Rockets }).SelectMany(k => idle.Where(s => s.Kind == k.First).Take(k.Second)).ToList();
        if (idle.Count + away.Count < Math.Min(3, wave.Count))
            return me;
        // One attack in four of the main enemy is for the locals.
        if (Flies && targets.Where(t => t.Side == Side.Locals).ToList() is { Count: > 0 } others && others.Count < targets.Count)
            targets = me.Wave % 4 == 3 ? others : targets.Except(others).ToList();
        var target = targets[OpponentRules.Target(targets.Select(t => (t.Category.Title, (t.At - home.At).Length())).ToList(), _lastKind, Random.Shared.NextDouble())];
        _lastKind = target.Category.Title;
        bool ours = target.Side == Side.Yours;
        string left = away.Count > 0 ? $", {away.Count} are still there from before" : "";
        if (Flies)
        {
            var crafts = Crafts(me.Wave);
            Army.Leave(idle.Select(p => p.Id));
            _flights.Add(new Flight(RtsView.Now + SecondsOfFlight, target.At, TroopOf(idle), crafts.Select(c => c.Key).ToArray()));
            // Where they land, and how many, is only told on demand.
            if (ours && idle.Count > 0 && DebugMenu.TellsAttacks)
                BuildTool.Say($"{SideText.Commander(_team)} attacks: {Text(TroopOf(idle))}{(crafts.Count > 0 ? $" and {crafts.Count} spacecraft" : "")} land {RtsView.Rules.LandingMetres / 1000:0.#} km from \"{target.Name}\" in {SecondsOfFlight / 60:0} minutes{left}.", 12);
        }
        else
        {
            for (int i = 0; i < idle.Count; i++)
            {
                Army.Give(idle[i].Id, new Order(OrderKind.AttackMove, Ground(target.At, i)));
                Sent.Add(idle[i].Id);
            }
            if (ours && idle.Count > 0 && DebugMenu.TellsAttacks)
                BuildTool.Say($"{Name} {Verb("attacks", "attack")}: {Text(TroopOf(idle))} are on their way to \"{target.Name}\"{left}.", 10);
        }
        if (ours && idle.Count > 0)
        {
            Messages.Show($"{SideText.Commander(_team)} ({(_team == Team.Locals ? "yellow" : SideText.NameOf(_team).ToLowerInvariant())})", Taunts.Of(_team, me.Told));
            me = me with { Told = me.Told + 1 };
        }
        Log.Write($"{Name}: attack {me.Wave + 1} with {(idle.Count > 0 ? Text(TroopOf(idle)) : "nobody new")}, {away.Count} still fighting from earlier ones, on \"{target.Name}\".");
        return me with { Coming = _flights.Select(f => new Coming(Math.Max(0, f.Lands - RtsView.Now), f.At, f.Who, f.Crafts)).ToArray(), Wave = me.Wave + 1, Wait = (Flies ? RtsView.Rules.FarMinutesBetween : RtsView.Rules.OpponentMinutesBetween) * 60 * WorldState.Setup.PauseOf(_team) };
    }

    /// <summary>From the fourth attack on spacecraft come with the soldiers, up to three. They are not paid for: its smelter has enough to do.</summary>
    private static IReadOnlyList<Design> Crafts(int wave)
    {
        var known = Designs.All.Where(d => d is { AsBuilding: false, IsTool: false, Odd: false, Category.Complete: true } && GridRules.HasTurrets(d.Blocks) && d.Category.Group is "Spacecraft" && d.Category.Title.Contains("attack", StringComparison.OrdinalIgnoreCase)
            && d.MassKg < 260_000).OrderBy(d => d.MassKg).ToList();
        int most = Math.Clamp((wave - 1) / 2, 0, 3);
        if (known.Where(d => !IsTransport(d)).ToList() is { Count: > 0 } fighters)
            known = fighters;
        // The bigger ones only later.
        return known.Count == 0 ? Array.Empty<Design>() : Enumerable.Range(0, most).Select(_ => known[Random.Shared.Next(Math.Min(known.Count, 1 + wave))]).ToArray();
    }

    private static bool IsTransport(Design d) => IsTransport(d.Category);

    private static bool IsTransport(Classification c) => c.Title.Contains("transport", StringComparison.OrdinalIgnoreCase);

    /// <summary>What soldiers come in: a dropship if there is one, else the lightest spacecraft for people or goods.</summary>
    private static Design? Transport() => Designs.All.Where(d => d is { AsBuilding: false, IsTool: false, Odd: false, Category: { Complete: true, Group: "Spacecraft" } } && IsTransport(d) && d.MassKg < 260_000)
        .OrderBy(d => d.Name.Contains("Dropship", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(d => d.MassKg).FirstOrDefault();

    /// <summary>Transports leave when nobody of the others is near.</summary>
    private void Depart()
    {
        foreach (var transport in _transports.Where(t => RtsView.Now > t.Leaves).ToArray())
        {
            if (Army.People.Any(p => Foe(p.Side) && (p.At - transport.At).Length() < 800) || (RtsView.Focus - transport.At).Length() < 800)
                continue;
            // Asked for again until it is gone: it stays while the player is near or sits in it.
            if (Fleet.Ships.Where(s => s.Moves && s.Side == _team.Side && IsTransport(s.Category)).MinBy(s => (s.At - transport.At).LengthSquared()) is { } craft && (craft.At - transport.At).Length() < 25)
                Removal.Leave(craft.Name, craft.At);
            else
                _transports.Remove(transport);
        }
        if (_transports.Count == 0 && _flights.All(f => f.Place == null) && RtsView.Now > _groundUntil)
            AreaLoader.RequestLanding(null);
    }

    private double _groundUntil;

    /// <summary>Those whose flight is over come down on a free piece of ground near their target.</summary>
    private void Land(Session client)
    {
        if (!Flies)
            return;
        // The ground there is loaded first.
        foreach (var soon in _flights.Where(f => f.Place == null && RtsView.Now >= f.Lands - SecondsToPrepare))
            if ((soon.Place = LandingOf(client, soon.At)) is { } ground)
                AreaLoader.RequestLanding(ground);
        foreach (var flight in _flights.Where(f => RtsView.Now >= f.Lands).ToArray())
        {
            _flights.Remove(flight);
            var target = Fleet.Ships.Where(s => !s.Moves).MinBy(s => (s.At - flight.At).LengthSquared());
            string goal = target?.Name ?? "its target";
            var crafts = flight.Crafts.Select(k => Designs.All.FirstOrDefault(d => d.Key == k)).OfType<Design>().ToArray();
            if ((flight.Place ?? LandingOf(client, flight.At)) is not { } place)
            {
                Log.Write($"{Name}: no place to land.");
                continue;
            }
            Vector3 up = RtsView.UpAt(place);
            Vector3 way = Vector3.Normalize((Vector3)Steering.Along(place, flight.At, (Vector3D)up));
            int number = 0;
            foreach (var (kind, count) in Kinds.Zip(new[] { flight.Who.Militia, flight.Who.Rifles, flight.Who.Rockets }))
                for (int i = 0; i < count; i++)
                {
                    Vector3D at = Steering.Around(place, (Vector3D)up, number++, 2.5);
                    at = (RtsView.NaturalGround(at, up) ?? at) + (Vector3D)up * 0.3;
                    Army.Train(kind, 0, new WorldTransform(at, Quaternion.CreateFromForwardUp(way, up)), _team, at);
                    Lost.Add(at); // the same as those of a loaded world: found there and sent on
                }
            var side_ = (Vector3D)Vector3.Cross(up, way);
            if (number > 0 && Transport() is { } transport)
                for (int i = 0; i < Math.Clamp((number + 15) / 16, 1, 3); i++)
                {
                    // Behind the soldiers, side by side, on their feet.
                    var turn = Quaternion.CreateFromForwardUp(way, up);
                    Vector3D foot = place - (Vector3D)way * 45 + side_ * ((i % 2 == 0 ? 1 : -1) * 45 * ((i + 1) / 2));
                    foot = (RtsView.NaturalGround(foot, up) ?? foot) + (Vector3D)up * 0.7; // its underside
                    var tip = SitePlanner.Tips[BuildTool.TipFor(transport)];
                    var at = new WorldTransform(SitePlanner.Origin(foot, turn, SitePlanner.Tipped(transport.Bounds, tip)), turn * tip);
                    _transports.Add((at.Position, RtsView.Now + SecondsOnGround));
                    _ = SetDown(client, transport, at);
                }
            _groundUntil = RtsView.Now + SecondsOnGround;
            _holdUntil = RtsView.Now + SecondsAhead;
            for (int i = 0; i < crafts.Length; i++)
            {
                Vector3D side = (Vector3D)Vector3.Cross(up, way);
                Vector3D at = place + side * ((i % 2 == 0 ? 1 : -1) * (60 + 60 * (i / 2))) + (Vector3D)up * 60;
                _landed.Add(at);
                _ = SetDown(client, crafts[i], new WorldTransform(at, Quaternion.CreateFromForwardUp(way, up)));
            }
            if (target?.Side == Side.Yours && DebugMenu.TellsAttacks)
                BuildTool.Say($"{Name} has landed {(place - flight.At).Length() / 1000:0.#} km from \"{goal}\"!", 8);
            Log.Write($"{Name}: {number} soldiers and {crafts.Length} spacecraft landed {(place - flight.At).Length():0} m from \"{goal}\".");
        }
    }

    private async Task SetDown(Session client, Design design, WorldTransform at)
    {
        try
        {
            if (await Task.Run(design.Load) is { } bundle)
                await BuildTool.PlaceAsync(client, bundle, design, at, byPlayer: false, hostile: _team);
        }
        catch (Exception ex) { Log.Write($"{Name}: \"{design.Name}\" was not set down: {ex.Message}"); }
    }

    /// <summary>Dry and level ground some way off, and a way from there that keeps clear of the third side.</summary>
    private Vector3D? LandingOf(Session client, Vector3D target)
    {
        Vector3 up = RtsView.UpAt(target);
        Vector3D above = (Vector3D)up, side = (Vector3D)Vector3.CalculatePerpendicularVector(up), front = Vector3D.Cross(above, side);
        var buildings = Fleet.Ships.Where(s => !s.Moves && !s.Category.Line && Foe(s.Side)).Select(s => (s.At, s.Side)).ToList();
        var whose = buildings.Count == 0 ? Side.Yours : buildings.MinBy(b => (b.At - target).LengthSquared()).Side;
        // Where the third side lives, also when nothing of it is loaded now.
        Vector3D? third = whose == Side.Locals ? buildings.Where(b => b.Side == Side.Yours).Select(b => (Vector3D?)b.At).FirstOrDefault() : OreWorld.OpponentOf(client, Team.Locals)?.At;
        Vector3D? away = third is { } them && Steering.Along(target, them, above) is var towards && towards.Length() > 1 ? Vector3D.Normalize(towards) : null;
        double turn = Random.Shared.NextDouble() * 2 * Math.PI, best = double.MaxValue;
        Vector3D? found = null;
        for (int i = 0; i < 24; i++)
        {
            double angle = turn + i * Math.PI / 12;
            Vector3D heading = side * Math.Cos(angle) + front * Math.Sin(angle), aim = target + heading * RtsView.Rules.LandingMetres;
            Vector3 there = RtsView.UpAt(aim);
            if (RtsView.NaturalGround(aim, there) is not { } ground || OreWorld.UnderWater(ground))
                continue;
            var heights = new[] { side * 25, side * -25, front * 25, front * -25 }.Select(o => RtsView.NaturalGround(ground + o, there) is { } g ? Vector3D.Dot(g - ground, (Vector3D)there) : 50).Append(0).ToList();
            // The half that looks at the third side is only for when there is nothing else.
            double bad = heights.Max() - heights.Min() + (away is { } a ? 60 * Math.Max(0, Vector3D.Dot(heading, a) + 0.3) : 0);
            // Nobody may stand where they land, and no other side on their way.
            foreach (var (at, owner) in buildings)
            {
                double along = Math.Clamp(Vector3D.Dot(at - target, heading), 0, RtsView.Rules.LandingMetres), off = Steering.Along(target + heading * along, at, above).Length();
                if ((at - ground).Length() < 600 || owner != whose && off < 500)
                    bad += 30;
            }
            if (bad < best)
                (best, found) = (bad, ground);
        }
        return found;
    }

    /// <summary>So close to a building of the player a soldier who was sent counts as fighting there, metres.</summary>
    private const double AtWork = 400;

    /// <summary>Those of earlier attacks who are still at it. Others got lost on the way.</summary>
    private List<Person> Fighting(IEnumerable<Person> soldiers, IReadOnlyList<Ship> all) =>
        soldiers.Where(s => Sent.Contains(s.Id) && all.Any(t => Foe(t.Side) && !t.Moves && !t.Category.Line && (t.At - s.At).Length() < AtWork)).ToList();

    private static string Text(Troop troop) => string.Join(", ", new[] { (troop.Militia, "militia"), (troop.Rifles, "with rifles"), (troop.Rockets, "with rockets") }.Where(k => k.Item1 > 0).Select(k => $"{k.Item1} {k.Item2}"));

    /// <summary>A place of their own near something, on the ground.</summary>
    private static Vector3D Ground(Vector3D at, int number)
    {
        Vector3 up = RtsView.UpAt(at);
        Vector3D place = Steering.Around(at, (Vector3D)up, 20 + number % 40, 4); // beside a building, not in it
        return RtsView.NaturalGround(place, up) ?? place;
    }

    private void Tell(string what)
    {
        if (what != _told)
            Log.Write($"{Name}: {_told = what}");
    }
}

/// <summary>Computers on the player's side have no base of their own: now and then each sends a few soldiers to the first population centre.</summary>
internal static class Allies
{
    private static Session? _session;
    private static double _next;
    private static int _sent;

    public static void Step(Session client)
    {
        double pause = RtsView.Rules.OpponentMinutesBetween * 80;
        if (!ReferenceEquals(client, _session))
            (_session, _next) = (client, RtsView.Now + pause);
        int allies = WorldState.Setup.Allies;
        if (allies == 0 || RtsView.Now < _next || !FactoryWorld.LoadingOurs)
            return;
        _next = RtsView.Now + pause;
        // They live in the player's population, so no more come than fit.
        int count = DebugMenu.UnlockAll ? 3 * allies : (int)Math.Min(3 * allies, Economy.Now.Free);
        if (count <= 0 || Fleet.Ships.FirstOrDefault(s => s is { Side: Side.Yours, Moves: false, Category: { Complete: true, Group: DesignGroups.Population } }) is not { } home)
            return;
        Vector3 up = RtsView.UpAt(home.At);
        for (int i = 0; i < count; i++)
        {
            Vector3D at = Steering.Around(home.At, (Vector3D)up, 20 + _sent++ % 20, 4);
            at = (RtsView.NaturalGround(at, up) ?? at) + (Vector3D)up * 0.3;
            Army.Train(i % 3 == 2 ? Army.Rocketeer : Army.Rifleman, 0, new WorldTransform(at, Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector(up), up)), Team.Yours, home.At);
        }
        if (!DebugMenu.UnlockAll)
            CentreLife.Call(count);
        BuildTool.Say($"{count} soldiers from your allies have arrived at \"{home.Name}\".", 8);
    }
}
