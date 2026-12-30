using Keen.VRage.DCS.ObjectBuilders;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Extensions;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Puts whole designs into the world from the command view. The world step works out where the design
/// would stand; spawning the ghost and pasting the grid happen right after the client scene's tick.
/// </summary>
internal static class BuildTool
{
    private static readonly object Gate = new();
    private static Design? _armed;                                   // under Gate
    private static EntityBundle? _bundle;                            // under Gate, of _armed, null while loading
    private static (EntityBundle Bundle, Design Design, WorldTransform At)? _order; // under Gate
    private static bool _undo;                                       // under Gate
    private static readonly List<int> Doings = new();                // under Gate, what can be taken back, the last one last: a building site, or 0 for something of the game
    private static string? _note;                                    // under Gate
    private static double _noteUntil;                                // under Gate
    private static float _yaw;                                       // under Gate
    private static volatile bool _snap = true;
    private static readonly Dictionary<string, int> TipOf = new();   // under Gate

    private static Vector3? _heading;                                // under Gate, taken from the camera when a design is picked

    // After the client tick only.
    private static readonly Ghost Ghost = new(solid: false, loadGround: true);

    private static string[] _mining = Array.Empty<string>(), _miningStats = Array.Empty<string>(); // replaced as a whole
    private static Vector3D[]? _placedMine; // replaced as a whole
    private static (Vector3D At, Quaternion Turn, string Key, IReadOnlyList<OreBody> Bodies)? _minedAt; // world step only

    /// <summary>What the drills of the design in hand would bring up where it stands now, a line for each ore.</summary>
    public static IReadOnlyList<string> Mining => Volatile.Read(ref _mining);

    /// <summary>The same with more detail, for the window at the right.</summary>
    public static IReadOnlyList<string> MiningStats => Volatile.Read(ref _miningStats);

    /// <summary>Where a mining station was just placed, once.</summary>
    public static Vector3D? TakePlacedMine() => Interlocked.Exchange(ref _placedMine, null) is { } at ? at[0] : null;

    /// <summary>Buildings line up with the one next to them.</summary>
    public static bool Snap => _snap;

    public static void SwitchSnap()
    {
        _snap = !_snap;
        Say(_snap ? "Snapping on: buildings line up with the nearest one, on the same cells and turned the same way." : "Snapping off: place freely.", 2.5);
    }

    /// <summary>World step. Something made on the spot is to be built here.</summary>
    public static void Order(EntityBundle bundle, Design design, WorldTransform at)
    {
        lock (Gate) _order = (bundle, design, at);
    }

    public static Design? Armed { get { lock (Gate) return _armed; } }

    /// <summary>One line for the bar: what is wrong, or what just happened.</summary>
    public static string? Note(double now)
    {
        lock (Gate) return now < _noteUntil ? _note : null;
    }

    public static void Say(string text, double seconds = 4)
    {
        lock (Gate)
        {
            _note = text;
            _noteUntil = RtsView.Now + seconds;
        }
    }

    // ------------------------------------------------------------------ any thread

    public static void Arm(Design? design)
    {
        lock (Gate)
        {
            bool same = design != null && design.Key == _armed?.Key;
            _armed = design;
            if (same)
                return;
            Volatile.Write(ref _mining, Array.Empty<string>());
            Volatile.Write(ref _miningStats, Array.Empty<string>());
            _bundle = null;
            Ghost.Hide();
            _yaw = 0;
            _heading = null;
        }
        ConveyorTool.Reset();
        CableTool.Reset();
        if (design is { IsTool: false })
            _ = LoadAsync(design);
    }

    private static async Task LoadAsync(Design design)
    {
        try
        {
            var bundle = await Task.Run(design.Load);
            if (bundle == null)
            {
                Say($"\"{design.Name}\" can't be loaded.");
                lock (Gate) if (_armed?.Key == design.Key) _armed = null;
                return;
            }
            lock (Gate) if (_armed?.Key == design.Key) _bundle = bundle;
        }
        catch (Exception ex)
        {
            Say($"\"{design.Name}\" can't be loaded.");
            Log.Write($"Loading \"{design.Name}\" failed: {ex}");
            lock (Gate) if (_armed?.Key == design.Key) _armed = null;
        }
    }

    private static volatile bool _inLine; // the design in hand is turned like a building next to it

    /// <summary>One press turns a building that is in line with another one by a whole quarter, as it can only stand squarely to it.</summary>
    public static void Turn(int steps)
    {
        lock (Gate) _yaw += steps * GridSnap.Turn(_inLine);
    }

    /// <summary>Any thread. How the player has tipped this design, as a place in SitePlanner.Tips.</summary>
    public static int TipFor(Design design)
    {
        lock (Gate) return TipOf.GetValueOrDefault(design.Key);
    }

    /// <summary>For designs that were saved lying on their side.</summary>
    public static void Tip()
    {
        lock (Gate)
            if (_armed != null)
                TipOf[_armed.Key] = (TipOf.GetValueOrDefault(_armed.Key) + 1) % SitePlanner.Tips.Count;
    }

    /// <summary>Takes back the last thing placed since the view was opened.</summary>
    public static void Undo()
    {
        lock (Gate) _undo = true;
    }

    public static void Close()
    {
        Arm(null);
        lock (Gate)
        {
            _order = null;
            _undo = false;
            Doings.Clear(); // afterwards the game's own undo may hold other things
        }
    }

    // ------------------------------------------------------------------ world step

    /// <summary>Client scene. Finds the place under the mouse, shows it and orders the building on a click.</summary>
    public static void World(UI3DSessionComponent ui, Vector3D origin, Vector3D direction, Vector3 cameraForward, bool overBar, bool click, bool keep, Commander? commander, RuleSettings rules)
    {
        Design? design;
        EntityBundle? bundle;
        float yaw;
        int tip;
        lock (Gate)
        {
            (design, bundle, yaw) = (_armed, _bundle, _yaw);
            tip = design == null ? 0 : TipOf.GetValueOrDefault(design.Key);
        }
        if (design is { Cable: true })
        {
            Ghost.Hide();
            CableTool.World(ui, origin, direction, overBar, click);
            return;
        }
        if (design is { Line: not null } && Sessions.Client is { } client)
        {
            Ghost.Hide();
            ConveyorTool.World(ui, design, client, origin, direction, overBar, click, keep);
            return;
        }
        if (design == null || bundle == null || overBar)
        {
            Ghost.Hide();
            return;
        }

        if (RtsView.SpotUnder(origin, direction) is not { } spot)
        {
            Ghost.Hide();
            if (click)
                Say("Point at the ground.");
            return;
        }
        Vector3 heading;
        lock (Gate) heading = _heading ??= cameraForward;
        Quaternion upright = SitePlanner.Upright(heading, spot.Up, yaw);
        BoundingBox tipped = SitePlanner.Tipped(design.Bounds, SitePlanner.Tips[tip]);
        // The floor of the editor lies on the ground; what was below it goes in.
        if (design.AsBuilding && tip == 0 && design.Under > 0.01)
            tipped = new BoundingBox(new Vector3(tipped.Min.X, tipped.Min.Y + (float)Math.Min(design.Under, tipped.Max.Y - tipped.Min.Y), tipped.Min.Z), tipped.Max);

        // Ground heights under the footprint, measured from the point under the mouse.
        string? problem = null;
        double underside = 0;
        if (design.AsBuilding && GridRules.IsSpaceDock(design.Category) && (spot.OnGround || !RtsView.InSpace(spot.At)))
            problem = "A space dock can only be built in space, away from planets.";
        if (spot.OnGround)
        {
            var heights = new List<double>(9);
            float halfX = (tipped.Max.X - tipped.Min.X) / 2, halfZ = (tipped.Max.Z - tipped.Min.Z) / 2;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                {
                    Vector3D at = spot.At + (Vector3D)(upright * new Vector3(x * halfX, 0, z * halfZ));
                    if (RtsView.NaturalGround(at, spot.Up) is { } ground)
                        heights.Add(Vector3D.Dot(ground - spot.At, (Vector3D)spot.Up));
                }
            if (heights.Count == 0)
                heights.Add(0);
            (underside, bool steep) = SitePlanner.Stand(heights, 2 * Math.Max(halfX, halfZ), design.AsBuilding, rules.MaxSlopeDegrees);
            if (steep)
                problem = "The ground is too steep here.";
        }
        Vector3D foot = spot.At + (Vector3D)spot.Up * underside;
        var next = _snap && design.AsBuilding ? Neighbour(design, foot) : null;
        string? lined = null;
        if (_snap && design.AsBuilding && next == null)
        {
            // Nothing to line up with: then on cells that are the same for everything placed around here.
            upright = GridSnap.Level(upright, spot.Up);
            foot = GridSnap.OnLattice(foot, spot.Up);
            lined = $"On the grid. {RtsView.SnapKey}: place freely.";
        }
        var place = new WorldTransform(SitePlanner.Origin(foot, upright, tipped), upright * SitePlanner.Tips[tip]);
        Entity? docked = null;
        int beside = 0;
        if (next is { } neighbour)
        {
            // Floor to floor: what was below the editor's floor goes into the ground beside the other one too.
            double theirs = Designs.All.FirstOrDefault(d => d.Name == neighbour.Name && d.AsBuilding)?.Under ?? 0;
            var fit = GridSnap.Fit(foot, place.Orientation, Raised(design.Bounds, design.AsBuilding && tip == 0 ? design.Under : 0), design.Ports, spot.Up, neighbour.Stands, Raised(neighbour.Box, theirs), neighbour.Ports, design.Category.Line);
            place = new WorldTransform(fit.At.At, fit.At.Turn);
            docked = fit.Docked ? neighbour.Grid : null;
            beside = fit.Docked ? neighbour.Site : 0;
            lined = $"In line with \"{neighbour.Name}\"" + (fit.Docked ? ", connectors docked." : fit.Opposite ? ", connectors opposite each other." : ".") + $" {RtsView.SnapKey}: place freely.";
        }
        if (!DebugMenu.UnlockAll && Research.Later(design) is { } later)
            problem = $"{later} has to be researched first. The debug menu ({RtsView.DebugKey}) unlocks it.";
        else if ((UnfinishedLock(design) ?? CentreLock(design) ?? WorkersLock(design) ?? Treasury.Lock(design)?.Replace('\n', ' ')) is { } locked)
            problem = locked;

        Mine(design, place, (Vector3D)spot.Up);

        var box = new BoundingBoxD((Vector3D)design.Bounds.Min, (Vector3D)design.Bounds.Max);
        var outline = WorldTransform.TransformOriented(in box, place);
        var body = outline;
        body.HalfExtent = new Vector3D(Math.Max(body.HalfExtent.X - 0.25, 0.1), Math.Max(body.HalfExtent.Y - 0.25, 0.1), Math.Max(body.HalfExtent.Z - 0.25, 0.1));
        if (problem == null)
            foreach (var grid in GridScanner.Grids)
                if (!ReferenceEquals(grid.Entity, docked) && GridScanner.Bounds(grid.Entity) is { } other && body.Intersects(in other))
                {
                    problem = $"\"{grid.Name}\" is in the way.";
                    break;
                }
        _inLine = lined != null;
        if (problem == null && Construction.Blocks(body, beside) is { } planned)
            problem = $"\"{planned}\" is being built there.";
        if (problem == null && commander != null && GridScanner.Bounds(commander.Entity) is { } person && body.Intersects(in person))
            problem = "Your commander is in the way.";

        ui.DrawHighlightOutline(outline, problem == null ? new ColorSRGB(0.4f, 0.95f, 0.45f, 1f) : new ColorSRGB(1f, 0.35f, 0.3f, 1f), 3f, 0.5f);
        lock (Gate)
        {
            if (_armed?.Key != design.Key)
                return; // cancelled meanwhile
            Ghost.Show(bundle, place);
            if (click && problem == null && !design.AsBuilding)
                _order = (bundle, design, place);
        }
        if (click && problem == null && design.AsBuilding)
        {
            // A hologram first; the building itself follows when the work is done.
            if (Construction.Begin(bundle, design, place, (Vector3D)spot.Up, DebugMenu.Renegades, free: DebugMenu.Renegades) is not { } site)
            {
                Say("Too little material.");
                return;
            }
            lock (Gate) Doings.Add(site.Id);
            Say(Construction.Near(site.At, 1, site.Hostile) is { } near && near.Hostile ? $"\"{design.Name}\" is being built." : $"\"{design.Name}\" needs a welder now: somebody or a craft with one. Right click it with them, or press Build.", 6);
        }
        if (problem != null)
            Say(problem, click ? 3 : 0.3);
        else if (lined != null && !click && design.Drills.Count == 0)
            Say(lined, 0.3);
        if (problem != null)
            return;
        if (click && !keep)
            Arm(null);
    }

    /// <summary>Why this design can't be placed or built as it is, or null.</summary>
    public static string? UnfinishedLock(Design design) =>
        DebugMenu.UnlockAll || design.IsTool || design.Category.Complete ? null
        : $"This design is unfinished, so it can't be placed. Finish it in the editor ({RtsView.EditorKey}), or switch on \"Unlock all buildings/units\" in the debug menu ({RtsView.DebugKey}).";

    /// <summary>Why this population centre can't be placed now, or null.</summary>
    public static string? CentreLock(Design design) =>
        DebugMenu.UnlockAll || DebugMenu.Renegades || !Hooks.People.On || design.IsTool || !design.AsBuilding || design.Group != DesignGroups.Population ? null
        : PopulationRules.Locked(GridRules.StageOf(design.Blocks, RtsView.Rules), CentreLife.Stages());

    /// <summary>Why there is nobody to work in this building, or null.</summary>
    public static string? WorkersLock(Design design) =>
        DebugMenu.UnlockAll || DebugMenu.Renegades || !Hooks.Count.On || !design.AsBuilding || !design.Category.Complete || design.Category.Workers == 0 ? null : PopulationRules.TooFew(design.Category.Workers, Economy.Now.Free);

    /// <summary>How far a building looks for another to line up with. Like the game's own grid alignment: then all of them stand on the cells of the first one, near or not.</summary>
    private const double LineUpReach = 2000;

    /// <summary>The building to line up with: the nearest one, for a conveyor the one with the nearest free connector.</summary>
    private static (string Name, Place Stands, BoundingBox Box, IReadOnlyList<Port> Ports, Entity? Grid, int Site)? Neighbour(Design design, Vector3D foot)
    {
        bool line = design.Category.Line;
        (string, Place, BoundingBox, IReadOnlyList<Port>, Entity?, int)? best = null;
        double nearest = line ? 80 : LineUpReach;
        foreach (var grid in GridScanner.Grids)
            if (grid.Category.IsBuilding && SideText.Belongs(grid.Side, DebugMenu.Renegades) && GridScanner.LocalBox(grid.Entity) is { } box)
                Look(grid.Name, ConveyorTool.StandsOf(grid.Entity), box, grid.Ports, grid.Entity, 0);
        foreach (var (site, planned) in Construction.Planned)
            if (site.Hostile == DebugMenu.Renegades)
                Look(site.Name, new Place(site.Place.Position, site.Place.Orientation), planned.Bounds, planned.Ports, null, site.Id);
        return best;

        void Look(string name, Place stands, BoundingBox box, IReadOnlyList<Port> ports, Entity? grid, int site)
        {
            Vector3D seen = stands.Inverse.Point(foot);
            Vector3D off = seen - new Vector3D(Math.Clamp(seen.X, box.Min.X, box.Max.X), Math.Clamp(seen.Y, box.Min.Y, box.Max.Y), Math.Clamp(seen.Z, box.Min.Z, box.Max.Z));
            double distance = off.Length();
            if (line && design.Ports.Count > 0)
                distance = Math.Min(distance + 20, ports.Where(p => p.Free && design.Ports.Any(d => d.Size == p.Size)).Select(p => (p.At - seen).Length()).DefaultIfEmpty(double.MaxValue).Min());
            if (distance < nearest)
                (nearest, best) = (distance, (name, stands, box, ports, grid, site));
        }
    }

    /// <summary>Counts again when the design was moved or the ground is known better.</summary>
    private static void Mine(Design design, WorldTransform place, Vector3D up)
    {
        // Without a drill people dig by hand below its middle.
        bool byHand = design.Drills.Count == 0 && design.AsBuilding && GridRules.ByHand(design.Category);
        if (design.Drills.Count == 0 && !byHand || !Hooks.Ore.On)
        {
            Volatile.Write(ref _mining, Array.Empty<string>());
            Volatile.Write(ref _miningStats, Array.Empty<string>());
            return;
        }
        var bodies = Ores.Bodies;
        if (_minedAt is { } last && last.Key == design.Key && ReferenceEquals(last.Bodies, bodies) && (last.At - place.Position).LengthSquared() < 0.04 && last.Turn == place.Orientation)
            return;
        _minedAt = (place.Position, place.Orientation, design.Key, bodies);
        var stands = new Place(place.Position, place.Orientation);
        var rules = RtsView.Rules;
        var drills = (byHand ? new[] { DrillHead.ByHand(Ores.FootOf(design.Bounds), rules) } : design.Drills).Select(d => d with { At = stands.Point(d.At) }).ToArray();
        if (!byHand)
        {
            Vector3D foot = OreMap.Lowest(stands, design.Bounds, up);
            drills = Array.ConvertAll(drills, d => d.FromGround(foot, up));
        }
        var (brief, full) = OreMap.Report(drills, up, bodies, rules.MiningSpeed * (byHand ? rules.ManualMiningSpeed : 1), rules.HalfSpeedDepth);
        Volatile.Write(ref _mining, brief);
        Volatile.Write(ref _miningStats, full);
    }

    // ------------------------------------------------------------------ after the client tick

    public static void AfterTick(Scene scene)
    {
        Removal.AfterTick(scene);
        if (Sessions.Client is not { } client || !ReferenceEquals(scene, client.Scene))
            return;
        (EntityBundle Bundle, Design Design, WorldTransform At)? order;
        bool undo;
        int last = 0;
        lock (Gate)
        {
            order = _order;
            _order = null;
            undo = _undo;
            _undo = false;
            if (undo && Doings.Count == 0)
            {
                undo = false;
                _note = "Nothing to take back.";
                _noteUntil = RtsView.Now + 3;
            }
            else if (undo)
            {
                last = Doings[^1];
                Doings.RemoveAt(Doings.Count - 1);
            }
        }
        Construction.AfterTick(client);
        try { Ghost.Apply(client); }
        catch (Exception ex)
        {
            // This design can't be shown. Put it away; the others may be fine.
            Log.Write($"No preview for \"{Armed?.Name}\": {ex}");
            Say($"\"{Armed?.Name}\" can't be shown, see the log.");
            Arm(null);
            order = null;
            Ghost.Remove(client);
        }
        if (order is { } o)
            _ = PlacePaidAsync(client, o.Bundle, o.Design, o.At, DebugMenu.Renegades);
        if (undo && last != 0)
            Say(Construction.Cancel(last) ? "The building site is gone." : "It is being finished right now.");
        else if (undo)
            _ = UndoAsync(client);
    }

    /// <summary>The box with its bottom at the editor's floor.</summary>
    private static BoundingBox Raised(BoundingBox box, double under) =>
        under <= 0.01 ? box : new BoundingBox(new Vector3(box.Min.X, box.Min.Y + (float)Math.Min(under, box.Max.Y - box.Min.Y), box.Min.Z), box.Max);

    /// <summary>What is there at once is paid at once: conveyors. For the renegades it costs nothing.</summary>
    private static async Task PlacePaidAsync(Session client, EntityBundle bundle, Design design, WorldTransform at, Team hostile)
    {
        var paid = hostile ? Costs.Nothing : Treasury.Pay(design, hostile: false);
        if (paid == null)
        {
            Say(Treasury.Lock(design)?.Replace('\n', ' ') ?? "Too little material.");
            return;
        }
        if (!await PlaceAsync(client, bundle, design, at, byPlayer: true, hostile))
            Treasury.GiveBack(paid, hostile);
    }

    private static double _heardUntil;

    /// <summary>Any thread. Something of the player is being put down near the camera just now.</summary>
    public static bool HearsPlacing => RtsView.Now < Volatile.Read(ref _heardUntil);

    /// <param name="byPlayer">Then it can be taken back, and is spoken about.</param>
    /// <param name="hostile">For the renegades.</param>
    public static async Task<bool> PlaceAsync(Session client, EntityBundle bundle, Design design, WorldTransform at, bool byPlayer, Team hostile = default)
    {
        bool told = !hostile || DebugMenu.Renegades; // the opponent's troubles are none of the player's
        try
        {
            var args = new BlockPlacerNetworkStories.NewGridArgs { Transform = at, Static = design.AsBuilding };
            var pasted = bundle.CloneBundle();
            // The game's own ships belong to its NPCs.
            foreach (var root in pasted.RootBuilders.ToArray())
                if (root.Has<CubeGridComponent>())
                {
                    root.OB<CubeGridComponent, CubeGridObjectBuilder>().IsTurnedOn = true;
                    // A new building has empty batteries: electricity comes from steam, not with the blueprint.
                    // Its tanks as well; those of a unit are full, that was paid for.
                    if (root.Has<HierarchyComponent>())
                        foreach (var child in root.GetChildren())
                        {
                            BlockSettings.FillTank(child, full: !design.AsBuilding);
                            if (design.AsBuilding)
                                BlockSettings.EmptyBattery(child);
                        }
                }
            OwnershipSessionComponent.ChangeOwnership(pasted, client.Get<ClientPlayersSessionComponent>().LocalPlayerIdentity);
            using var ours = FactoryWorld.Placing();
            bool heard = hostile == RtsView.Mine && RtsView.Hears(at.Position);
            if (heard)
                Volatile.Write(ref _heardUntil, RtsView.Now + 10); // the sound comes while this waits
            var result = await BlockPlacerNetworkStories.PlaceStandalone(client, args, pasted, Vector3I.Zero, Vector3I.Zero,
                new MatrixI(IntegerOrientation.Identity), null, default);
            if (heard)
                Volatile.Write(ref _heardUntil, RtsView.Now + 0.5);
            if (result is not { BlocksBuilt: > 0 })
            {
                if (byPlayer)
                    Say("The game did not place it.");
                Log.Write($"Placing \"{design.Name}\": refused.");
                return false;
            }
            if (byPlayer)
                lock (Gate) Doings.Add(0);
            if (design.AsBuilding)
                Docking.OnPlaced(at.Position);
            else
                Fleet.SwitchOn(at.Position);
            GridScanner.Restart();
            if (hostile)
                Census.GiveTo(at.Position, hostile);
            Census.Soon();
            // The player's window stays as it is when the opponent builds.
            if (told && (design.Drills.Count > 0 || design.AsBuilding && GridRules.ByHand(design.Category)))
                Volatile.Write(ref _placedMine, new[] { at.Position });
            if (byPlayer)
                Say($"Placed \"{design.Name}\".");
            Log.Write($"Placed \"{design.Name}\" ({design.Category.Title}), {design.Blocks.Sum(b => b.Count)} blocks" + (design.Under > 0.01 ? FormattableString.Invariant($", {design.Under:0.##} m of it below the floor, into the ground.") : ", no floor saved."));
            return true;
        }
        catch (Exception ex)
        {
            if (told) Say("Placing failed, see the log.");
            Log.Write($"Placing \"{design.Name}\" failed: {ex}");
            return false;
        }
    }

    /// <summary>Any thread. A population centre got a bigger building. Taking back would hit that one, so there is nothing to take back.</summary>
    public static void OnGrown(Vector3D at, bool select)
    {
        lock (Gate) Doings.RemoveAll(d => d == 0);
        Docking.OnPlaced(at);
        GridScanner.Restart();
        if (select)
            Volatile.Write(ref _placedMine, new[] { at });
    }

    /// <summary>Any thread. A building site became a building: now the game can take that back, as the last thing it did.</summary>
    public static void OnBuilt(int site, bool placed)
    {
        lock (Gate)
            if (Doings.Remove(site) && placed)
                Doings.Add(0);
    }

    /// <summary>World step. Removes a grid with everything on its rotors, pistons and hinges, but not what is docked to it by connectors.</summary>
    public static void Delete(Session client, ScannedGrid grid) => Removal.Ask(client, grid);

    /// <summary>Server thread. The grid is gone; the game can take that back.</summary>
    public static void Removed(string name, string title, int grids)
    {
        lock (Gate) Doings.Add(0);
        GridScanner.Restart();
        Census.Soon();
        Say($"Removed \"{name}\". {RtsView.UndoKey} brings it back.");
        Log.Write($"Removed \"{name}\" ({title}){(grids > 1 ? $" with {grids - 1} parts on rotors, pistons or hinges" : "")}.");
    }

    private static async Task UndoAsync(Session client)
    {
        try
        {
            bool done = await UndoSessionComponent.RequestUndoOperationAsync(client);
            GridScanner.Restart();
            Say(done ? "Taken back." : "It could not be taken back.");
        }
        catch (Exception ex)
        {
            Say("Taking it back failed, see the log.");
            Log.Write($"Undo failed: {ex}");
        }
    }
}