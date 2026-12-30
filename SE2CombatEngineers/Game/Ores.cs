using System.Collections.Immutable;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels.TerrainBrushes;
using Keen.Game2.Simulation.WorldObjects.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using Keen.VRage.Voxels.Storage;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>How much of the ores is on screen, like the game's own setting for its icons.</summary>
internal enum OreText { Full, Short, Hidden }

/// <summary>
/// The ore in the ground around the place the command view looks at. The server has the real ground, also where
/// it was dug, and creates deposits where the view is (see AreaLoader), so it is asked there. The search and the
/// counting run beside the game; the labels are the game's own markers.
/// </summary>
internal static class Ores
{
    private const double Around = 500, MinMove = 150, SecondsBetween = 10, SecondsAfterMove = 1.5; // metres
    private const int Fine = 24, MostBodies = 60; // samples along the longest side of a deposit

    public sealed record Found(OreBody Body, OrientedBoundingBoxD Box, VoxelMaterialDefinition Material);

    private static Vector3D[]? _interest; // replaced as a whole, null when nothing is wanted
    private static volatile Found[] _found = Array.Empty<Found>(); // replaced as a whole
    private static volatile OreBody[] _bodies = Array.Empty<OreBody>();
    private static volatile OreText _mode = OreText.Full;
    private static int _busy, _failures;
    private static string _lastLog = "";

    // Server scene only.
    private static Scene? _scene;
    private static Vector3D _askedAt;
    private static double _nextAsk;

    // Client drawing only.
    private static readonly Dictionary<Found, GPSMarker> Markers = new();
    private static readonly HashSet<GPSMarker> Ours = new();
    private static BlockMarkersClientSessionComponent? _into;
    private static double _nextCount;

    public static OreText Mode => _mode;

    public static void Switch() => _mode = _mode == OreText.Hidden ? OreText.Full : _mode + 1;

    /// <summary>What is known of the ground around the view. Also while the labels are hidden.</summary>
    public static IReadOnlyList<OreBody> Bodies => _bodies;

    /// <summary>Any thread. Where the view looks at, null when it is off.</summary>
    public static Vector3D? Interest => Volatile.Read(ref _interest) is { } at ? at[0] : null;

    /// <summary>The last search of the ground. Another one means that the bodies may have changed.</summary>
    public static object? LastSearch => _searched;

    /// <summary>Whether the last search saw the ground here.</summary>
    public static bool Knows(Vector3D at) => _searched is { } seen && (at - seen.At).Length() < Around * 0.8;

    public static void Set(Vector3D? interest) => Volatile.Write(ref _interest, interest is { } at ? new[] { at } : null);

    // ------------------------------------------------------------------ server

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        Stations(server);
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            _nextAsk = 0;
            _searched = null;
            _aside = null;
            Known.Clear();
            _unknown = null;
            _lastStations = 0;
            _stations = Array.Empty<Station>();
            Keep(Array.Empty<Found>());
        }
        // While the view is closed the ground is only looked at for stations that don't know theirs yet.
        bool viewed = Volatile.Read(ref _interest) != null;
        if ((Volatile.Read(ref _interest) is { } wanted ? wanted[0] : _unknown) is not { } at)
        {
            _nextAsk = 0;
            return;
        }
        double now = RtsView.Now;
        // Somebody looks elsewhere: the ground of such a station gets a search of its own that does not touch what is shown.
        if (viewed && _unknown is { } lost && !Knows(lost) && now >= _nextAside && _failures < 5 && Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
        {
            _nextAside = now + SecondsBetween;
            if (PlanetAt(server, lost) is { } around && around.Component.Entity.TryGet<VoxelStorageComponentBase>() is { } there)
                _ = SearchAsync(there, around, there.ComputeCenteredTransform(), lost, aside: true);
            else
                Interlocked.Exchange(ref _busy, 0);
            return;
        }
        if (!viewed && now < _lastAskAt + SecondsBetween)
            return;
        if ((at - _askedAt).Length() > MinMove)
            _nextAsk = Math.Min(_nextAsk, _lastAskAt + SecondsAfterMove);
        if (now < _nextAsk || _failures >= 5 || Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return;
        _askedAt = at;
        _lastAskAt = now;
        _nextAsk = now + SecondsBetween;
        var planet = PlanetAt(server, at);
        if (planet?.Component.Entity.TryGet<VoxelStorageComponentBase>() is not { } ground)
        {
            _searched = null;
            Keep(Array.Empty<Found>()); // in space
            Interlocked.Exchange(ref _busy, 0);
            return;
        }
        _ = SearchAsync(ground, planet, ground.ComputeCenteredTransform(), at);
    }

    private static double _lastAskAt, _nextAside; // server scene only

    private static PlanetTrackerSessionComponent.Planet? PlanetAt(Session server, Vector3D at) =>
        server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is { } closest && closest.Distance < closest.Planet.Component.MaxAltimeterRadius ? closest.Planet : null;

    private static void Keep(Found[] found)
    {
        _found = found;
        _bodies = found.Select(f => f.Body).ToArray();
    }

    private static readonly object FoundGate = new(); // whoever replaces _found

    /// <summary>The deposit that was there before; its middle moves a little as it is dug up.</summary>
    private static Found? Same(IReadOnlyList<Found> among, Found f) =>
        among.FirstOrDefault(b => b.Material == f.Material && (b.Body.Center - f.Body.Center).Length() < Math.Max(b.Body.Reach * 0.5, 2));

    private static readonly Dictionary<Dig, double> Open = new(); // under FoundGate: who digs, and when they last did

    /// <summary>What was broken out of a deposit and not picked up yet by those who dig there now.</summary>
    private static double Loose(OreBody body)
    {
        lock (FoundGate)
        {
            double now = RtsView.Now, sum = 0;
            foreach (var old in Open.Where(o => now - o.Value > 120).Select(o => o.Key).ToList())
                Open.Remove(old);
            foreach (var dig in Open.Keys)
                if (dig.Holds(body))
                    sum += dig.Bank;
            return sum;
        }
    }

    /// <summary>Server thread. So much was just dug up from a deposit. Also told when it was nothing this time.</summary>
    public static void Took(Dig dig, double amount)
    {
        lock (FoundGate)
        {
            Open[dig] = RtsView.Now;
            if (amount <= 0)
                return;
            int i = Array.FindIndex(_found, f => dig.Holds(f.Body));
            if (i < 0)
                return;
            var now = (Found[])_found.Clone();
            now[i] = now[i] with { Body = now[i].Body with { Amount = Math.Max(0, now[i].Body.Amount - amount) } };
            Keep(now);
        }
    }

    private static async Task SearchAsync(VoxelStorageComponentBase ground, PlanetTrackerSessionComponent.Planet planet, WorldTransform storage, Vector3D at, bool aside = false)
    {
        var deposits = new PooledList<VoxelMaterialDeposit>();
        try
        {
            await ground.GetMaterialDeposits(BoundingBoxD.CreateFromHalfExtent(at, Around), Kinds(), deposits);
            await Keen.VRage.Library.Threading.Parallel.MoveTo(); // the reader needs memory that only the game's worker threads have
            var found = new List<Found>();
            // The nearest first. What reaches over the edge is only seen in part, so it waits until the view is closer.
            var whole = BoundingBoxD.CreateFromHalfExtent(at, Around - 1);
            foreach (var (kind, box) in deposits.Where(d => d.Bounds.Size.X > 0.1 && whole.Contains(d.Bounds) == ContainmentType.Contains)
                .GroupBy(d => d.Material).SelectMany(g => OreMap.Join(g.Select(d => Cells(d.Bounds, storage, ground.VoxelSize))).Select(box => (g.Key, box)))
                .OrderBy(d => (WorldTransform.Transform((Vector3D)(d.box.Min + d.box.Max) * (ground.VoxelSize / 2.0), storage) - at).LengthSquared()))
                if (found.Count < MostBodies && Measure(ground, planet, storage, kind, box) is { } body)
                    found.Add(body);
            _failures = 0;
            if (aside)
            {
                // Nothing there yet: the ground is still being made, so it is looked at again.
                if (found.Count > 0)
                    _aside = new Aside(new Searched(at, planet.Transform.Position), found.Select(f => f.Body).ToArray());
                return;
            }
            // Keep what did not change, so its label isn't taken down and put up again.
            var before = _found;
            _searched = new Searched(at, planet.Transform.Position);
            lock (FoundGate)
            {
                before = _found; // somebody may have dug meanwhile
                Keep(found.Select(f => Same(before, f) is not { } b ? f : f with { Body = f.Body with { Amount = OreMap.Settle(b.Body.Amount, f.Body.Amount) } })
                    .Select(f => before.FirstOrDefault(b => b.Body.Label == f.Body.Label && (b.Body.Center - f.Body.Center).LengthSquared() < 0.01) ?? f).ToArray());
            }
            string log = $"Ore around the view: {(found.Count == 0 ? "none" : string.Join("; ", found.Select(f => f.Body.Rough)))}. ({deposits.Count} pieces)";
            if (log != _lastLog)
                Log.Write(_lastLog = log);
        }
        catch (Exception ex)
        {
            _failures++;
            Log.Write($"Looking for ore failed{(_failures >= 5 ? ", giving up" : "")}: {ex}");
        }
        finally
        {
            deposits.Dispose();
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static ImmutableArray<VoxelMaterialDefinition> _kinds = ImmutableArray<VoxelMaterialDefinition>.Empty;

    /// <summary>Everything the game's ore detectors can find.</summary>
    private static ImmutableArray<VoxelMaterialDefinition> Kinds()
    {
        if (_kinds.IsEmpty)
        {
            _kinds = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<OreDetectorComponentDefinition>()
                .SelectMany(d => d.DetectableOreMaterials)
                .Concat(new[] { NewOres.Material("Water"), NewOres.Material("Coal"), NewOres.Material("Oil") }.OfType<VoxelMaterialDefinition>()).Distinct().ToImmutableArray();
            Log.Write($"Ores to look for: {string.Join(", ", _kinds.Select(k => k.Name.EvaluateText()))}.");
        }
        return _kinds;
    }

    /// <summary>The cells of the ground that a box in the world covers.</summary>
    private static BoundingBoxI Cells(BoundingBoxD box, WorldTransform storage, float size)
    {
        Vector3D min = new(double.PositiveInfinity), max = new(double.NegativeInfinity);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            Vector3D cell = WorldTransform.TransformInv(corner, storage) / size;
            min = Vector3D.Min(min, cell);
            max = Vector3D.Max(max, cell);
        }
        return new BoundingBoxI(Vector3D.FloorToInt(min), Vector3D.CeilToInt(max));
    }

    /// <summary>Goes through the ground cell by cell, in steps that suit the size of the deposit.</summary>
    private static Found? Measure(VoxelStorageComponentBase ground, PlanetTrackerSessionComponent.Planet planet, WorldTransform storage, VoxelMaterialDefinition material, BoundingBoxI box)
    {
        Vector3I size = box.Max - box.Min;
        int lod = 0;
        while (Math.Max(size.X, Math.Max(size.Y, size.Z)) >> lod > Fine && lod < 6)
            lod++;
        Vector3I from = new(box.Min.X >> lod, box.Min.Y >> lod, box.Min.Z >> lod), to = new(box.Max.X >> lod, box.Max.Y >> lod, box.Max.Z >> lod), count = to - from + 1;
        var samples = new List<Vector3D>();
        Vector3D low = new(double.PositiveInfinity), high = new(double.NegativeInfinity), sum = Vector3D.Zero;
        double step = ground.VoxelSize * (1 << lod);
        var data = new StorageData(count, StorageDataTypeFlags.ContentAndMaterial);
        try
        {
            ground.ReadRange(ref data, StorageDataTypeFlags.ContentAndMaterial, lod, from, to);
            for (int z = 0; z < count.Z; z++)
                for (int y = 0; y < count.Y; y++)
                    for (int x = 0; x < count.X; x++)
                    {
                        var cell = new Vector3I(x, y, z);
                        int i = data.ComputeLinear(in cell);
                        if (data.Content(i) <= 127 || data.Material(i) != material.Index)
                            continue;
                        Vector3D local = new Vector3D(from.X + x, from.Y + y, from.Z + z) * step;
                        low = Vector3D.Min(low, local);
                        high = Vector3D.Max(high, local);
                        Vector3D world = WorldTransform.Transform(local, storage);
                        samples.Add(world);
                        sum += world - storage.Position;
                    }
        }
        finally { data.Dispose(); }
        if (samples.Count == 0 || Singleton<DefinitionManager>.Instance.GetPostProcessor<VoxelMaterialGameDefinitionPostProcessor>().Get(material) is not { YieldType: not null } yields)
            return null;

        Vector3D center = storage.Position + sum / samples.Count, up = Vector3D.Normalize(center - planet.Transform.Position);
        Vector3D top = samples.MaxBy(s => Vector3D.Dot(s - center, up));
        double depth = 0;
        var seen = (Vector3)WorldTransform.TransformInv(top, planet.Transform);
        if (planet.Component.QuerySurfacePosition(seen, out Vector3 surface))
            depth = Math.Max(0, surface.Length() - seen.Length() - step / 2);
        var body = new OreBody(yields.YieldType.DisplayName.EvaluateText(), center, samples.Max(s => (s - center).Length()), samples.ToArray(), step, depth,
            samples.Count * step * step * step * yields.YieldAmountPerM, yields.YieldAmountPerM, yields.DrillTime.TotalSeconds);
        var around = new BoundingBoxD(low - step / 2, high + step / 2);
        return new Found(body, WorldTransform.TransformOriented(in around, storage), material);
    }

    /// <summary>The ore in the ground at a place, the shallowest one, and the item it gives. Null if there is none.</summary>
    public static (OreBody Body, Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition Item)? At(Vector3D spot, Vector3D up)
    {
        foreach (var found in _found.Where(f => Steering.Along(spot, f.Body.Center, up).Length() < Math.Max(f.Body.Reach, 4)).OrderBy(f => f.Body.Depth))
            if (Singleton<DefinitionManager>.Instance.GetPostProcessor<VoxelMaterialGameDefinitionPostProcessor>().Get(found.Material) is { YieldType: { } item })
                return (found.Body, item);
        return null;
    }

    // ------------------------------------------------------------------ client

    /// <summary>Client scene, where drawing is allowed.</summary>
    public static void World(UI3DSessionComponent ui)
    {
        if (_mode != OreText.Hidden)
            foreach (var found in _found)
                ui.DrawHighlightOutline(found.Box, ColorOf(found.Material), 1.5f, 0.15f);
    }

    /// <summary>Client scene, just before the game draws its icons.</summary>
    public static void BeforeDraw()
    {
        var into = Sessions.Client?.TryGet<BlockMarkersClientSessionComponent>();
        if (!ReferenceEquals(into, _into))
        {
            Ours.Clear();
            Markers.Clear(); // went with their world
            _into = into;
        }
        if (into == null)
            return;
        var found = _mode != OreText.Hidden && Volatile.Read(ref _interest) != null ? _found : Array.Empty<Found>();
        if (found.Length == 0 && Markers.Count == 0)
            return;
        var new_ = found.Where(f => !Markers.ContainsKey(f)).ToList();
        foreach (var gone in Markers.Keys.Except(found).ToList())
        {
            // Less of it than before: the same icon says so, or it would blink.
            if (Same(new_, gone) is { } less)
            {
                new_.Remove(less);
                Markers[less] = Markers[gone];
                Markers.Remove(gone);
                _nextCount = 0;
                continue;
            }
            Ours.Remove(Markers[gone]);
            into.Markers.Remove(Markers[gone]);
            Markers.Remove(gone);
        }
        if (RtsView.Now >= _nextCount)
        {
            _nextCount = RtsView.Now + 0.5;
            foreach (var (f, marker) in Markers)
                if (f.Body.LabelWith(Loose(f.Body)) is var label && marker.Name != label)
                    marker.Name = label;
        }
        foreach (var f in found)
        {
            if (Markers.ContainsKey(f) || !Configs(out var hud, out var markers))
                continue;
            var marker = new GPSMarker(hud.OreDepositGPSType, f.Body.LabelWith(Loose(f.Body)), "", f.Body.Center, hud.GetVoxelMaterialMarker(f.Material)?.Icon ?? markers.DefaultIcon,
                ColorOf(f.Material), alwaysShow: true, hidden: false);
            Markers[f] = marker;
            Ours.Add(marker);
            into.Markers.Add(marker);
        }
    }

    /// <summary>Just before the game draws an icon, or several that are close together.</summary>
    public static void Detail(in MarkerBunch bunch, ref GPSMarkerHelpers.MarkerDrawSettings settings, ref LevelsOfDetail detail)
    {
        bool ore = false;
        for (int i = 0; i < bunch.Markers.Count && !ore; i++)
            ore = Ours.Contains(bunch.Markers[i].Marker);
        if (!ore)
            return;
        settings.MaxNameWidth = 0; // never cut off
        detail = _mode == OreText.Full ? LevelsOfDetail.Full : LevelsOfDetail.Dynamic;
        settings.FocusedBunchMaxMarkers = Math.Max(settings.FocusedBunchMaxMarkers, 8);
    }

    private static bool Configs(out OreDetectorHUDConfiguration hud, out GPSMarkersConfiguration markers)
    {
        markers = null!;
        return Singleton<DefinitionManager>.Instance.TryGetConfiguration(out hud!) && Singleton<DefinitionManager>.Instance.TryGetConfiguration(out markers!);
    }

    private static ColorSRGB ColorOf(VoxelMaterialDefinition material) =>
        Configs(out var hud, out var markers) ? hud.GetVoxelMaterialMarker(material)?.Color ?? markers.DefaultColor : new ColorSRGB(1f, 0.8f, 0.4f, 1f);

    // ------------------------------------------------------------------ drills

    private sealed record Searched(Vector3D At, Vector3D PlanetCenter);
    private sealed record Aside(Searched Where, OreBody[] Bodies);
    private static volatile Aside? _aside; // the ground of a station far from the view, as it was then
    private sealed record Station(Vector3D At, string[] Lines);

    private static volatile Searched? _searched; // where the ground is known
    private static volatile Station[] _stations = Array.Empty<Station>(); // replaced as a whole
    private static readonly Dictionary<Entity, Works> Known = new(); // server scene only
    private static double _nextStations;                               // server scene only

    /// <summary>What a placed station gets, or null if it has no drills or the ground below it was never looked at.</summary>
    public static IReadOnlyList<string>? StationOf(ScannedGrid grid)
    {
        if (!GridScanner.Alive(grid.Entity))
            return null;
        Vector3D at = grid.Entity.Data.GetWorldTransform().Position;
        return Array.Find(_stations, s => (s.At - at).LengthSquared() < 0.25)?.Lines;
    }

    /// <summary>A station at work.</summary>
    private sealed class Works
    {
        public Station Said = null!;
        public List<Dig>? Digs;
        public List<DrillHead> Drills = new();
        public Searched? Seen; // the search its deposits were last compared with
        public bool ByHand;
        public Vector3D Foot, Up;
        public double Wide;
        public string Kinds = "";
        public bool Full;
    }

    /// <summary>Server scene: only the server's blocks know how they drill. Stations keep working while nobody looks.</summary>
    private static void Stations(Session server)
    {
        double now = RtsView.Now;
        if (now < _nextStations || !FactoryWorld.IsOurs(server))
            return;
        double passed = _lastStations == 0 ? 0 : Math.Min(now - _lastStations, 5);
        _lastStations = now;
        _nextStations = now + 2;
        foreach (var gone in Known.Keys.Where(e => !GridScanner.Alive(e)).ToList())
            Known.Remove(gone);
        Vector3D? unknown = null;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>().ToArray())
        {
            if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid)
                continue;
            var cubes = new List<CubeBlockDefinition>();
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => cubes.Add(b.Definition), includeSubgrids: false);
            var (blocks, mass) = Designs.Count(cubes);
            blocks.AddRange(Hanging(grid, blocks));
            if (!GridRules.MayMine(blocks) || !GridScanner.Fixed(entity)
                || GridRules.Classify(blocks, mass, true, RtsView.Rules) is not { } category || category.Group != "Mining")
            {
                Known.Remove(entity);
                continue;
            }
            if (!Known.TryGetValue(entity, out var works))
                Known[entity] = works = new Works();
            Work(server, entity, grid, works, category, passed);
            if (works.Digs != null && works.Seen == null)
                unknown ??= works.Said.At;
        }
        _unknown = unknown;
        _stations = Known.Values.Select(w => w.Said).ToArray();
    }

    private static double _lastStations;
    private static Vector3D? _unknown; // a station whose ground was never looked at; server scene only

    private static void Work(Session server, Entity entity, CubeGridComponent grid, Works works, Classification category, double passed)
    {
        var rules = RtsView.Rules;
        Vector3D at = entity.Data.GetWorldTransform().Position;
        var drills = new List<DrillHead>();
        double down = 0;
        int powered = 0;
        grid.VisitAllBlocksWithComponent<DrillComponent>(d =>
        {
            var stands = d.Entity.Data.GetWorldTransform();
            if (DrillOf(d.Entity.GetComposition(), new Place(stands.Position, stands.Orientation)) is not { } drill)
                return;
            drills.Add(drill);
            if (d.Entity.TryGet<PowerableBlockComponent>() is not { } block || block is { Functional: true, Enabled: true, Supplied: true })
                powered++;
        });
        var ground = _searched;
        IReadOnlyList<OreBody> bodies = _bodies;
        // Only until it was really looked at: what was dug up since is still in that one.
        if (_aside is { } far && (ground == null || (at - ground.At).Length() >= Around * 0.8) && (works.Seen == null || ReferenceEquals(works.Seen, far.Where)))
            (ground, bodies) = (far.Where, far.Bodies);
        bool inSight = ground != null && (at - ground.At).Length() < Around * 0.8;
        works.Up = inSight ? Vector3D.Normalize(at - ground!.PlanetCenter) : works.Up == default ? UpAt(server, at) : works.Up;
        Vector3D up = works.Up;
        works.ByHand = drills.Count == 0;
        if (GridScanner.LocalBox(entity) is { } box)
        {
            var stands = ConveyorTool.StandsOf(entity);
            if (works.ByHand)
            {
                works.Foot = stands.Point(FootOf(box));
                drills.Add(DrillHead.ByHand(works.Foot, rules));
            }
            else
                works.Foot = stands.Point(new Vector3D((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, (box.Min.Z + box.Max.Z) / 2));
            // Level with the ground it stands on, below its middle or below its drills.
            Vector3D low = OreMap.Lowest(stands, box, up), under = works.ByHand ? works.Foot : drills[0].At;
            works.Foot = under + up * Vector3D.Dot(low - under, up);
            works.Wide = new Vector3D(box.Max.X - box.Min.X, 0, box.Max.Z - box.Min.Z).Length() / 2;
            if (!works.ByHand)
            {
                down = rules.AutoMiningMetres;
                grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => down += PistonReach(b.Entity.GetComposition()));
                drills = drills.ConvertAll(d => (d with { Down = down }).FromGround(low, up));
            }
        }
        if (works.Digs == null)
            works.Digs = WorldState.MineAt(at)?.Digs.Select(d => new Dig { Name = d.Name, Center = d.Center, Reach = d.Reach }).ToList() ?? new();
        double speed = rules.MiningSpeed * (works.ByHand ? rules.ManualMiningSpeed : 1);
        // Every search is compared once; in between it goes by what it has dug up itself.
        if (inSight && (!ReferenceEquals(works.Seen, ground) || works.Drills.Count != drills.Count))
        {
            int before = works.Digs.Count;
            works.Digs = Mining.Assign(drills, works.Digs, bodies, works.Foot, up, speed);
            (works.Seen, works.Drills) = (ground, drills);
            if (works.Digs.Count != before)
                WorldState.Set(new Mine(at, works.Digs.Select(d => (d.Name, d.Center, d.Reach)).ToArray()));
        }

        string? stands_ = !category.Complete ? "Unfinished: it does not dig" : powered == 0 && !works.ByHand ? "No power: the drills stand still" : null;
        bool holds = true, full = false;
        var lines = new List<string>();
        foreach (var dig in works.Digs)
        {
            if (Mining.RateOf(dig, rules.HalfSpeedDepth) is not { } rate)
                continue;
            double share = works.ByHand ? 1 : (double)powered / drills.Count;
            if (stands_ == null && ItemOf(dig.Name) is { } item)
            {
                holds = Fleet.Containers(grid).Count > 0;
                // With no room left it stops, and the ground stays as it is.
                int tried = holds && works.Full ? Mines.Store(grid, item, 1) : 0;
                if (holds && (!works.Full || tried > 0))
                {
                    dig.Bank -= tried;
                    dig.Wait(rate.PerMinute * share, passed);
                    Mines.Work(server, dig, item, works.Foot, up, works.Wide, shaft: true);
                    int due = Mines.Due(dig), kept = Mines.Store(grid, item, due);
                    dig.Bank += due - kept;
                    works.Full = due > 0 && kept < due;
                }
                full |= works.Full;
            }
            lines.AddRange(OreMap.Lines(Mining.RateOf(dig, rules.HalfSpeedDepth) ?? rate));
        }
        if (lines.Count > 0)
        {
            lines.Add($"Digs {Math.Round(drills.Max(d => d.Down - d.Above + d.Radius))} m down");
            lines.Insert(0, stands_ ?? (!holds ? "It has no container for the ore" : full ? "Its containers are full" : "Digging"));
        }
        else if (inSight)
        {
            lines.AddRange(OreMap.Report(drills, up, bodies, speed, rules.HalfSpeedDepth).Full);
            if (works.Digs.Count > 0 && lines.Count == 1)
                lines[0] = "Everything below it is dug up";
        }
        else if (works.Digs.Count > 0)
            lines.Add("The ground below it is not there yet");
        var said = new Station(at, lines.ToArray());
        string kinds = $"{lines.FirstOrDefault()}|{string.Join(",", works.Digs.Select(d => d.Name))}";
        if (kinds != works.Kinds)
            Log.Write($"Mining station \"{grid.DisplayName}\", {drills.Count} {(works.ByHand ? "crews" : "drills")} ({powered} with power), {down:0} m of pistons: {string.Join(" / ", lines)}");
        (works.Kinds, works.Said) = (kinds, said);
    }

    private static Vector3D UpAt(Session server, Vector3D at) =>
        server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is { } closest ? Vector3D.Normalize(at - closest.Planet.Transform.Position) : new Vector3D(0, 1, 0);

    private static readonly Dictionary<string, Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition> Items = new(); // server scene only

    /// <summary>The item a deposit is called after.</summary>
    public static Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition? ItemOf(string ore)
    {
        if (Items.Count == 0)
            foreach (var kind in Kinds())
                if (Singleton<DefinitionManager>.Instance.GetPostProcessor<VoxelMaterialGameDefinitionPostProcessor>().Get(kind)?.YieldType is { } item)
                    Items[item.DisplayName.EvaluateText()] = item;
        return Items.GetValueOrDefault(ore);
    }

    /// <summary>The middle of the underside of a grid, seen from the grid.</summary>
    public static Vector3D FootOf(BoundingBox box) => new((box.Min.X + box.Max.X) / 2, box.Min.Y, (box.Min.Z + box.Max.Z) / 2);

    /// <summary>How far a piston pushes, in metres. 0 for everything else.</summary>
    public static double PistonReach(EntityCompositeDefinition block) => block.DefsOfType<PistonDefinition>().FirstOrDefault()?.DistanceMax ?? 0;

    /// <summary>Drills and pistons on the pistons of a mining station. Counted by kind like its own blocks, which they are not among.</summary>
    public static List<BlockTally> Hanging(CubeGridComponent grid, IReadOnlyList<BlockTally> own)
    {
        var found = new Dictionary<(string, float), int>();
        if (GridRules.MayMine(own))
        {
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
            {
                string name = (string)b.Definition.UIData.Name ?? "";
                if (GridRules.Digs(name))
                    found[(name, b.Definition.DisplaySize)] = found.GetValueOrDefault((name, b.Definition.DisplaySize)) + 1;
            });
            foreach (var b in own)
                if (found.ContainsKey((b.Name, b.SizeMetres)))
                    found[(b.Name, b.SizeMetres)] -= b.Count;
        }
        return found.Where(f => f.Value > 0).Select(f => new BlockTally(f.Key.Item1, f.Key.Item2, f.Value)).ToList();
    }

    /// <summary>The drill in a block, seen from the block's grid. Null if it is none.</summary>
    public static DrillHead? DrillOf(EntityObjectBuilder block)
    {
        if (!block.Definition.DefsOfType<DrillDefinition>().Any())
            return null;
        var at = block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
        return DrillOf(block.Definition, new Place((Vector3D)at.Position, at.Orientation));
    }

    private static DrillHead? DrillOf(EntityCompositeDefinition block, Place place)
    {
        if (block.DefsOfType<DrillDefinition>().FirstOrDefault() is not { } drill)
            return null;
        Vector3D bite = place.At;
        if (block.DefsOfType<BlockModelComponentDefinition>().FirstOrDefault() is { } model)
            foreach (var dummy in model.Dummies)
                if (dummy.Type == drill.PrimaryActionDummy)
                {
                    bite = place.Point((Vector3D)dummy.Transform.Transform.Position);
                    break;
                }
        var (radius, volume) = drill.PrimaryBrushShape switch
        {
            SphereShapeDefinition s => ((double)s.Radius, 4 / 3.0 * Math.PI * Math.Pow(s.Radius, 3)),
            CapsuleShapeDefinition c => (c.Radius, Math.PI * c.Radius * c.Radius * (c.Height + 4 / 3.0 * c.Radius)),
            _ => (2, 33),
        };
        bool pump = block.DefsOfType<CubeBlockDefinition>().FirstOrDefault() is { } cube && (string)cube.UIData.Name == GridRules.Pump;
        return new DrillHead(bite, radius, volume, drill.PrimaryDrillingTimeModifier, Pump: pump);
    }
}
