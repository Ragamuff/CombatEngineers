using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Collects the conveyor openings of grids and designs for PipeNet.</summary>
internal sealed class Pipes
{
    private static readonly HashSet<Guid> Pipeable = new() { new("29d45e5b-2ddf-4ba5-9031-885260550947"), new("e4203734-4c68-4490-a77e-7e299ad6839d") };
    // The openings of every kind of block, seen from the block. Any thread.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<EntityCompositeDefinition, Opening[]> OfKind = new();

    private readonly List<string> _names = new();
    private readonly List<Opening> _openings = new();

    /// <summary>For a new world: it can have other blocks.</summary>
    public static void Forget() => OfKind.Clear();

    public void Add(string name, EntityCompositeDefinition block, Place at)
    {
        var openings = OfKind.GetOrAdd(block, Read);
        if (openings.Length == 0)
            return;
        foreach (var o in openings)
            _openings.Add(new Opening(_names.Count, at.Point(o.At), at.Direction(o.Out), o.Width));
        _names.Add(name);
    }

    public Links Find() => PipeNet.Of(_names, _openings);

    public IEnumerable<string> Explain() => PipeNet.Explain(_names, _openings);

    /// <summary>The openings of a kind of block, seen from the block.</summary>
    public static Opening[] OpeningsOf(EntityCompositeDefinition block) => OfKind.GetOrAdd(block, Read);

    /// <summary>Liquid openings are a little wider than any of the game's own.</summary>
    public static bool IsLiquid(Opening o) => PipeNet.Liquid(o.Width);

    private static Opening[] Read(EntityCompositeDefinition block)
    {
        if (block.DefsOfType<BlockModelComponentDefinition>().FirstOrDefault() is not { } model)
            return Array.Empty<Opening>();
        var found = model.Dummies.Where(d => Pipeable.Contains(d.Type.Guid)).Select(d =>
        {
            var at = new Place((Vector3D)d.Transform.Transform.Position, d.Transform.Transform.Orientation);
            return new Opening(0, at.At, at.Direction(new Vector3D(0, 0, -1)), d.Scale.X);
        }).ToArray();
        return found;
    }

    public static Links Of(CubeGridComponent grid)
    {
        var pipes = new Pipes();
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            var at = b.Data.Get<RelativeTransform>();
            pipes.Add((string)b.Definition.UIData.Name ?? "", b.Entity.GetComposition(), new Place((Vector3D)at.Position, at.Orientation));
        }, includeSubgrids: false);
        return pipes.Find();
    }
}

/// <summary>Remembers the links of grids. Following all pipes takes a while, so that is only done again when blocks were added or taken away, or after some seconds.</summary>
internal sealed class LinkMemory
{
    private const double Seconds = 10;
    private readonly Dictionary<Entity, (int Blocks, double At, Links Links)> _known = new();

    public Links Of(CubeGridComponent grid, int blocks)
    {
        double now = RtsView.Now;
        if (_known.TryGetValue(grid.Entity, out var was) && was.Blocks == blocks && now - was.At < Seconds)
            return was.Links;
        if (_known.Count > 200)
            foreach (var gone in _known.Keys.Where(e => !GridScanner.Alive(e)).ToList())
                _known.Remove(gone);
        var links = Pipes.Of(grid);
        _known[grid.Entity] = (blocks, now, links);
        return links;
    }

    public void Forget() => _known.Clear();
}
