using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Finds the faces of connectors, on grids in the world and on designs.</summary>
internal static class Ports
{
    /// <summary>The kind of point in a block's model that says where it docks.</summary>
    private static readonly Guid Pivot = new("b80cb7d1-126f-406e-a1c7-6410109f3c1d");
    private static readonly Guid LiquidSmall = BlockCopies.NewId(BlockCopies.SmallConnector, "liquid"), LiquidLarge = BlockCopies.NewId(BlockCopies.LargeConnector, "liquid");

    public static bool IsLiquid(Guid size) => size == LiquidSmall || size == LiquidLarge;
    public static bool IsLarge(Guid size) => size == BlockCopies.LargeConnector || size == LiquidLarge;

    /// <summary>The connectors of a grid in the world, seen from the grid.</summary>
    public static IReadOnlyList<Port> Of(CubeGridComponent grid)
    {
        List<Port>? found = null;
        grid.VisitAllBlocksWithComponent<ConnectorComponent>(c =>
        {
            var at = c.Data.Get<RelativeTransform>();
            if (Of(c.Entity.GetComposition(), new Place((Vector3D)at.Position, at.Orientation)) is { } port)
                (found ??= new()).Add(port with { Free = !c.IsConnected });
        }, includeSubgrids: false);
        return found ?? (IReadOnlyList<Port>)Array.Empty<Port>();
    }

    /// <summary>The connector in a block of a design, or null.</summary>
    public static Port? Of(EntityObjectBuilder block)
    {
        if (!block.Definition.DefsOfType<ConnectorDefinition>().Any())
            return null;
        var at = block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
        return Of(block.Definition, new Place((Vector3D)at.Position, at.Orientation));
    }

    private static Port? Of(EntityCompositeDefinition block, Place place)
    {
        if (block.DefsOfType<ConnectorDefinition>().FirstOrDefault() is not { } connector || block.DefsOfType<BlockModelComponentDefinition>().FirstOrDefault() is not { } model)
            return null;
        foreach (var dummy in model.Dummies)
            if (dummy.Type.Guid == Pivot)
            {
                var pivot = place * new Place((Vector3D)dummy.Transform.Transform.Position, dummy.Transform.Transform.Orientation);
                Vector3D outward = pivot.Direction(new Vector3D(0, 0, -1));
                return new Port(GridSnap.Face(pivot.At, outward), outward, connector.ConnectorSize!.Guid);
            }
        return null;
    }
}
