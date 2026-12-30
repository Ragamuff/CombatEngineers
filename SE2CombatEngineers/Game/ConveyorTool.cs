using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Lays a conveyor with two clicks: first on a connector, then on another one or on the ground where it
/// should end. World step only, except Reset and StepBack.
/// </summary>
internal static class ConveyorTool
{
    private static readonly ColorSRGB Yellow = new(1f, 0.8f, 0.15f, 1f), Blue = new(0.25f, 0.6f, 1f, 1f), Red = new(1f, 0.35f, 0.3f, 1f);
    public static readonly ColorHSV SolidPaint = new(0.135f, 0.85f, 0.75f, 1f), LiquidPaint = new(0.59f, 0.85f, 0.7f, 1f);

    private const double Near = 3.5, Shown = 250, Longest = 200;

    private sealed record Start(Entity Grid, Port Port);
    private static volatile Start? _start;

    /// <summary>The two tiles that are always there, once the game's blocks are known.</summary>
    public static IReadOnlyList<Design> Tiles => _tiles ??= new[] { Tile("Cargo conveyor", false), Tile("Liquid conveyor", true) };
    private static IReadOnlyList<Design>? _tiles;

    private static Design Tile(string name, bool liquid)
    {
        var kind = BlockCopies.All[0];
        object? icon = null;
        if (Singleton<DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinition>(kind.Kind, out var found) && found.Blocks.FirstOrDefault() is { } block
            && block.DefsOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition>().FirstOrDefault() is { } cube)
            icon = cube.UIData.Icon;
        return new Design($"tool:{name}", name, Array.Empty<BlockTally>(), 0, true,
            new Classification(liquid ? "Water, oil, steam" : "Solid goods", true, true, Array.Empty<ReasonLine>(), DesignGroups.Logistics, 0, true), default, icon, () => System.Threading.Tasks.Task.FromResult<EntityBundle?>(null)) { Line = liquid };
    }

    public static void Reset() => _start = null;

    /// <summary>Lets go of the first connector. False if there was none.</summary>
    public static bool StepBack()
    {
        bool had = _start != null;
        _start = null;
        return had;
    }

    public static bool Started => _start != null;

    public static void World(UI3DSessionComponent ui, Design tool, Session client, Vector3D origin, Vector3D direction, bool overBar, bool click, bool keep)
    {
        bool liquid = tool.Line == true;
        var color = liquid ? Blue : Yellow;
        var start = _start;
        if (start != null && !GridScanner.Alive(start.Grid))
            start = _start = null;

        // All free connectors of the kind that fits, and the one under the mouse.
        (Entity Grid, Port Own, Port World)? under = null;
        double best = double.MaxValue;
        foreach (var grid in GridScanner.Grids)
        {
            if (!grid.Category.IsBuilding || grid.Ports.Count == 0 || !GridScanner.Alive(grid.Entity))
                continue;
            var stands = StandsOf(grid.Entity);
            if ((stands.At - RtsView.Focus).Length() > Shown + 200)
                continue;
            foreach (var port in grid.Ports)
            {
                if (!port.Free || Ports.IsLiquid(port.Size) != liquid || start != null && (port.Size != start.Port.Size || ReferenceEquals(grid.Entity, start.Grid) && port.At == start.Port.At))
                    continue;
                var world = port.On(stands);
                double along = Vector3D.Dot(world.At - origin, direction), off = (world.At - origin - direction * along).Length();
                if (along <= 0)
                    continue;
                Box(ui, new Place(world.At + world.Out * 0.1, stands.Turn), Width(port.Size) * 1.1, 0.4, color, 2f);
                if (!overBar && off < Math.Max(Near, along * 0.02) && off < best)
                    (best, under) = (off, (grid.Entity, port, world));
            }
        }
        if (under is { } hit)
            Box(ui, new Place(hit.World.At + hit.World.Out * 0.2, StandsOf(hit.Grid).Turn), Width(hit.Own.Size) * 1.5, 0.8, new ColorSRGB(1f, 1f, 1f, 1f), 4f);
        if (overBar)
            return;

        if (start == null)
        {
            if (!click)
                BuildTool.Say(under == null ? $"Click a {(liquid ? "liquid " : "")}connector of a building to start." : "Click to start the conveyor here.", 0.3);
            else if (under is { } chosen)
                _start = new Start(chosen.Grid, chosen.Own);
            else
                BuildTool.Say($"There is no free {(liquid ? "liquid " : "")}connector here.", 3);
            return;
        }

        var from = StandsOf(start.Grid);
        bool large = Ports.IsLarge(start.Port.Size);
        string? problem = null;
        IReadOnlyList<Leg>? legs;
        if (under is { } goal)
        {
            // Seen from the grid it starts at, where the other one has to be on the same cells.
            var end = goal.World.On(from.Inverse);
            Vector3D by = end.At - start.Port.At, cells = new(GridSnap.Lattice(by.X), GridSnap.Lattice(by.Y), GridSnap.Lattice(by.Z)), faces = Axis(end.Out);
            legs = ConveyorLine.Route(cells, start.Port.Out, faces, large);
            if ((by - cells).Length() > 0.08 || Vector3D.Dot(faces, end.Out) < 0.997)
                problem = $"These buildings are not in line. Place them with snapping on ({RtsView.SnapKey}).";
            else if (legs == null)
                problem = "No room for a conveyor between these connectors: one is right in front of the other, or they are too close side by side.";
        }
        else
        {
            if (RtsView.SpotUnder(origin, direction) is not { } spot)
                return;
            legs = ToGround(start.Port, from.Inverse.Point(spot.At), from.Inverse.Direction((Vector3D)spot.Up), large);
        }
        if (legs == null)
        {
            BuildTool.Say(problem ?? "The conveyor can't go there.", click ? 3 : 0.3);
            return;
        }
        double length = legs.Sum(l => l.Length);
        var blocks = problem == null ? ConveyorLine.Build(start.Port.At, legs, large) : null;
        problem ??= blocks == null ? "Too little room for the bends: place the buildings further apart." : length > Longest ? $"Too long: {length:0} of {Longest:0} m." : null;

        Vector3D corner = start.Port.At;
        foreach (var leg in legs)
        {
            Vector3D next = corner + leg.Along * leg.Length;
            Box(ui, from * new Place((corner + next) / 2, Quaternion.Identity), Width(start.Port.Size), leg.Length, problem == null ? color : Red, 3f, leg.Along);
            corner = next;
        }
        if (problem != null)
        {
            BuildTool.Say(problem, click ? 3 : 0.3);
            return;
        }
        var priced = tool with { Cost = Treasury.Of(blocks!.Select(b => BlockCatalog.LineBlock(client, b.Part, liquid, large)?.Cube).OfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition>()) };
        var price = DebugMenu.Renegades ? Costs.Nothing : Treasury.PriceOf(priced, false);
        string cost = price.Count == 0 ? "" : $" It costs {string.Join(", ", Costs.Parts(price, Treasury.NameOf))}.";
        if (price.Count > 0 && Treasury.Have(false) is { } have && Costs.Missing(price, have) is { Count: > 0 } missing)
        {
            BuildTool.Say($"{length:0.#} m. Too little material, still missing: {string.Join(", ", Costs.Parts(missing, Treasury.NameOf))}.", click ? 3 : 0.3);
            return;
        }
        if (!click)
        {
            BuildTool.Say($"{length:0.#} m{(under != null ? ", from connector to connector" : "")}.{cost} Click to build it.", 0.3);
            return;
        }
        if (Bundle(client, tool, blocks!, liquid, large) is not { } made)
        {
            BuildTool.Say("The game has no blocks for this conveyor.", 3);
            return;
        }
        var at = from * new Place(made.Origin, Quaternion.Identity);
        BuildTool.Order(made.Bundle, priced, new WorldTransform(at.At, at.Turn));
        _start = null;
        if (!keep)
            BuildTool.Arm(null);
    }

    /// <summary>Straight ahead as far as the mouse, then at most one bend to the side.</summary>
    private static IReadOnlyList<Leg> ToGround(Port start, Vector3D mouse, Vector3D up, bool large)
    {
        var size = large ? ConveyorLine.Large : ConveyorLine.Small;
        Vector3D by = mouse - start.At;
        by -= up * Vector3D.Dot(by, up);
        double ahead = Math.Round(Vector3D.Dot(by, start.Out) * 2) / 2;
        Vector3D side = default;
        double aside = 0;
        foreach (var axis in GridSnap.Axes)
            if (Math.Abs(Vector3D.Dot((Vector3D)axis, start.Out)) < 0.5 && Vector3D.Dot((Vector3D)axis, by) is var length && length > aside)
                (side, aside) = ((Vector3D)axis, length);
        aside = Math.Round(aside * 2) / 2;
        double least = size.Connector + size.Bend;
        if (aside < least)
            return new[] { new Leg(start.Out, Math.Max(ahead, 2 * size.Connector)) };
        return new[] { new Leg(start.Out, Math.Max(ahead, GridSnap.Lattice(least))), new Leg(side, aside) };
    }

    private static (EntityBundle Bundle, Vector3D Origin)? Bundle(Session client, Design tool, IReadOnlyList<LineBlock> blocks, bool liquid, bool large)
    {
        Vector3D origin = blocks[0].At.At;
        var pieces = new List<Piece>();
        foreach (var block in blocks)
        {
            if (BlockCatalog.LineBlock(client, block.Part, liquid, large) is not { } kind)
                return null;
            pieces.AddRange(EditorSheet.NewPart(kind.Block, kind.Cube, block.At.Turn, (Vector3)(block.At.At - origin)).Pieces);
        }
        return ((EditorSheet.Empty() with { Name = tool.Name, Pieces = pieces }).ToBundle(), origin);
    }

    private static double Width(Guid size) => Ports.IsLarge(size) ? 1.5 : 0.5;

    private static Vector3D Axis(Vector3D v) => (Vector3D)GridSnap.Axes.MaxBy(a => Vector3D.Dot((Vector3D)a, v));

    public static Place StandsOf(Entity grid)
    {
        var at = grid.Data.GetWorldTransform();
        return new Place(at.Position, at.Orientation);
    }

    /// <param name="along">The long side, in the space of <paramref name="at"/>. Without it the box is a cube.</param>
    private static void Box(UI3DSessionComponent ui, Place at, double width, double length, ColorSRGB color, float line, Vector3D? along = null)
    {
        Vector3D half = along is { } a ? new Vector3D(Half(a.X), Half(a.Y), Half(a.Z)) : new Vector3D(width / 2);
        var box = new BoundingBoxD(-half, half);
        ui.DrawHighlightOutline(WorldTransform.TransformOriented(in box, new WorldTransform(at.At, at.Turn)), color, line, 0.6f);
        double Half(double part) => Math.Abs(part) > 0.5 ? length / 2 : width / 2;
    }
}
