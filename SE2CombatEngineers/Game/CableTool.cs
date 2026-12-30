using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Runs cables between power connectors: one click takes the first, every further click connects it to
/// another one, or takes that cable away again if it is there. World step only, except StepBack and Reset.
/// </summary>
internal static class CableTool
{
    private const double Near = 2.5, Shown = 600;
    private static readonly ColorSRGB Amber = new(1f, 0.75f, 0.2f, 1f), White = new(1f, 1f, 1f, 1f), Green = new(0.4f, 0.95f, 0.45f, 1f), Red = new(1f, 0.35f, 0.3f, 1f);

    private sealed record Start(Entity Grid, Vector3D Tip);
    private static volatile Start? _start;
    private static Design? _tile;

    public static bool Started => _start != null;

    public static Design Tile => _tile ??= new Design("tool:Cable", "Cable", Array.Empty<BlockTally>(), 0, true,
        new Classification("Cable tool", true, true, Array.Empty<ReasonLine>(), "Power"), default, Icon(), () => System.Threading.Tasks.Task.FromResult<EntityBundle?>(null)) { Cable = true };

    private static object? Icon() =>
        Singleton<DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinition>(BlockCopies.NewId(new("ae7e1298-44b9-4144-bc83-bc0877c39b17"), "kind"), out var kind)
            ? kind.Blocks.SelectMany(b => b.DefsOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition>()).FirstOrDefault()?.UIData.Icon : null;

    public static void Reset() => _start = null;

    /// <summary>Lets go of the first connector. False if there was none.</summary>
    public static bool StepBack()
    {
        bool had = _start != null;
        _start = null;
        return had;
    }

    public static void World(UI3DSessionComponent ui, Vector3D origin, Vector3D direction, bool overBar, bool click)
    {
        var start = _start;
        if (start != null && !GridScanner.Alive(start.Grid))
            start = _start = null;

        // Every power connector in sight, and the one under the mouse.
        (Entity Grid, Vector3D Tip)? under = null;
        double best = double.MaxValue;
        foreach (var grid in GridScanner.Grids)
        {
            if (!grid.Category.IsBuilding || grid.Side is Side.Hostile or Side.Locals || grid.Tips.Count == 0 || !GridScanner.Alive(grid.Entity))
                continue;
            var stands = ConveyorTool.StandsOf(grid.Entity);
            if ((stands.At - RtsView.Focus).Length() > Shown)
                continue;
            foreach (var own in grid.Tips)
            {
                Vector3D tip = stands.Point(own);
                double along = Vector3D.Dot(tip - origin, direction), off = (tip - origin - direction * along).Length();
                if (along <= 0)
                    continue;
                bool first = start != null && Cable.Near(start.Tip, tip);
                Mark(ui, new Place(tip, stands.Turn), along, first ? White : Amber, first ? 4f : 2f);
                if (!overBar && off < Math.Max(Near, along * 0.025) && off < best)
                    (best, under) = (off, (grid.Entity, tip));
            }
        }
        if (overBar)
            return;

        if (start == null)
        {
            if (under is { } chosen)
            {
                Mark(ui, new Place(chosen.Tip, Quaternion.Identity), (chosen.Tip - origin).Length() * 1.4, White, 4f);
                if (click)
                    _start = new Start(chosen.Grid, chosen.Tip);
                else
                    BuildTool.Say("Click to run cables from this power connector.", 0.3);
            }
            else
                BuildTool.Say(click ? "There is no power connector here." : "Click the power connector of a building to start.", click ? 3 : 0.3);
            return;
        }

        if (under is not { } goal || Cable.Near(goal.Tip, start.Tip))
        {
            Vector3D? mouse = RtsView.SpotUnder(origin, direction) is { } spot ? spot.At : null;
            if (mouse is { } at && (at - start.Tip).Length() < RtsView.Rules.CableMaxMetres * 2)
                CableGrid.Draw(ui, new Cable(start.Tip, at), new ColorSRGB(0.55f, 0.55f, 0.55f, 1f));
            BuildTool.Say(click ? "There is no other power connector here." : "Click another power connector. Right click lets go.", click ? 3 : 0.3);
            return;
        }

        var cable = new Cable(start.Tip, goal.Tip);
        bool there = WorldState.Cables.Any(c => c.Joins(start.Tip, goal.Tip));
        double length = (goal.Tip - start.Tip).Length(), most = RtsView.Rules.CableMaxMetres;
        string? problem = ReferenceEquals(start.Grid, goal.Grid) ? "Both belong to the same building."
            : there ? null : (Taken(start.Grid, start.Tip) ?? Taken(goal.Grid, goal.Tip)) is { } taken ? taken
            : length > most ? $"Too far: {length:0} of {most:0} m. Put a power pole in between." : null;
        if (!there)
            CableGrid.Draw(ui, cable, problem == null ? Green : Red);
        Mark(ui, new Place(goal.Tip, Quaternion.Identity), (goal.Tip - origin).Length() * 1.4, problem != null || there ? Red : Green, 4f);
        if (problem != null)
        {
            BuildTool.Say(problem, click ? 3 : 0.3);
            return;
        }
        var price = !Treasury.On || DebugMenu.Renegades ? Costs.Nothing : Costs.OfCable(length);
        string wire = string.Join(", ", Costs.Parts(price, Treasury.NameOf));
        if (!there && price.Count > 0 && Treasury.Have(false) is { } have && Costs.Missing(price, have) is { Count: > 0 } missing)
        {
            BuildTool.Say($"{length:0} m of cable take {wire}, still missing: {string.Join(", ", Costs.Parts(missing, Treasury.NameOf))}.", click ? 3 : 0.3);
            return;
        }
        if (!click)
        {
            BuildTool.Say(there ? $"Click to take this cable away{(wire == "" ? "" : $" and get {wire} back")}." : $"Click to connect, {length:0} m{(wire == "" ? "" : $", costs {wire}")}.", 0.3);
            return;
        }
        if (there)
            Treasury.GiveBack(price, false);
        else if (Treasury.Pay(price, false) == null)
        {
            BuildTool.Say("The building materials are still being counted.", 3);
            return;
        }
        WorldState.Change(cables => Cable.Switch(cables, start.Tip, goal.Tip).Cables);
        Census.Soon();
        BuildTool.Say(there ? "Cable taken away." : "Connected. Click another one, or the same again to take the cable away.", 3);
    }

    /// <summary>Why no other cable can end here, or null. A building takes one, whatever it has connectors; every connector of a power pole takes several.</summary>
    private static string? Taken(Entity entity, Vector3D tip)
    {
        if (GridScanner.Grids.FirstOrDefault(g => ReferenceEquals(g.Entity, entity)) is not { } grid)
            return null;
        int most = GridRules.Cables(grid.Category.Title, RtsView.Rules);
        bool pole = most > RtsView.Rules.BuildingCables;
        var stands = ConveyorTool.StandsOf(entity);
        if (Cable.At(WorldState.Cables, pole ? new[] { tip } : grid.Tips.Select(t => stands.Point(t)).ToArray()) < most)
            return null;
        return pole ? $"This power pole has its {most} cables already." : $"A {grid.Category.Title.ToLowerInvariant()} takes only {(most == 1 ? "one cable" : $"{most} cables")}. Only power poles take {RtsView.Rules.PoleCables}.";
    }

    /// <param name="away">Distance from the eye: far ones are drawn larger, so they can be seen and hit.</param>
    private static void Mark(UI3DSessionComponent ui, Place at, double away, ColorSRGB color, float line)
    {
        var half = new Vector3D(Math.Max(0.35, away * 0.006));
        var box = new BoundingBoxD(-half, half);
        ui.DrawHighlightOutline(WorldTransform.TransformOriented(in box, new WorldTransform(at.At, at.Turn)), color, line, 0.6f);
    }
}
