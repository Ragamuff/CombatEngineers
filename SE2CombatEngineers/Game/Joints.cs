using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Pistons, rotors and hinges as they are saved: where the head stands for how far the joint is out or turned.
/// The same sums as the game's own when it puts a head on.
/// </summary>
internal static class Joints
{
    private static MechanicalBlockConfiguration? _config;
    // The physics decide which way round counts as plus, so it is measured on designs whose hinges are turned.
    private static int _votes;

    private static float Sign => Volatile.Read(ref _votes) < 0 ? -1 : 1;

    public static bool IsTopped(EntityObjectBuilder block) => BlockSettings.Find<ToppedMechanicalBlockObjectBuilder>(block) != null;

    /// <summary>The other half of the joint, if it has one.</summary>
    public static Entity? HeldBy(EntityObjectBuilder block) => BlockSettings.Find<MechanicalBlockObjectBuilder>(block)?.ConnectedEntity;

    public static bool WantsTop(EntityObjectBuilder block) =>
        BlockSettings.Find<ToppedMechanicalBlockObjectBuilder>(block) is { ConnectedEntity: null, AttachSpawnTopOnSpawn: true };

    /// <summary>Forgets the other half. A piston goes back in and a hinge straight, as there is nothing left to hold.</summary>
    public static void LetGo(EntityObjectBuilder block, bool newTop)
    {
        if (BlockSettings.Find<MechanicalBlockObjectBuilder>(block) is { } joint)
            joint.ConnectedEntity = null;
        if (BlockSettings.Find<ToppedMechanicalBlockObjectBuilder>(block) is { } topped)
            topped.AttachSpawnTopOnSpawn = newTop;
        if (BlockSettings.Find<PistonObjectBuilder>(block) is { } piston)
            piston.CurrentPosition = 0;
        if (BlockSettings.Find<HingeObjectBuilder>(block) is { } hinge)
            hinge.Angle = 0;
    }

    /// <summary>The head that belongs on this block, at cell 0 of a grid of its own. Null if it has none.</summary>
    public static EntityObjectBuilder? NewTop(EntityObjectBuilder block)
    {
        var top = block.Definition.DefsOfType<ToppedMechanicalBlockDefinition>().FirstOrDefault()?.TopPrefab?.Get();
        if (top == null)
            return null;
        top.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = RelativeTransform.Identity;
        top.OB<CubeBlockComponent, CubeBlockObjectBuilder>().Color = block.OB<CubeBlockComponent, CubeBlockObjectBuilder>().Color;
        return top;
    }

    public static void Connect(EntityObjectBuilder block, Entity entity, EntityObjectBuilder top, Entity topEntity)
    {
        BlockSettings.Find<MechanicalBlockObjectBuilder>(block)!.ConnectedEntity = topEntity;
        BlockSettings.Find<MechanicalBlockObjectBuilder>(top)!.ConnectedEntity = entity;
    }

    /// <summary>Where the pivot of this block is on its grid.</summary>
    public static Place PivotOf(EntityObjectBuilder block)
    {
        var at = block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
        var place = new Place((Vector3D)at.Position, at.Orientation);
        _config ??= Singleton<DefinitionManager>.Instance.GetConfiguration<MechanicalBlockConfiguration>();
        if (block.Definition.DefsOfType<BlockModelComponentDefinition>().FirstOrDefault() is { } model)
            foreach (var dummy in model.Dummies)
                if (_config.PivotDummies.Contains(dummy.Type))
                    return place * new Place((Vector3D)dummy.Transform.Transform.Position, Quaternion.Normalize(dummy.Transform.Transform.Orientation));
        return place;
    }

    /// <summary>Where the pivot of the head has to be, on the grid of this block. Null if it isn't a piston, rotor or hinge.</summary>
    public static Place? Head(EntityObjectBuilder block)
    {
        if (BlockSettings.Find<PistonObjectBuilder>(block) is { } piston)
            return GridTree.Extended(PivotOf(block), piston.CurrentPosition);
        if (BlockSettings.Find<HingeObjectBuilder>(block) is { } hinge)
            return GridTree.Turned(PivotOf(block), hinge.VerticalOffset, hinge.Angle * Sign);
        return IsTopped(block) ? PivotOf(block) : null;
    }

    /// <summary>Any thread. Compares the saved angles with how the heads really stand.</summary>
    public static void Learn(IReadOnlyList<(EntityObjectBuilder Block, Entity? Entity, Place Grid)> blocks)
    {
        Dictionary<Entity, (EntityObjectBuilder Block, Place Grid)>? by = null;
        foreach (var (block, _, grid) in blocks)
        {
            if (BlockSettings.Find<HingeObjectBuilder>(block) is not { ConnectedEntity: { } other } hinge)
                continue;
            if (by == null)
            {
                by = new();
                foreach (var b in blocks)
                    if (b.Entity != null)
                        by[b.Entity] = (b.Block, b.Grid);
            }
            if (!by.TryGetValue(other, out var top))
                continue;
            Place pivot = grid * PivotOf(block), head = top.Grid * PivotOf(top.Block);
            float angle = GridTree.AngleOf(pivot, head), saved = MathF.IEEERemainder(hinge.Angle, 2 * MathF.PI);
            // Straight ones and half turns look the same both ways.
            if (MathF.Abs(saved) is < 0.03f or > 3.1f)
                continue;
            bool same = MathF.Abs(MathF.IEEERemainder(angle - saved, 2 * MathF.PI)) < 0.03f, opposite = MathF.Abs(MathF.IEEERemainder(angle + saved, 2 * MathF.PI)) < 0.03f;
            Log.Write(FormattableString.Invariant($"Hinge or rotor: saved at {saved * 57.2958f:0.0} degrees, stands at {angle * 57.2958f:0.0}, {(head.At - pivot.At).Length():0.000} m from its pivot."));
            if (same != opposite)
                Interlocked.Add(ref _votes, same ? 1 : -1);
        }
    }
}
