using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>A building that does not stand yet. Never changed, only replaced.</summary>
/// <param name="Key">Of its design.</param>
/// <param name="At">The ground below its middle, <paramref name="Wide"/>: from there to its farthest corner.</param>
/// <param name="Need">Seconds of work, <paramref name="Done"/>: as much of it is done.</param>
/// <param name="Centre">A population centre, <paramref name="Workers"/>: people who will work there.</param>
internal sealed record Site(int Id, string Key, string Name, WorldTransform Place, Vector3D At, double Wide, double Need, double Done, Team Hostile, bool Centre, int Workers)
{
    /// <summary>What it cost, given back when it is not built after all.</summary>
    public IReadOnlyDictionary<Guid, int> Paid { get; init; } = Costs.Nothing;

    public double Share => Need <= 0 ? 1 : Math.Clamp(Done / Need, 0, 1);
}

/// <summary>
/// Placed buildings are a hologram first. Welders have to work on it, people or crafts; when it is done
/// the design is placed the way the game does it and the hologram goes. WorldState keeps the sites, here is what belongs to them.
/// </summary>
internal static class Construction
{
    private const double SecondsBetweenWrites = 10, SecondsBetweenTries = 1.5;

    /// <summary>What is there for one site as long as the game runs.</summary>
    private sealed class Work
    {
        public Design? Design;
        public volatile EntityBundle? Bundle;
        public volatile bool Loading, Placing, Failed;
        public bool ByPlayer;
        public double TryAt, Sum, Since; // Sum: seconds of work done since then
        public double Pace;              // seconds of work per second, a moment ago
        public readonly Ghost Ghost = new(solid: false, loadGround: false);
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, Work> Works = new();  // under Gate
    private static readonly Dictionary<int, double> Helped = new(); // under Gate, seconds by welders
    private static readonly List<Work> Over = new();              // under Gate, their holograms are to go
    private static int _ids;
    private static double _last, _written;                        // world step only

    private static IReadOnlyList<Site> Sites => WorldState.Sites;

    public static int NewId() => Interlocked.Increment(ref _ids);

    // ------------------------------------------------------------------ any thread

    public static Site? Find(int id) => Sites.FirstOrDefault(s => s.Id == id);

    /// <summary>The closest site of one side.</summary>
    public static Site? Near(Vector3D at, double reach, Team hostile) =>
        Sites.Where(s => s.Hostile == hostile && (s.At - at).Length() < reach + s.Wide).OrderBy(s => (s.At - at).LengthSquared()).FirstOrDefault();

    /// <summary>The site whose hologram somebody points at.</summary>
    /// <param name="far">To the ground or grid behind it.</param>
    public static Site? Under(Vector3D eye, Vector3D look, double far) =>
        Planned.Where(p => Fog.Sees(p.Site)).Select(p => (p.Site, Away: SitePlanner.Enters(eye, look, new Place(p.Site.Place.Position, p.Site.Place.Orientation), p.Design.Bounds)))
            .Where(p => p.Away < far + 1).OrderBy(p => p.Away).Select(p => p.Site).FirstOrDefault();

    /// <summary>How far a place is from the walls of a site, seen from above. 0 inside.</summary>
    public static double Away(Site site, Vector3D at, Vector3D up)
    {
        at += up * (Vector3D.Dot(site.At - at, up) + 0.5); // on slopes one stands higher or lower
        return WorkOf(site.Id)?.Design is { } design ? Box(design, site.Place).Distance(at) : Math.Max(0, (at - site.At).Length() - site.Wide);
    }

    /// <summary>Where to stand to be so far away from a site.</summary>
    public static Vector3D Beside(Site site, Vector3D at, Vector3D up, double keep) =>
        SitePlanner.Beside(at, site.At, up, spot => Away(site, spot, up), keep, site.Wide);

    /// <summary>The site somebody stands in, or not farther from it than that.</summary>
    public static Site? Around(Vector3D at, Vector3D up, double reach) =>
        Sites.FirstOrDefault(s => (s.At - at).Length() < s.Wide + 2 * reach && Away(s, at, up) < reach);

    /// <summary>A welder worked there for so many seconds.</summary>
    public static void Help(int id, double seconds)
    {
        lock (Gate) Helped[id] = Helped.GetValueOrDefault(id) + seconds * RtsView.Rules.WelderHelp;
    }

    /// <summary>Population centres and workers of ours that are on their way.</summary>
    public static int Centres => Sites.Count(s => s.Centre && !s.Hostile);
    public static int Workers => Sites.Where(s => !s.Hostile).Sum(s => s.Workers);

    /// <summary>For the tile of a design: how far it is, else null.</summary>
    public static string? Title(Design design)
    {
        var mine = Sites.Where(s => s.Key == design.Key && s.Hostile == DebugMenu.Renegades).ToList();
        if (mine.Count == 0)
            return null;
        var next = mine.OrderBy(s => Left(s) ?? double.MaxValue).ThenByDescending(s => s.Share).First();
        return (Left(next) is { } left ? $"Ready in {Math.Ceiling(left):0} s" : "Needs a welder") + (mine.Count > 1 ? $", {mine.Count - 1} more" : "");
    }

    /// <summary>Seconds until it stands, or null while nobody works on it.</summary>
    private static double? Left(Site site) => site.Share >= 1 ? 0 : WorkOf(site.Id)?.Pace is > 0.01 and var pace ? (site.Need - site.Done) / pace : null;

    /// <summary>The name of a site that is in the way of something, or null.</summary>
    public static string? Blocks(OrientedBoundingBoxD body, int except = 0)
    {
        foreach (var site in Sites)
        {
            if (site.Id == except || WorkOf(site.Id)?.Design is not { } design)
                continue;
            var other = Box(design, site.Place);
            if (body.Intersects(in other))
                return site.Name;
        }
        return null;
    }

    private static Work? WorkOf(int id)
    {
        lock (Gate) return Works.GetValueOrDefault(id);
    }

    public static OrientedBoundingBoxD Box(Design design, WorldTransform place)
    {
        var box = new BoundingBoxD((Vector3D)design.Bounds.Min, (Vector3D)design.Bounds.Max);
        return WorldTransform.TransformOriented(in box, place);
    }

    /// <summary>The sites other buildings can line up with, and their designs.</summary>
    public static IEnumerable<(Site Site, Design Design)> Planned => Sites.Select(s => (s, WorkOf(s.Id)?.Design)).Where(p => p.Item2 != null).Select(p => (p.s, p.Item2!));

    // ------------------------------------------------------------------ world step

    /// <summary>Starts to build. <paramref name="up"/> is away from the ground there.</summary>
    /// <param name="free">Nobody pays for it.</param>
    /// <returns>Null when there is not enough to pay for it.</returns>
    public static Site? Begin(EntityBundle bundle, Design design, WorldTransform place, Vector3D up, Team hostile, bool free)
    {
        if ((free ? Costs.Nothing : Treasury.Pay(design, hostile)) is not { } paid)
            return null;
        var box = Box(design, place);
        double half = Math.Max(0, Vector3D.Dot(box.Center - OreMap.Lowest(new Place(place.Position, place.Orientation), design.Bounds, up), up));
        var site = new Site(NewId(), design.Key, design.Name, place, box.Center - up * half, box.HalfExtent.Length(), Yard.BuildingSeconds(design.MassKg, RtsView.Rules), 0,
            hostile, !hostile && design.Group == DesignGroups.Population, design.Category.Complete ? design.Category.Workers : 0) { Paid = paid };
        lock (Gate) Works[site.Id] = new Work { Design = design, Bundle = bundle, ByPlayer = true };
        WorldState.ChangeSites(all => all.Append(site).ToArray(), write: true);
        Log.Write($"Site of \"{site.Name}\": {site.Need:0} s.");
        return site;
    }

    /// <returns>False when it is not a site any more.</returns>
    public static bool Cancel(int id)
    {
        if (Find(id) is not { } site || WorkOf(id) is { Placing: true })
            return false;
        WorldState.ChangeSites(all => all.Where(s => s.Id != id).ToArray(), write: true);
        Treasury.GiveBack(site.Paid, site.Hostile);
        return true;
    }

    /// <summary>Also while the command view is closed.</summary>
    /// <param name="people">Who may stand where a building is to appear.</param>
    public static void World(Session client, IEnumerable<Entity> people)
    {
        double now = RtsView.Now, passed = Math.Clamp(now - _last, 0, 1);
        _last = now;
        if (Sessions.Server is not { } server || !WorldState.Knows(server))
            return; // the sites are still those of the world before
        if (Sites.Count > 0 && Designs.All.Count == 0)
        {
            Designs.Refresh(client, RtsView.Rules);
            return;
        }
        Dictionary<int, double> helped;
        lock (Gate)
        {
            foreach (int gone in Works.Keys.Where(id => Find(id) == null).ToList())
            {
                Over.Add(Works[gone]);
                Works.Remove(gone);
            }
            helped = new(Helped);
            Helped.Clear();
        }
        if (Sites.Count == 0)
            return;
        var lost = new HashSet<int>();
        foreach (var site in Sites)
        {
            Work work;
            lock (Gate)
                if (!Works.TryGetValue(site.Id, out work!))
                    Works[site.Id] = work = new Work();
            work.Design ??= Designs.All.FirstOrDefault(d => d.Key == site.Key);
            if (work.Design == null || work.Failed)
            {
                // Renegade designs are only read when they are looked at.
                if (work.Failed || !site.Hostile)
                {
                    lost.Add(site.Id);
                    Treasury.GiveBack(site.Paid, site.Hostile);
                    Tell(site, $"The design of \"{site.Name}\" is gone, so it can't be built.", 6);
                    Log.Write($"Site of \"{site.Name}\" given up: no design.");
                }
                continue;
            }
            if (work.Bundle is { } bundle)
            {
                if (RtsView.Active && !Fog.Sees(site))
                    work.Ghost.Hide();
                else
                    work.Ghost.Show(bundle, site.Place);
            }
            else if (!work.Loading)
            {
                work.Loading = true;
                _ = LoadAsync(work, work.Design);
            }
            if (site.Done >= site.Need && work is { Placing: false, Bundle: not null } && now >= work.TryAt)
            {
                if (InTheWay(work.Design, site.Place, people) is { } thing)
                {
                    work.TryAt = now + SecondsBetweenTries;
                    Tell(site, $"\"{site.Name}\" is ready, but {thing} is in the way.", 2);
                }
                else
                {
                    work.Placing = true;
                    _ = PutAsync(client, site, work);
                }
            }
        }
        double More(Site s) => helped.GetValueOrDefault(s.Id) + (s.Hostile ? passed : 0); // the renegades have their own people for that
        foreach (var site in Sites)
            if (WorkOf(site.Id) is { } work)
            {
                work.Sum += More(site);
                if (now - work.Since > 2)
                    (work.Pace, work.Sum, work.Since) = (work.Since == 0 ? 0 : work.Sum / (now - work.Since), 0, now);
            }
        bool write = lost.Count > 0 || now - _written > SecondsBetweenWrites;
        if (write)
            _written = now;
        WorldState.ChangeSites(all => all.Where(s => !lost.Contains(s.Id)).Select(s => s with { Done = Math.Min(s.Need, s.Done + More(s)) }).ToArray(), write);
    }

    /// <summary>The player is not told what the opponent builds.</summary>
    private static void Tell(Site site, string text, double seconds)
    {
        if (!site.Hostile || DebugMenu.Renegades)
            BuildTool.Say(text, seconds);
    }

    private static string? InTheWay(Design design, WorldTransform place, IEnumerable<Entity> people)
    {
        var body = Box(design, place);
        body.HalfExtent = new Vector3D(Math.Max(body.HalfExtent.X - 0.25, 0.1), Math.Max(body.HalfExtent.Y - 0.25, 0.1), Math.Max(body.HalfExtent.Z - 0.25, 0.1));
        foreach (var grid in GridScanner.Grids)
            if (!grid.Category.IsBuilding && GridScanner.Bounds(grid.Entity) is { } other && body.Intersects(in other))
                return $"\"{grid.Name}\"";
        foreach (var one in people)
            if (GridScanner.Bounds(one) is { } person && body.Intersects(in person))
                return "somebody";
        return null;
    }

    private static async Task LoadAsync(Work work, Design design)
    {
        try
        {
            work.Bundle = await Task.Run(design.Load);
            work.Failed = work.Bundle == null;
        }
        catch (Exception ex)
        {
            work.Failed = true;
            Log.Write($"Loading \"{design.Name}\" failed: {ex}");
        }
    }

    private static async Task PutAsync(Session client, Site site, Work work)
    {
        // The hologram stays until the building is there, so nothing blinks.
        bool placed = await BuildTool.PlaceAsync(client, work.Bundle!, work.Design!, site.Place, byPlayer: false, hostile: site.Hostile);
        if (placed && site.Centre)
            CentreLife.OnPlaced(site.Place.Position);
        else if (!placed)
            Treasury.GiveBack(site.Paid, site.Hostile);
        BuildTool.OnBuilt(site.Id, placed);
        Tell(site, placed ? $"\"{site.Name}\" is finished." : $"The game did not place \"{site.Name}\".", 4);
        WorldState.ChangeSites(all => all.Where(s => s.Id != site.Id).ToArray(), write: true);
    }

    /// <summary>The command view is open: a frame that fills up as the work goes on, and a line about the site under the mouse.</summary>
    public static void Draw(UI3DSessionComponent ui, Site? under)
    {
        foreach (var (site, design) in Planned)
        {
            if (!Fog.Sees(site))
                continue;
            var color = site.Hostile == Team.Locals ? new ColorSRGB(1f, 0.95f, 0.35f, 0.8f) : site.Hostile ? new ColorSRGB(1f, 0.35f, 0.3f, 0.8f) : new ColorSRGB(1f, 0.75f, 0.2f, 0.8f);
            ui.DrawHighlightOutline(Box(design, site.Place), color, 1.5f, 0.05f);
            // From the ground up, as far as it is done.
            Vector3D up = (Vector3D)RtsView.UpAt(site.At);
            double high = Math.Max(0.2, 2 * Vector3D.Dot(Box(design, site.Place).Center - site.At, up));
            var pole = new OrientedBoundingBoxD(site.At + up * (high * site.Share / 2), new Vector3D(0.15, Math.Max(0.05, high * site.Share / 2), 0.15), Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector((Vector3)up), (Vector3)up));
            ui.DrawHighlightOutline(pole, color, 4f, 0.8f);
        }
        if (under != null)
            BuildTool.Say(FormattableString.Invariant($"\"{under.Name}\" is {under.Share * 100:0}% built, {(Left(under) is { } left ? $"ready in {Math.Ceiling(left):0} s" : "and needs a welder: select one, then right click here")}. {RtsView.DeleteKey} cancels it."), 0.3);
    }

    // ------------------------------------------------------------------ after the client tick

    public static void AfterTick(Session client)
    {
        Work[] shown, over;
        lock (Gate)
        {
            shown = Works.Values.ToArray();
            over = Over.ToArray();
            Over.Clear();
        }
        foreach (var work in over)
        {
            work.Ghost.Hide();
            work.Ghost.Apply(client); // also knows when its world is gone
        }
        foreach (var work in shown)
            try { work.Ghost.Apply(client); }
            catch (Exception ex)
            {
                Log.Write($"No hologram for \"{work.Design?.Name}\": {ex.Message}");
                work.Ghost.Hide();
                work.Failed = true;
            }
    }
}
