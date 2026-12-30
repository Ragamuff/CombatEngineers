using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Serialization;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2CombatEngineers.Game;

/// <summary>A block of the design being edited. The builder keeps all its settings and is never changed.</summary>
/// <param name="Grid">The grid it is on, empty for the main one.</param>
internal sealed record EditBlock(Guid Id, EntityObjectBuilder Builder, Entity? Entity, CubeBlockDefinition Cube, Guid Grid = default);

/// <summary>A grid that hangs on a piston, rotor or hinge of the design.</summary>
/// <param name="Frame">The grid itself without its blocks.</param>
/// <param name="At">Seen from the main grid.</param>
internal sealed record EditGrid(Guid Id, EntityObjectBuilder Frame, Entity? Entity, Place At);

/// <summary>Some blocks with everything that hangs on them, not in a design yet. Blocks without a grid go onto the one it is put on, around its cell 0.</summary>
internal sealed record EditPart(IReadOnlyList<Piece> Pieces, IReadOnlyList<EditGrid> Grids)
{
    /// <summary>The blocks that go onto the grid itself.</summary>
    public Piece[] Own { get; } = Pieces.Where(p => EditorSheet.GridOf(p) == Guid.Empty).ToArray();
}

/// <summary>
/// The design in the editor. Never changed: every edit makes a new one, so undo is keeping the old one and
/// any thread may read it.
/// </summary>
/// <param name="SavedAs">Id of the player's own blueprint it was loaded from or saved as.</param>
/// <param name="Frame">The grid itself without its blocks.</param>
/// <param name="Attached">The grids on its pistons, rotors and hinges.</param>
/// <param name="Rest">Anything else that was saved with it. Kept as it is.</param>
/// <param name="Ground">The cell that stands on the middle of the editor's floor.</param>
internal sealed record EditorSheet(string Name, bool Building, string? SavedAs, string? SavedName, EntityObjectBuilder Frame, Entity? FrameEntity,
    IReadOnlyList<EditGrid> Attached, IReadOnlyList<(EntityObjectBuilder Builder, Entity? Entity, bool Root)> Rest, IReadOnlyList<Piece> Pieces, Vector3I Ground)
{
    public const string NoName = "New design";

    public static EditorSheet Empty() => new(NoName, true, null, null, NewFrame(), null, Array.Empty<EditGrid>(),
        Array.Empty<(EntityObjectBuilder, Entity?, bool)>(), Array.Empty<Piece>(), Vector3I.Zero);

    private static EntityObjectBuilder NewFrame() =>
        Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<BlockPlacerEntityComponentDefinition>().First().DefaultPrefabServerGrid.Get();

    /// <summary>Takes the bundle over: it must not be used for anything else afterwards.</summary>
    public static EditorSheet From(EntityBundle bundle, string name, bool? building, string? savedAs)
    {
        var frame = bundle.Builders[0];
        var pieces = new List<Piece>();
        var rest = new List<(EntityObjectBuilder, Entity?, bool)>();
        var mine = new HashSet<EntityObjectBuilder>(ReferenceEqualityComparer.Instance);
        var grids = new List<EditGrid>();
        Take(frame, Guid.Empty);
        Place main = Standing(frame);
        for (int i = 1; i < bundle.Roots; i++)
            if (bundle.Builders[i] is { } root && root.Has<CubeGridComponent>() && root.Has<HierarchyComponent>())
            {
                var grid = new EditGrid(Guid.NewGuid(), root, bundle.Entities[i], main.Inverse * Standing(root));
                Take(root, grid.Id);
                grids.Add(grid);
            }
        Stand(frame, Place.Same);
        for (int i = 1; i < bundle.Builders.Count; i++)
            if (!mine.Contains(bundle.Builders[i]))
                rest.Add((bundle.Builders[i], bundle.Entities[i], i < bundle.Roots));
        var whole = WithTops(new EditPart(pieces, grids));
        var sheet = new EditorSheet(string.IsNullOrWhiteSpace(name) ? NoName : name.Trim(), true, savedAs, savedAs == null ? null : name.Trim(),
            frame, bundle.Entities[0], whole.Grids, rest, whole.Pieces, Vector3I.Zero);
        // The floor where it was when saved, so what was below it still is.
        if (sheet.Around() is { } box)
            sheet = sheet with { Ground = new Vector3I((box.Min.X + box.Max.X) / 2, box.Min.Y + (int)Math.Round(Designs.UnderOf(savedAs) / CubeGridCoords.GridToLocal(new Vector3I(1, 0, 0)).X), (box.Min.Z + box.Max.Z) / 2) };
        return sheet with { Building = building ?? !GridRules.CanMove(Designs.Count(sheet.Cubes()).Blocks) };

        void Take(EntityObjectBuilder grid, Guid id)
        {
            mine.Add(grid);
            var children = grid.OB<HierarchyComponent, HierarchyComponentObjectBuilder>().Children;
            for (int c = 0; c < children.Count; c++)
            {
                var child = children[c];
                int i = bundle.IndexOf(child);
                var entity = i < 0 ? null : bundle.Entities[i];
                if (child.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } cube)
                    continue;
                mine.Add(child);
                pieces.Add(PieceOf(new EditBlock(children.Keys[c], child, entity, cube, id)));
            }
            grid.OB<HierarchyComponent, HierarchyComponentObjectBuilder>().Children = new KeyedList<Guid, EntityObjectBuilder>();
        }
    }

    /// <summary>Where a grid of a bundle stands.</summary>
    public static Place Standing(EntityObjectBuilder grid)
    {
        if (!grid.Has<WorldTransformComponent>())
            return Place.Same;
        var at = grid.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform;
        return new Place(at.Position, at.Orientation);
    }

    private static void Stand(EntityObjectBuilder grid, Place at) =>
        grid.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform = new WorldTransform(at.At, at.Turn);

    public Place PlaceOf(Guid grid) => Attached.FirstOrDefault(g => g.Id == grid)?.At ?? Place.Same;

    /// <summary>Which grids are held together, and by which blocks. Both blocks of a joint are in it.</summary>
    public List<GridLink> Links()
    {
        var links = new List<GridLink>();
        if (Attached.Count == 0)
            return links;
        var on = new Dictionary<Entity, Guid>();
        foreach (var piece in Pieces)
            if (((EditBlock)piece.Source).Entity is { } entity)
                on[entity] = GridOf(piece);
        foreach (var piece in Pieces)
            if (Joints.HeldBy(BuilderOf(piece)) is { } other && on.TryGetValue(other, out var grid) && grid != GridOf(piece))
                links.Add(new GridLink(IdOf(piece), GridOf(piece), grid));
        return links;
    }

    public IEnumerable<CubeBlockDefinition> Cubes() => Pieces.Select(p => ((EditBlock)p.Source).Cube);

    /// <summary>The box around all blocks, in cells of the main grid, or null without blocks.</summary>
    public BoundingBoxI? Around()
    {
        if (Pieces.Count == 0)
            return null;
        return GridTree.Around(Pieces.GroupBy(GridOf).Select(g => (PlaceOf(g.Key), EditorBoard.Around(g.ToArray()))), CubeGridCoords.GridToLocal(new Vector3I(1, 0, 0)).X);
    }

    public EntityBundle ToBundle()
    {
        var frame = Frame.DeepClone();
        frame.OB<CubeGridComponent, CubeGridObjectBuilder>().DisplayName = Name;
        var frames = new Dictionary<Guid, EntityObjectBuilder> { [Guid.Empty] = frame };
        var bundle = new EntityBundle();
        bundle.Add(frame, FrameEntity, isRoot: true);
        foreach (var grid in Attached)
        {
            var own = frames[grid.Id] = grid.Frame.DeepClone();
            Stand(own, grid.At);
            bundle.Add(own, grid.Entity, isRoot: true);
        }
        foreach (var (builder, entity, _) in Rest.Where(r => r.Root))
            bundle.Add(builder, entity, isRoot: true);
        foreach (var piece in Pieces)
        {
            var block = (EditBlock)piece.Source;
            frames[block.Grid].OB<HierarchyComponent, HierarchyComponentObjectBuilder>().Children.Add(block.Id, block.Builder);
            bundle.Add(block.Builder, block.Entity);
        }
        foreach (var (builder, entity, _) in Rest.Where(r => !r.Root))
            bundle.Add(builder, entity);
        return bundle;
    }

    /// <summary>A bundle of only these blocks, to show what is about to be placed.</summary>
    public static EntityBundle Only(EditPart part) => (Empty() with { Pieces = part.Pieces, Attached = part.Grids }).ToBundle();

    public static Guid GridOf(Piece piece) => ((EditBlock)piece.Source).Grid;

    private static Piece OnGrid(Piece piece, Guid grid) => piece with { Source = (EditBlock)piece.Source with { Grid = grid } };

    public static Guid IdOf(Piece piece) => ((EditBlock)piece.Source).Id;

    public static EntityObjectBuilder BuilderOf(Piece piece) => ((EditBlock)piece.Source).Builder;

    /// <summary>With some blocks changed. <paramref name="change"/> gets a copy of each, the old ones stay as they are for undo.</summary>
    public EditorSheet With(Func<Piece, bool> which, Action<EntityObjectBuilder> change) => this with
    {
        Pieces = Pieces.Select(p =>
        {
            if (!which(p))
                return p;
            var block = (EditBlock)p.Source;
            var builder = block.Builder.CloneEOB(new Linked(e => e));
            change(builder);
            return p with { Source = block with { Builder = builder } };
        }).ToArray(),
    };

    // ------------------------------------------------------------------ pistons, rotors, hinges and what hangs on them

    /// <summary>Puts a part onto one of the grids.</summary>
    public EditorSheet Add(EditPart part, Guid grid)
    {
        Place at = PlaceOf(grid);
        return this with
        {
            Pieces = Pieces.Concat(part.Pieces.Select(p => GridOf(p) == Guid.Empty ? OnGrid(p, grid) : p)).ToArray(),
            Attached = part.Grids.Count == 0 ? Attached : Attached.Concat(part.Grids.Select(g => g with { At = at * g.At })).ToArray(),
        };
    }

    /// <summary>Without some blocks and without what only they held. <paramref name="along"/>: how many others went with them.</summary>
    public EditorSheet Without(IReadOnlySet<Guid> blocks, out int along)
    {
        var held = GridTree.Reach(Guid.Empty, Links());
        var left = this with { Pieces = Pieces.Where(p => !blocks.Contains(IdOf(p))).ToArray() };
        var lost = held.Except(GridTree.Reach(Guid.Empty, left.Links())).ToHashSet();
        int before = left.Pieces.Count;
        if (lost.Count > 0)
            left = left with { Pieces = left.Pieces.Where(p => !lost.Contains(GridOf(p))).ToArray() };
        along = before - left.Pieces.Count;
        var used = left.Pieces.Select(GridOf).ToHashSet();
        if (Attached.Any(g => !used.Contains(g.Id)))
            left = left with { Attached = Attached.Where(g => used.Contains(g.Id)).ToArray() };
        // The other half of a joint must not go on looking for what is gone, nor get a new one by itself.
        var there = left.Pieces.Select(p => ((EditBlock)p.Source).Entity).OfType<Entity>().ToHashSet();
        var gone = Pieces.Select(p => ((EditBlock)p.Source).Entity).OfType<Entity>().Where(e => !there.Contains(e)).ToHashSet();
        bool Widowed(Piece p) => Joints.HeldBy(BuilderOf(p)) is { } other && gone.Contains(other);
        return gone.Count == 0 || !left.Pieces.Any(Widowed) ? left : left.With(Widowed, b => Joints.LetGo(b, newTop: false));
    }

    /// <summary>
    /// The chosen blocks with everything that hangs on them, as a part. They have to be on one grid: the one
    /// nearest to the main grid counts, <paramref name="leftOut"/> is how many others were chosen.
    /// </summary>
    public EditPart Part(IReadOnlySet<Guid> chosen, out int leftOut)
    {
        var links = Links();
        var order = GridTree.Reach(Guid.Empty, links);
        var picked = Pieces.Where(p => chosen.Contains(IdOf(p))).ToArray();
        Guid on = picked.Select(GridOf).Distinct().OrderBy(g => order.IndexOf(g) is >= 0 and var i ? i : int.MaxValue).First();
        var hanging = new HashSet<Guid>();
        foreach (var link in links)
            if (link.From == on && chosen.Contains(link.By) && GridTree.Reach(link.To, links, not: on) is var far && (on == Guid.Empty || !far.Contains(Guid.Empty)))
                hanging.UnionWith(far);
        leftOut = picked.Count(p => GridOf(p) != on && !hanging.Contains(GridOf(p)));
        Place back = PlaceOf(on).Inverse;
        return new EditPart(Pieces.Where(p => GridOf(p) == on ? chosen.Contains(IdOf(p)) : hanging.Contains(GridOf(p))).Select(p => GridOf(p) == on ? OnGrid(p, Guid.Empty) : p).ToArray(),
            Attached.Where(g => hanging.Contains(g.Id)).Select(g => g with { At = back * g.At }).ToArray());
    }

    /// <summary>
    /// Changes a setting. If the block is a piston, rotor or hinge that now stands differently, what hangs on
    /// it moves along. Null if that can't be: the far side is also held in another way.
    /// </summary>
    public EditorSheet? Set(Guid id, Action<EntityObjectBuilder> change)
    {
        var changed = With(p => IdOf(p) == id, change);
        if (Pieces.FirstOrDefault(p => IdOf(p) == id) is not { } old || Joints.Head(BuilderOf(old)) is not { } was)
            return changed;
        Place now = Joints.Head(BuilderOf(changed.Pieces.First(p => IdOf(p) == id)))!.Value;
        if (was.IsNear(now))
            return changed;
        var links = Links();
        if (links.Where(l => l.By == id).Select(l => (GridLink?)l).FirstOrDefault() is not { } joint)
            return changed; // nothing on it
        var both = new HashSet<Guid> { id };
        if (((EditBlock)old.Source).Entity is { } entity)
            both.UnionWith(Pieces.Where(p => Joints.HeldBy(BuilderOf(p)) is { } held && ReferenceEquals(held, entity)).Select(IdOf));
        Place grid = PlaceOf(joint.From);
        if (GridTree.Move(Guid.Empty, joint.From, joint.To, links, both, grid * was, grid * now) is not { } move)
            return null;
        return changed with { Attached = Attached.Select(g => move.Grids.Contains(g.Id) ? g with { At = move.By * g.At } : g).ToArray() };
    }

    /// <summary>Puts a new head on a piston, rotor or hinge that has none.</summary>
    public EditorSheet WithTop(Guid id)
    {
        var asked = With(p => IdOf(p) == id, b => Joints.LetGo(b, newTop: true));
        var whole = WithTops(new EditPart(asked.Pieces, Attached));
        return asked with { Pieces = whole.Pieces, Attached = whole.Grids };
    }

    /// <summary>Every piston, rotor and hinge that is to get a head when it is built gets it now.</summary>
    private static EditPart WithTops(EditPart part)
    {
        if (!part.Pieces.Any(p => Joints.WantsTop(BuilderOf(p))))
            return part;
        var pieces = new List<Piece>();
        var grids = part.Grids.ToList();
        foreach (var piece in part.Pieces)
        {
            var block = (EditBlock)piece.Source;
            if (!Joints.WantsTop(block.Builder) || Joints.NewTop(block.Builder) is not { } top || top.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } cube)
            {
                pieces.Add(piece);
                continue;
            }
            var builder = block.Builder.CloneEOB(new Linked(e => e));
            Entity entity = block.Entity ?? EntityAllocator.AllocateStub(), topEntity = EntityAllocator.AllocateStub();
            Joints.Connect(builder, entity, top, topEntity);
            Place on = grids.Find(g => g.Id == block.Grid)?.At ?? Place.Same;
            var grid = new EditGrid(Guid.NewGuid(), NewFrame(), EntityAllocator.AllocateStub(), on * Joints.Head(builder)!.Value * Joints.PivotOf(top).Inverse);
            grids.Add(grid);
            pieces.Add(piece with { Source = block with { Builder = builder, Entity = entity } });
            pieces.Add(PieceOf(new EditBlock(Guid.NewGuid(), top, topEntity, cube, grid.Id)));
        }
        return new EditPart(pieces, grids);
    }

    /// <summary>
    /// Blocks of their own that look like these, turned around cell 0 and then moved. Links between them are
    /// kept (a button that opens a door), also links to other blocks of the design they go into.
    /// </summary>
    public static EditPart Copies(EditPart part, Quaternion turn, Vector3I by, EditorSheet? into) =>
        Copies(part, new Place(CubeGridCoords.GridToLocal(by), turn), into, (_, at) =>
        {
            Vector3 place = turn * at.Position;
            // Back onto the cells: turning leaves tiny errors that would add up from copy to copy.
            place = new Vector3(MathF.Round(place.X * 64) / 64, MathF.Round(place.Y * 64) / 64, MathF.Round(place.Z * 64) / 64);
            return new RelativeTransform(place + CubeGridCoords.GridToLocal(by), Quaternion.Normalize(turn * at.Orientation));
        });

    /// <summary>
    /// The images of blocks in the mirror, as blocks of their own. Like the game does it: how a kind of block has to be turned to look
    /// mirrored stands in its definition. Pistons, rotors and hinges get a new head; what hangs on them has no image.
    /// </summary>
    public static EditPart Images(IReadOnlyList<Piece> pieces, Mirror mirror, Vector3I image, EditorSheet? into) =>
        Copies(new EditPart(pieces, Array.Empty<EditGrid>()), Place.Same, into, (piece, _) => StandsMirrored(piece, mirror, image));

    /// <summary>The cells the image of a block will fill.</summary>
    public static Piece ImageOf(Piece piece, Mirror mirror, Vector3I image) =>
        new(piece.Source, CellsOf(((EditBlock)piece.Source).Cube, StandsMirrored(piece, mirror, image)), Array.Empty<Mount>());

    private static RelativeTransform StandsMirrored(Piece piece, Mirror mirror, Vector3I image)
    {
        var cube = ((EditBlock)piece.Source).Cube;
        var turn = Quaternion.Normalize(Mirror.Flip(TurnOf(piece) * SymmetryOf(cube).GetRotationToMirror(image).GetQuaternion(), image));
        var box = new Piece("", CellsOf(cube, new RelativeTransform(Vector3.Zero, turn)), Array.Empty<Mount>()).Bounds;
        return new RelativeTransform(CubeGridCoords.GridToLocal(mirror.Flip(piece.Bounds, image).Min - box.Min), turn);
    }

    private static PlacementDefinition.BlockSymmetriesDefinition SymmetryOf(CubeBlockDefinition cube) =>
        cube.PlacerDefinition?.OverrideSymmetries ?? Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>().DefaultBlockSymmetry;

    /// <param name="moved">Where the grids that come along go.</param>
    /// <param name="stands">Where a block on the grid itself goes.</param>
    private static EditPart Copies(EditPart part, Place moved, EditorSheet? into, Func<Piece, RelativeTransform, RelativeTransform> stands)
    {
        var own = new Dictionary<Entity, Entity>();
        foreach (var entity in part.Pieces.Select(p => ((EditBlock)p.Source).Entity).Concat(part.Grids.Select(g => g.Entity)))
            if (entity != null)
                own[entity] = EntityAllocator.AllocateStub();
        var ids = part.Grids.ToDictionary(g => g.Id, _ => Guid.NewGuid());
        var grids = part.Grids.Select(g => new EditGrid(ids[g.Id], g.Frame, g.Entity == null ? null : own[g.Entity], moved * g.At)).ToArray();
        var known = new HashSet<Entity>();
        if (into != null)
        {
            if (into.FrameEntity != null)
                known.Add(into.FrameEntity);
            known.UnionWith(into.Attached.Select(g => g.Entity).OfType<Entity>());
            known.UnionWith(into.Rest.Select(r => r.Entity).OfType<Entity>());
            known.UnionWith(into.Pieces.Select(p => ((EditBlock)p.Source).Entity).OfType<Entity>());
        }
        var links = new Linked(e => own.TryGetValue(e, out var copy) ? copy : known.Contains(e) ? e : null);
        return WithTops(new EditPart(part.Pieces.Select(piece =>
        {
            var block = (EditBlock)piece.Source;
            var builder = block.Builder.CloneEOB(links);
            if (block.Grid == Guid.Empty)
            {
                ref var at = ref builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
                at = stands(piece, at);
            }
            // What belongs to the original only: a head that isn't copied with it, who sits in it, what it holds on to.
            if (Joints.HeldBy(block.Builder) is { } other && !own.ContainsKey(other))
                Joints.LetGo(builder, newTop: true);
            if (BlockSettings.Find<SeatObjectBuilder>(builder) is { } seat)
                seat.Pilot = null;
            if (BlockSettings.Find<MagneticBlockObjectBuilder>(builder) is { } magnet)
                magnet.LockedEntity = magnet.ReadyToLockEntity = null;
            return PieceOf(new EditBlock(Guid.NewGuid(), builder, block.Entity == null ? null : own[block.Entity], block.Cube, block.Grid == Guid.Empty ? Guid.Empty : ids[block.Grid]));
        }).ToArray(), grids));
    }

    /// <summary>Decides what the links to other blocks become in a copy.</summary>
    private sealed class Linked : IEntityCloningContext, ISingleKeyService<IEntityCloningContext>
    {
        private readonly Func<Entity, Entity?> _of;
        public Linked(Func<Entity, Entity?> of) => _of = of;
        public Entity Clone(Entity entity) => _of(entity)!;
    }

    /// <summary>A new block standing at cell 0, turned as asked. A piston, rotor or hinge comes with its head.</summary>
    public static EditPart NewPart(EntityCompositeDefinition kind, CubeBlockDefinition cube, Quaternion turn, Vector3 at = default)
    {
        var builder = Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>().GetDefaultOBFor(kind);
        builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = new RelativeTransform(at, turn);
        builder.OB<CubeBlockComponent, CubeBlockObjectBuilder>().Color = FirstPaint((string)cube.UIData.Name ?? "");
        return WithTops(new EditPart(new[] { PieceOf(new EditBlock(Guid.NewGuid(), builder, null, cube)) }, Array.Empty<EditGrid>()));
    }

    /// <summary>Blue for liquids, yellow for conveyors of solid things, grey for everything else. It can be painted over.</summary>
    private static ColorHSV FirstPaint(string block) =>
        block.StartsWith("Liquid", StringComparison.Ordinal) ? ConveyorTool.LiquidPaint
        : block.StartsWith("Conveyor", StringComparison.Ordinal) || block is "Connector" or GridRules.ContainerBlock ? ConveyorTool.SolidPaint : new ColorHSV(0f, 0f, 0.55f, 1f);

    public static Quaternion TurnOf(Piece piece) =>
        ((EditBlock)piece.Source).Builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform.Orientation;

    private static BoundingBoxI[] CellsOf(CubeBlockDefinition cube, RelativeTransform at)
    {
        var toGrid = CubeGridCoords.MakeBlockToGridMatrix(at);
        var cells = cube.OccupiedGridCellsGroups.Select(g => BoundingBoxI.TransformMaxInclusive(g, toGrid)).ToArray();
        return cells.Length > 0 ? cells : new[] { cube.ComputeBlockBoundsAndRotation(at).Bounds };
    }

    private static Piece PieceOf(EditBlock block)
    {
        var at = block.Builder.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
        var toGrid = CubeGridCoords.MakeBlockToGridMatrix(at);
        var cells = CellsOf(block.Cube, at);
        var mounts = new List<Mount>();
        foreach (var side in block.Cube.MountPointsGroupsPerDirection)
        {
            Vector3I outward = Vector3I.Round(at.Orientation * (Vector3)side.Key.GetIntVector());
            foreach (var group in side.Value)
                mounts.Add(new Mount(BoundingBoxI.TransformMaxInclusive(group.GroupBoundingBox, toGrid), outward));
        }
        return new Piece(block, cells, mounts);
    }
}
