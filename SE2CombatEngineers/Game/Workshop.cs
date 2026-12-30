using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Vehicles, aircraft and spacecraft under construction. Each building makes one after the other and puts it
/// down next to itself, like barracks do with their people.
/// </summary>
internal static class Workshop
{
    private const double SecondsBetweenTries = 2, KeepFree = 60;

    private sealed class Job
    {
        public Design Design = null!;
        public Entity Building = null!;
        public string Maker = "";
        public Vector3D Home; // where that building stands
        public Team Hostile, Failed, Called; // called: somebody of the population drives it
        public IReadOnlyDictionary<Guid, int> Paid = Costs.Nothing;
        public double Ready, TryAt;
        public volatile EntityBundle? Bundle;
    }

    private static readonly object Gate = new();
    private static readonly List<Job> Jobs = new(); // under Gate
    private static volatile Design? _wanted;
    private static volatile bool _placing;

    // World step only.
    private static readonly List<(Vector3D At, double Wide, double Until)> Taken = new();
    private static Session? _session;
    private static double _lookedAt;

    public static double Seconds(Design design) => Yard.Seconds(design.MassKg, RtsView.Rules);

    /// <summary>The line below its name while some are being built, else null.</summary>
    public static string? Title(Design design)
    {
        lock (Gate)
        {
            var mine = Jobs.Where(j => j.Design.Key == design.Key && j.Hostile == DebugMenu.Renegades && ReferenceEquals(j.Building, RtsView.SelectedGrid?.Entity)).ToList();
            return mine.Count == 0 ? null : UnitPower.DarkAt(mine[0].Home) ? UnitPower.Waits : Yard.Waiting(mine.Min(j => j.Ready) - RtsView.Now, Seconds(design), mine.Count);
        }
    }

    /// <summary>Input step: the tile was clicked.</summary>
    public static void Order(Design design)
    {
        if (!DebugMenu.UnlockAll && Research.Later(design) is { } later)
            BuildTool.Say($"{later} has to be researched first. The debug menu ({RtsView.DebugKey}) unlocks it.", 4);
        else if ((BuildTool.UnfinishedLock(design) ?? Why(design)) is { } why)
            BuildTool.Say(why.Replace('\n', ' '), 5);
        else
            _wanted = design;
    }

    /// <summary>Why it can't be paid or nobody can drive it, or null. The renegades of the debug menu get theirs for nothing.</summary>
    public static string? Why(Design design) =>
        DebugMenu.Renegades ? null : RtsView.SelectedAt is { } at && UnitPower.DarkAt(at) ? UnitPower.Why : (DebugMenu.UnlockAll ? null : PopulationRules.TooFew(1, Economy.Now.Free)) ?? Treasury.Lock(design);

    /// <summary>Any thread. What the player paid for units that are not finished. It is written into the save as stock, because the work itself is not.</summary>
    public static IReadOnlyDictionary<Guid, int> Owed
    {
        get { lock (Gate) return Costs.Sum(Jobs.Where(j => !j.Hostile).Select(j => j.Paid)); }
    }

    /// <summary>It is not built after all.</summary>
    private static void Return(Job job)
    {
        Treasury.GiveBack(job.Paid, job.Hostile);
        if (job.Called)
            CentreLife.Call(-1);
    }

    /// <summary>Input step: right click on the tile. The last one ordered is not built after all.</summary>
    public static void Cancel(Design design)
    {
        Job? last;
        lock (Gate)
        {
            last = Jobs.Where(j => j.Design.Key == design.Key && j.Hostile == DebugMenu.Renegades && ReferenceEquals(j.Building, RtsView.SelectedGrid?.Entity)).MaxBy(j => j.Ready);
            if (last != null)
                Jobs.Remove(last);
        }
        if (last != null)
        {
            Return(last);
            Sooner(last.Home, last.Ready, Seconds(design));
            Army.Sooner(last.Home, last.Ready, Seconds(design));
        }
        BuildTool.Say(last == null ? $"No \"{design.Name}\" is being built." : $"One \"{design.Name}\" less is being built.", 3);
    }

    /// <summary>Any thread. When a building has made every craft it was told to; 0 when there is none.</summary>
    public static double BusyUntil(Vector3D home)
    {
        lock (Gate)
            return Jobs.Where(j => Cable.Near(j.Home, home)).Select(j => j.Ready).DefaultIfEmpty(0).Max();
    }

    /// <summary>Any thread. Something the building was to make before them is not made after all.</summary>
    public static void Sooner(Vector3D home, double gone, double seconds)
    {
        lock (Gate)
            foreach (var job in Jobs.Where(j => Cable.Near(j.Home, home)))
                job.Ready = Yard.Sooner(job.Ready, gone, seconds, RtsView.Now);
    }

    /// <summary>World step, also while the command view is closed.</summary>
    /// <param name="building">The selected one.</param>
    public static void World(Session client, ScannedGrid? building)
    {
        double now = RtsView.Now;
        if (!ReferenceEquals(client, _session))
        {
            _session = client;
            _lookedAt = now;
            _wanted = null;
            Taken.Clear();
            lock (Gate) Jobs.Clear();
        }
        if (Interlocked.Exchange(ref _wanted, null) is { } design && building != null)
        {
            var job = new Job { Design = design, Building = building.Entity, Maker = building.Name, Home = building.Entity.Data.GetWorldTransform().Position, Hostile = DebugMenu.Renegades };
            if (!job.Hostile)
            {
                if (Treasury.Pay(design, hostile: false) is not { } paid)
                {
                    BuildTool.Say(Treasury.Lock(design)?.Replace('\n', ' ') ?? "Too little material.", 5);
                    return;
                }
                (job.Paid, job.Called) = (paid, !DebugMenu.UnlockAll);
                if (job.Called)
                    CentreLife.Call(1);
            }
            double free = Army.BusyUntil(job.Home); // people and crafts wait for each other
            lock (Gate)
            {
                job.Ready = Jobs.Where(j => ReferenceEquals(j.Building, job.Building)).Select(j => j.Ready).Append(now).Append(free).Max() + Seconds(design);
                Jobs.Add(job);
            }
            _ = LoadAsync(job);
            BuildTool.Say($"\"{design.Name}\" is being built, {Math.Ceiling(job.Ready - now):0} s.", 3);
        }
        Job? ready = null;
        double passed = Math.Max(0, now - _lookedAt);
        _lookedAt = now;
        lock (Gate)
        {
            // Without electricity the work stands still.
            foreach (var waits in Jobs)
                if (!waits.Hostile && UnitPower.DarkAt(waits.Home))
                    waits.Ready += passed;
            foreach (var lost in Jobs.Where(j => j.Failed || !GridScanner.Alive(j.Building)).ToList())
            {
                Jobs.Remove(lost);
                if (lost.Failed)
                    Return(lost);
                else
                    BuildTool.Say($"\"{lost.Maker}\" is gone, and \"{lost.Design.Name}\" with it.");
            }
            if (!_placing)
                ready = Jobs.FirstOrDefault(j => j.Ready <= now && j.TryAt <= now && j.Bundle != null);
        }
        if (ready == null)
            return;
        Taken.RemoveAll(t => t.Until < now);
        if (Place(ready) is not { } at)
        {
            ready.TryAt = now + SecondsBetweenTries;
            BuildTool.Say($"\"{ready.Design.Name}\" is ready, but there is no room for it around \"{ready.Maker}\".", 3);
            return;
        }
        _placing = true;
        lock (Gate) Jobs.Remove(ready);
        _ = PutAsync(client, ready, at);
    }

    private static async Task LoadAsync(Job job)
    {
        try
        {
            job.Bundle = await Task.Run(job.Design.Load);
            job.Failed = job.Bundle == null;
        }
        catch (Exception ex)
        {
            job.Failed = true;
            Log.Write($"Loading \"{job.Design.Name}\" failed: {ex}");
        }
        if (job.Failed)
            BuildTool.Say($"\"{job.Design.Name}\" can't be loaded.");
    }

    private static async Task PutAsync(Session client, Job job, WorldTransform at)
    {
        try
        {
            bool done = await BuildTool.PlaceAsync(client, job.Bundle!, job.Design, at, byPlayer: false, hostile: job.Hostile);
            if (done && WorldState.RallyAt(job.Home) is { } rally)
                Fleet.SendTo(at.Position, rally);
            if (!done)
                Return(job);
            WorldState.Touch(); // what was paid for it is no longer owed
            BuildTool.Say(done ? $"\"{job.Design.Name}\" is ready." : $"The game did not place \"{job.Design.Name}\".", 4);
        }
        finally { _placing = false; }
    }

    /// <summary>A free and level enough place next to the building, or null.</summary>
    private static WorldTransform? Place(Job job)
    {
        if (GridScanner.Bounds(job.Building) is not { } box)
            return null;
        Vector3 up = RtsView.UpAt(box.Center);
        Vector3D above = (Vector3D)up;
        var tipped = SitePlanner.Tipped(job.Design.Bounds, SitePlanner.Tips[BuildTool.TipFor(job.Design)]);
        double half = new Vector3D(box.HalfExtent.X, 0, box.HalfExtent.Z).Length(), halfX = (tipped.Max.X - tipped.Min.X) / 2, halfZ = (tipped.Max.Z - tipped.Min.Z) / 2, wide = Math.Sqrt(halfX * halfX + halfZ * halfZ);
        // Everything that stands around here, as circles on the ground.
        var others = GridScanner.Grids.Where(g => GridScanner.Alive(g.Entity)).Select(g => GridScanner.Bounds(g.Entity)).OfType<OrientedBoundingBoxD>()
            .Select(b => (b.Center, Wide: Math.Min(new Vector3D(b.HalfExtent.X, 0, b.HalfExtent.Z).Length(), b.HalfExtent.Length()))).Concat(Taken.Select(t => (Center: t.At, t.Wide))).ToList();
        foreach (Vector3D spot in Yard.Spots(box.Center, (Vector3D)box.Orientation.GetForward(), above, half, wide))
        {
            if (others.Any(o => Steering.Along(spot, o.Center, above).Length() < o.Wide + wide + 1))
                continue;
            Vector3D foot = spot;
            Quaternion upright = SitePlanner.Upright((Vector3)(spot - box.Center), up, 0);
            if (RtsView.NaturalGround(spot, up) is { } ground)
            {
                var heights = new List<double>(9);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        if (RtsView.NaturalGround(ground + (Vector3D)(upright * new Vector3((float)(x * halfX), 0, (float)(z * halfZ))), up) is { } at)
                            heights.Add(Vector3D.Dot(at - ground, above));
                if (heights.Count > 0 && heights.Max() - heights.Min() > 1 + wide * 0.8)
                    continue; // it would roll away
                foot = ground + above * SitePlanner.Stand(heights.Count > 0 ? heights : new List<double> { 0 }, 2 * wide, building: false, RtsView.Rules.MaxSlopeDegrees).Underside;
            }
            Taken.Add((spot, wide, RtsView.Now + KeepFree));
            return new WorldTransform(SitePlanner.Origin(foot, upright, tipped), upright * SitePlanner.Tips[BuildTool.TipFor(job.Design)]);
        }
        return null;
    }
}
