using System.IO;
using System.Text.Json;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>A population centre as it was after the last step. Never changed, only replaced.</summary>
/// <param name="Supplied">0 to 1 for every one of PopulationRules.Resources.</param>
/// <param name="Running">Its building is complete. <paramref name="Gone"/>: there is none right now.</param>
/// <param name="Built">The stage its building is made for; the centre itself can be ahead of it.</param>
internal sealed record Centre(Vector3D At, int Stage, double Development, double[] Supplied, int Built, bool Running, bool Gone = false)
{
    /// <summary>Who lives there, also those at work, but not soldiers. Below 0: not known yet.</summary>
    public double People { get; init; } = -1;
}

/// <summary>The deposits a station works on. It has dug its way into them, so they can't be found straight below it any more.</summary>
internal sealed record Mine(Vector3D At, IReadOnlyList<(string Name, Vector3D Center, double Reach)> Digs);

/// <summary>
/// What the mode remembers about a world beside the game's own save: cables and population centres. One file
/// per world, found by the id the game gives a saved world.
/// </summary>
internal static class WorldState
{
    private sealed class Saved
    {
        public List<double[]> Cables { get; set; } = new();
        public List<SavedCentre> Centres { get; set; } = new();
        public List<SavedMine> Mines { get; set; } = new();
        public List<SavedSite> Sites { get; set; } = new();
        public List<SavedRally> Rallies { get; set; } = new();
        public List<SavedWork> Works { get; set; } = new();
        public List<SavedStock> Stocks { get; set; } = new();
        public List<SavedLoss> Losses { get; set; } = new();
        /// <summary>Of older saves, with one opponent.</summary>
        public SavedRival? Rival { get; set; }
        public List<SavedRival> Rivals { get; set; } = new();
        public Setup? Setup { get; set; }
        public double[]? Wreck { get; set; }
        public List<SavedStudies> Studies { get; set; } = new();
    }

    /// <summary>What a side has researched, in notes, and what it works on.</summary>
    private sealed class SavedStudies
    {
        public bool Hostile { get; set; }
        /// <summary>The number of the side; older saves only have Hostile.</summary>
        public int Side { get; set; }
        public string? Topic { get; set; }
        public Dictionary<string, double> Notes { get; set; } = new();
    }

    /// <summary>What was shot off a building.</summary>
    private sealed class SavedLoss
    {
        public double[] At { get; set; } = new double[3];
        public string Name { get; set; } = "";
        public List<SavedBlock> Blocks { get; set; } = new();
    }

    private sealed class SavedBlock
    {
        public Guid Kind { get; set; }
        /// <summary>Position and how it is turned, seen from the building.</summary>
        public float[] Place { get; set; } = new float[7];
        public float[]? Paint { get; set; }
        public bool Free { get; set; }
    }

    private sealed class SavedRival
    {
        public int Side { get; set; }
        public LeaderState Leader { get; set; }
        public double People { get; set; } = -1;
        public int Wave { get; set; }
        /// <summary>Messages it has sent.</summary>
        public int Told { get; set; }
        public double Wait { get; set; }
        public int Trained { get; set; }
        public bool Beaten { get; set; }
        /// <summary>Where its buildings went and how wide they are.</summary>
        public List<double[]> Spots { get; set; } = new();
        /// <summary>Where the soldiers are that it sent out.</summary>
        public List<double[]> Away { get; set; } = new();
        /// <summary>Those in the air, and where crafts of earlier attacks came down.</summary>
        public List<SavedFlight> Coming { get; set; } = new();
        public List<double[]> Landed { get; set; } = new();
        public List<double[]> Transports { get; set; } = new();
    }

    private sealed class SavedFlight
    {
        public double Left { get; set; }
        public double[] At { get; set; } = Array.Empty<double>();
        /// <summary>Militia, rifles, rockets.</summary>
        public int[] Who { get; set; } = Array.Empty<int>();
        public List<string> Crafts { get; set; } = new();
    }

    /// <summary>What a side has beside its containers, by item.</summary>
    private sealed class SavedStock
    {
        public bool Hostile { get; set; }
        /// <summary>The number of the side; older saves only have Hostile.</summary>
        public int Side { get; set; }
        public Dictionary<Guid, int> Items { get; set; } = new();
    }

    /// <summary>Where a building sends who it trains and what it builds.</summary>
    private sealed class SavedRally
    {
        public double[] At { get; set; } = new double[3];
        public double[] To { get; set; } = new double[3];
    }

    private sealed class SavedWork
    {
        public double[] At { get; set; } = new double[3];
        public Guid Recipe { get; set; }
        public int Left { get; set; }
    }

    private sealed class SavedSite
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Position and how it is turned.</summary>
        public double[] Place { get; set; } = new double[7];
        /// <summary>The ground below it and how wide it is.</summary>
        public double[] At { get; set; } = new double[4];
        public double Need { get; set; }
        public double Done { get; set; }
        public bool Hostile { get; set; }
        /// <summary>The number of the side; older saves only have Hostile.</summary>
        public int Side { get; set; }
        public bool Centre { get; set; }
        public int Workers { get; set; }
        public Dictionary<Guid, int> Paid { get; set; } = new();
    }

    private sealed class SavedMine
    {
        public double[] At { get; set; } = new double[3];
        public string Name { get; set; } = "";
        /// <summary>Middle and reach.</summary>
        public double[] Where { get; set; } = new double[4];
    }

    private sealed class SavedCentre
    {
        public double[] At { get; set; } = new double[3];
        public int Stage { get; set; }
        public double Development { get; set; }
        public double People { get; set; } = -1;
        public int Off { get; set; }
    }

    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "CombatEngineers", "worlds");
    private static readonly object Gate = new();
    private static Cable[] _cables = Array.Empty<Cable>();   // replaced as a whole, under Gate
    private static Centre[] _centres = Array.Empty<Centre>(); // likewise
    private static (Vector3D At, int What)[] _off = Array.Empty<(Vector3D, int)>(); // likewise; what the player switched off in centres
    private static Mine[] _mines = Array.Empty<Mine>();      // likewise
    private static Site[] _sites = Array.Empty<Site>();      // likewise
    private static (Vector3D At, Vector3D To)[] _rallies = Array.Empty<(Vector3D, Vector3D)>();                    // likewise
    private static (Vector3D At, IReadOnlyList<MakeOrder> Orders)[] _works = Array.Empty<(Vector3D, IReadOnlyList<MakeOrder>)>(); // likewise
    private static readonly IReadOnlyDictionary<Guid, int>?[] Stocks = new IReadOnlyDictionary<Guid, int>?[Team.Count];     // ours and theirs; each replaced as a whole, under Gate
    private static (Vector3D At, string Name, IReadOnlyList<LostBlock> Blocks)[] _losses = Array.Empty<(Vector3D, string, IReadOnlyList<LostBlock>)>(); // likewise
    private static Vector3D[]? _wreck;                                       // likewise
    private static readonly Studies[] Known = { Studies.None, Studies.None, Studies.None };                                      // likewise
    private static readonly Rival?[] Rivals = new Rival?[Team.Count]; // each replaced as a whole, under Gate
    private static Setup _setup = Setup.Usual;                // likewise
    private static volatile Session? _server;                // set on the server thread
    private static Guid _file;                               // server thread
    private static volatile bool _changed;

    public static Cable[] Cables => Volatile.Read(ref _cables);
    public static Centre[] Centres => Volatile.Read(ref _centres);

    /// <summary>Any thread. Buildings that do not stand yet.</summary>
    public static Site[] Sites => Volatile.Read(ref _sites);

    /// <summary>Any thread. Whether what is remembered here is about this world.</summary>
    public static bool Knows(Session server) => ReferenceEquals(server, _server);

    /// <summary>Any thread.</summary>
    /// <param name="write">Also into the file, soon.</param>
    public static void ChangeSites(Func<Site[], Site[]> change, bool write)
    {
        lock (Gate)
            Volatile.Write(ref _sites, change(_sites));
        _changed |= write;
    }

    /// <summary>Any thread. A side the computer plays, or null when it has not begun yet.</summary>
    public static Rival? RivalOf(Team team) => Volatile.Read(ref Rivals[team.Index]);

    /// <summary>Client. Written now and then, and at once when it did something.</summary>
    /// <summary>Any thread. Something else that is saved with it has changed.</summary>
    public static void Touch() => _changed = true;

    public static void SetRival(Team team, Rival rival)
    {
        lock (Gate)
        {
            var was = Rivals[team.Index];
            Volatile.Write(ref Rivals[team.Index], rival);
            _changed |= was == null || (was.Wave, was.Trained, was.Beaten, was.Leader, was.Spots.Count) != (rival.Wave, rival.Trained, rival.Beaten, rival.Leader, rival.Spots.Count)
                || was.Away.Count != rival.Away.Count || was.Coming.Count != rival.Coming.Count || was.Landed.Count != rival.Landed.Count || was.Transports.Count != rival.Transports.Count || Math.Floor(was.People) != Math.Floor(rival.People) || Math.Floor(was.Wait / 30) != Math.Floor(rival.Wait / 30);
        }
    }

    /// <summary>Any thread. What was chosen before the world was started.</summary>
    public static Setup Setup => Volatile.Read(ref _setup);

    public static void SetSetup(Setup setup)
    {
        lock (Gate)
            Volatile.Write(ref _setup, setup);
        SideText.PlayerRed = setup.Red;
        _changed = true;
    }

    /// <summary>Any thread. Where the blue ship lies, or null in worlds without it.</summary>
    public static Vector3D? Wreck => Volatile.Read(ref _wreck) is { } at ? at[0] : null;

    public static void SetWreck(Vector3D at)
    {
        lock (Gate)
            Volatile.Write(ref _wreck, new[] { at });
        _changed = true;
    }

    /// <summary>Any thread.</summary>
    public static Studies StudiesOf(Team hostile) => Volatile.Read(ref Known[hostile.Index]);

    /// <summary>Any thread.</summary>
    public static void ChangeStudies(Team hostile, Func<Studies, Studies> change)
    {
        lock (Gate)
            Volatile.Write(ref Known[hostile.Index], change(Known[hostile.Index]));
        _changed = true;
    }

    /// <summary>Any thread. What a side has to build with beside its containers; null when it was not given anything yet.</summary>
    public static IReadOnlyDictionary<Guid, int>? StockOf(Team hostile) => Volatile.Read(ref Stocks[hostile.Index]);

    /// <summary>Any thread.</summary>
    public static void ChangeStock(Team hostile, Func<IReadOnlyDictionary<Guid, int>, IReadOnlyDictionary<Guid, int>> change)
    {
        lock (Gate)
            Volatile.Write(ref Stocks[hostile.Index], change(Stocks[hostile.Index] ?? Costs.Nothing));
        _changed = true;
    }

    /// <summary>Any thread. Where the building at a place sends new units, or null.</summary>
    public static Vector3D? RallyAt(Vector3D at)
    {
        foreach (var rally in Volatile.Read(ref _rallies))
            if (Cable.Near(rally.At, at))
                return rally.To;
        return null;
    }

    /// <summary>Any thread. Null: they stay next to it.</summary>
    public static void SetRally(Vector3D at, Vector3D? to)
    {
        lock (Gate)
        {
            var others = _rallies.Where(r => !Cable.Near(r.At, at));
            Volatile.Write(ref _rallies, (to is { } there ? others.Append((at, there)) : others).ToArray());
        }
        _changed = true;
    }

    /// <summary>Any thread. What the building at a place still has to make.</summary>
    public static IReadOnlyList<MakeOrder> WorksAt(Vector3D at)
    {
        foreach (var work in Volatile.Read(ref _works))
            if (Cable.Near(work.At, at))
                return work.Orders;
        return Array.Empty<MakeOrder>();
    }

    /// <summary>Any thread.</summary>
    public static void ChangeWorks(Vector3D at, Func<IReadOnlyList<MakeOrder>, IReadOnlyList<MakeOrder>> change)
    {
        lock (Gate)
        {
            var orders = change(WorksAt(at));
            var others = _works.Where(w => !Cable.Near(w.At, at));
            Volatile.Write(ref _works, (orders.Count > 0 ? others.Append((at, orders)) : others).ToArray());
        }
        _changed = true;
    }

    /// <summary>Server thread. What the building with this name that stood here had lost, or null.</summary>
    public static IReadOnlyList<LostBlock>? LossAt(Vector3D at, string name) => Array.Find(Volatile.Read(ref _losses), l => l.Name == name && Cable.Near(l.At, at)).Blocks;

    /// <summary>Server thread. With no blocks it is forgotten.</summary>
    public static void SetLoss(Vector3D at, string name, IReadOnlyList<LostBlock> blocks)
    {
        lock (Gate)
        {
            var others = _losses.Where(l => !Cable.Near(l.At, at));
            // Those of buildings that are gone altogether stay in the list, but not for ever.
            Volatile.Write(ref _losses, (blocks.Count == 0 ? others : others.Append((at, name, blocks))).TakeLast(MostLosses).ToArray());
        }
        _changed = true;
    }

    private const int MostLosses = 100;

    /// <summary>Server thread. A building was replaced by one that has its origin somewhere else.</summary>
    public static void Moved(Vector3D from, Vector3D to)
    {
        lock (Gate)
        {
            Volatile.Write(ref _rallies, _rallies.Select(r => Cable.Near(r.At, from) ? (to, r.To) : r).ToArray());
            Volatile.Write(ref _off, _off.Select(o => Cable.Near(o.At, from) ? (to, o.What) : o).ToArray());
            Volatile.Write(ref _works, _works.Select(w => Cable.Near(w.At, from) ? (to, w.Orders) : w).ToArray());
        }
        _changed = true;
    }

    /// <summary>Server thread. What a station here worked on.</summary>
    public static Mine? MineAt(Vector3D at) => Array.Find(Volatile.Read(ref _mines), m => Cable.Near(m.At, at));

    /// <summary>Server thread. With no digs it is forgotten.</summary>
    public static void Set(Mine mine)
    {
        lock (Gate)
        {
            var others = _mines.Where(m => !Cable.Near(m.At, mine.At));
            Volatile.Write(ref _mines, (mine.Digs.Count == 0 ? others : others.Append(mine)).ToArray());
        }
        _changed = true;
    }

    /// <summary>Any thread. The change is worked out from the newest list and written soon.</summary>
    public static void Change(Func<Cable[], Cable[]> change)
    {
        lock (Gate)
            Volatile.Write(ref _cables, change(_cables));
        _changed = true;
    }

    /// <summary>Server thread.</summary>
    public static void Set(Centre[] centres, bool write)
    {
        lock (Gate)
            Volatile.Write(ref _centres, centres);
        _changed |= write;
    }

    /// <summary>Any thread. What a centre here is not to take, one bit for each resource.</summary>
    public static int OffAt(Vector3D at) => Array.Find(Volatile.Read(ref _off), o => Cable.Near(o.At, at)).What;

    /// <summary>Any thread. The centre here takes this resource, or no longer.</summary>
    public static void Switch(Vector3D at, int resource)
    {
        lock (Gate)
        {
            int what = OffAt(at) ^ 1 << resource;
            var others = _off.Where(o => !Cable.Near(o.At, at));
            Volatile.Write(ref _off, (what == 0 ? others : others.Append((at, what))).ToArray());
        }
        _changed = true;
    }

    public static Centre? CentreAt(Vector3D at) => Array.Find(Centres, c => Cable.Near(c.At, at));

    /// <summary>Server thread, now and then. Reads the file of a world that was just loaded and writes what is new.</summary>
    /// <returns>True when another world was opened.</returns>
    public static bool Step(Session server)
    {
        Guid id = server.TryGet<GameSaveInfoSessionComponent>()?.PersistentID ?? Guid.Empty;
        bool opened = !ReferenceEquals(server, _server);
        if (opened)
        {
            _file = id;
            _changed = false;
            Read(id);
            _server = server;
        }
        else if (id != _file)
        {
            // Saved for the first time, or under another name: that save gets its own file. If there is one
            // already and nothing here yet, the game only told the id late.
            _file = id;
            if (Cables.Length + Centres.Length + _mines.Length + Sites.Length + _rallies.Length + _works.Length == 0 && File.Exists(PathOf(id)))
                Read(id);
            else
                _changed = true;
        }
        if (_changed && id != Guid.Empty)
        {
            _changed = false;
            Write(id);
        }
        return opened;
    }

    private static Team SideOf(int side, bool hostile) => side > 0 && side < Team.Count ? new Team(side) : hostile;

    private static string PathOf(Guid id) => Path.Combine(Folder, $"{id:N}.json");

    private static void Read(Guid id)
    {
        var saved = new Saved();
        try
        {
            if (id != Guid.Empty && File.Exists(PathOf(id)))
                saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(PathOf(id))) ?? saved;
        }
        catch (Exception ex)
        {
            Log.Write($"Cables and centres of this world not read: {ex.Message}");
            // It is written anew soon; what was in it may still be of use.
            try { File.Copy(PathOf(id), PathOf(id) + ".bad", overwrite: true); }
            catch (Exception copy) { Log.Write($"No copy of it either: {copy.Message}"); }
        }
        lock (Gate)
        {
            Volatile.Write(ref _cables, saved.Cables.Where(c => c is { Length: 6 }).Select(c => new Cable(new Vector3D(c[0], c[1], c[2]), new Vector3D(c[3], c[4], c[5]))).ToArray());
            Volatile.Write(ref _centres, saved.Centres.Where(c => c.At is { Length: 3 }).Select(c =>
                new Centre(new Vector3D(c.At[0], c.At[1], c.At[2]), Math.Clamp(c.Stage, 0, PopulationRules.Last), Math.Clamp(c.Development, 0, 1), new double[PopulationRules.Resources.Count], 0, false) { People = c.People }).ToArray());
            Volatile.Write(ref _off, saved.Centres.Where(c => c is { At.Length: 3, Off: not 0 }).Select(c => (new Vector3D(c.At[0], c.At[1], c.At[2]), c.Off)).ToArray());
            Volatile.Write(ref _mines, saved.Mines.Where(m => m is { At.Length: 3, Where.Length: 4 }).GroupBy(m => new Vector3D(m.At[0], m.At[1], m.At[2]))
                .Select(g => new Mine(g.Key, g.Select(m => (m.Name, new Vector3D(m.Where[0], m.Where[1], m.Where[2]), m.Where[3])).ToArray())).ToArray());
        }
        lock (Gate)
        {
            Volatile.Write(ref _rallies, saved.Rallies.Where(r => r is { At.Length: 3, To.Length: 3 }).Select(r => (new Vector3D(r.At[0], r.At[1], r.At[2]), new Vector3D(r.To[0], r.To[1], r.To[2]))).ToArray());
            Volatile.Write(ref _works, saved.Works.Where(w => w is { At.Length: 3, Left: not 0 }).GroupBy(w => new Vector3D(w.At[0], w.At[1], w.At[2]))
                .Select(g => (g.Key, (IReadOnlyList<MakeOrder>)g.Select(w => new MakeOrder(w.Recipe, w.Left)).ToArray())).ToArray());
        }
        lock (Gate)
            Volatile.Write(ref _losses, saved.Losses.Where(l => l is { At.Length: 3 }).Select(l => (new Vector3D(l.At[0], l.At[1], l.At[2]), l.Name, (IReadOnlyList<LostBlock>)l.Blocks.Where(b => b is { Place.Length: 7 })
                .Select(b => new LostBlock(b.Kind, new Vector3(b.Place[0], b.Place[1], b.Place[2]), Quaternion.Normalize(new Quaternion(b.Place[3], b.Place[4], b.Place[5], b.Place[6])),
                    b.Paint is { Length: 4 } p ? new ColorHSV(p[0], p[1], p[2], p[3]) : null, b.Free)).ToArray())).ToArray());
        lock (Gate)
            for (int side = 0; side < Team.Count; side++)
            {
                Volatile.Write(ref Stocks[side], saved.Stocks.Find(s => SideOf(s.Side, s.Hostile).Index == side)?.Items);
                Volatile.Write(ref Known[side], saved.Studies.Find(s => SideOf(s.Side, s.Hostile).Index == side) is { } known ? new Studies(known.Notes.GroupBy(n => ResearchRules.NameNow(n.Key)!).ToDictionary(g => g.Key, g => g.Max(n => n.Value)), ResearchRules.NameNow(known.Topic)) : Studies.None);
            }
        lock (Gate)
            Volatile.Write(ref _wreck, saved.Wreck is { Length: 3 } w_ ? new[] { new Vector3D(w_[0], w_[1], w_[2]) } : null);
        lock (Gate)
            for (int side = 1; side < Team.Count; side++)
                Volatile.Write(ref Rivals[side], (saved.Rivals.Find(r => r.Side == side) ?? (side == 1 ? saved.Rival : null)) is { } r_ ? new Rival(r_.People, r_.Wave, r_.Wait, r_.Trained, r_.Beaten,
                    r_.Spots.Where(s => s is { Length: 4 }).Select(s => (new Vector3D(s[0], s[1], s[2]), s[3])).ToArray(),
                    r_.Away.Where(a => a is { Length: 3 }).Select(a => new Vector3D(a[0], a[1], a[2])).ToArray())
                {
                    Leader = r_.Leader,
                    Told = r_.Told,
                    Coming = r_.Coming.Where(c => c is { At.Length: 3, Who.Length: 3 }).Select(c => new Coming(c.Left, new Vector3D(c.At[0], c.At[1], c.At[2]), new Troop(c.Who[0], c.Who[1], c.Who[2]), c.Crafts)).ToArray(),
                    Transports = r_.Transports.Where(a => a is { Length: 3 }).Select(a => new Vector3D(a[0], a[1], a[2])).ToArray(),
                    Landed = r_.Landed.Where(a => a is { Length: 3 }).Select(a => new Vector3D(a[0], a[1], a[2])).ToArray(),
                } : null);
                // A world that was just started has what was chosen for it, one from before there was a choice what it always had.
        SetSetup(saved.Setup ?? (FactoryWorld.Fresh ? Lobby.Chosen : Setup.Usual));
        lock (Gate)
            Volatile.Write(ref _sites, saved.Sites.Where(s => s is { Place.Length: 7, At.Length: 4 }).Select(s => new Site(Construction.NewId(), s.Key, s.Name,
                new WorldTransform(new Vector3D(s.Place[0], s.Place[1], s.Place[2]), Quaternion.Normalize(new Quaternion((float)s.Place[3], (float)s.Place[4], (float)s.Place[5], (float)s.Place[6]))),
                new Vector3D(s.At[0], s.At[1], s.At[2]), s.At[3], s.Need, s.Done, SideOf(s.Side, s.Hostile), s.Centre, s.Workers) { Paid = s.Paid }).ToArray());
        Log.Write($"World opened: {Cables.Length} cables, {Centres.Length} population centres and {Sites.Length} building sites remembered.");
    }

    private static void Write(Guid id)
    {
        var saved = new Saved
        {
            Cables = Cables.Select(c => new[] { c.A.X, c.A.Y, c.A.Z, c.B.X, c.B.Y, c.B.Z }).ToList(),
            Centres = Centres.Select(c => new SavedCentre { At = new[] { c.At.X, c.At.Y, c.At.Z }, Stage = c.Stage, Development = c.Development, People = c.People, Off = OffAt(c.At) }).ToList(),
            Mines = Volatile.Read(ref _mines).SelectMany(m => m.Digs.Select(d => new SavedMine { At = new[] { m.At.X, m.At.Y, m.At.Z }, Name = d.Name, Where = new[] { d.Center.X, d.Center.Y, d.Center.Z, d.Reach } })).ToList(),
            Rallies = Volatile.Read(ref _rallies).Select(r => new SavedRally { At = new[] { r.At.X, r.At.Y, r.At.Z }, To = new[] { r.To.X, r.To.Y, r.To.Z } }).ToList(),
            Works = Volatile.Read(ref _works).SelectMany(w => w.Orders.Select(o => new SavedWork { At = new[] { w.At.X, w.At.Y, w.At.Z }, Recipe = o.Recipe, Left = o.Left })).ToList(),
            Losses = Volatile.Read(ref _losses).Select(l => new SavedLoss
            {
                At = new[] { l.At.X, l.At.Y, l.At.Z }, Name = l.Name, Blocks = l.Blocks.Select(b => new SavedBlock
                {
                    Kind = b.Kind, Place = new[] { b.At.X, b.At.Y, b.At.Z, b.Turn.X, b.Turn.Y, b.Turn.Z, b.Turn.W }, Paint = b.Paint is { } p ? new[] { p.H, p.S, p.V, p.A } : null, Free = b.Free,
                }).ToList(),
            }).ToList(),
            Rivals = Team.Rivals.Select(t => (Team: t, Is: RivalOf(t))).Where(t => t.Is != null).Select(t => (t.Team, r: t.Is!)).Select(t => new SavedRival { Side = t.Team.Index, Leader = t.r.Leader, People = t.r.People, Wave = t.r.Wave, Told = t.r.Told, Wait = t.r.Wait, Trained = t.r.Trained, Beaten = t.r.Beaten, Spots = t.r.Spots.Select(s => new[] { s.At.X, s.At.Y, s.At.Z, s.Wide }).ToList(), Away = t.r.Away.Select(a => new[] { a.X, a.Y, a.Z }).ToList(),
                Coming = t.r.Coming.Select(c => new SavedFlight { Left = c.Left, At = new[] { c.At.X, c.At.Y, c.At.Z }, Who = new[] { c.Who.Militia, c.Who.Rifles, c.Who.Rockets }, Crafts = c.Crafts.ToList() }).ToList(), Transports = t.r.Transports.Select(a => new[] { a.X, a.Y, a.Z }).ToList(), Landed = t.r.Landed.Select(a => new[] { a.X, a.Y, a.Z }).ToList() }).ToList(),
            Setup = Setup,
            Stocks = Team.All.Where(h => StockOf(h) != null).Select(h => new SavedStock { Hostile = h, Side = h.Index, Items = new(h ? StockOf(h)! : Costs.Sum(new[] { StockOf(h)!, Workshop.Owed })) }).ToList(),
            Wreck = Wreck is { } wreck ? new[] { wreck.X, wreck.Y, wreck.Z } : null,
            Studies = Team.All.Select(h => (Hostile: h, Of: StudiesOf(h))).Select(s => new SavedStudies { Hostile = s.Hostile, Side = s.Hostile.Index, Topic = s.Of.Topic, Notes = new(s.Of.Progress) }).ToList(),
            Sites = Sites.Select(s => new SavedSite
            {
                Key = s.Key, Name = s.Name, Need = s.Need, Done = s.Done, Hostile = s.Hostile, Side = s.Hostile.Index, Centre = s.Centre, Workers = s.Workers, Paid = new(s.Paid), At = new[] { s.At.X, s.At.Y, s.At.Z, s.Wide },
                Place = new[] { s.Place.Position.X, s.Place.Position.Y, s.Place.Position.Z, s.Place.Orientation.X, s.Place.Orientation.Y, s.Place.Orientation.Z, s.Place.Orientation.W },
            }).ToList(),
        };
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathOf(id), JsonSerializer.Serialize(saved));
        }
        catch (Exception ex) { Log.Write($"Cables and centres not written: {ex.Message}"); }
    }
}
