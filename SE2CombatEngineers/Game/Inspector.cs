using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Electricity and goods of the one thing that is selected. Only the server side knows them, so the view says
/// what it wants to know about and gets the answer twice a second.
/// </summary>
internal static class Inspector
{
    private const double SecondsBetween = 0.5, Near = 15;

    /// <param name="Key">The grid one sees, or the number of a person.</param>
    private sealed record Question(object Key, int Person, Vector3D At, string Name, bool Goods, bool Loads = false, bool Crafts = false);
    private sealed record Answer(object Key, GridPower Power, IReadOnlyList<Goods>? Goods);

    private static volatile Question? _wanted;
    private static volatile Answer? _known;
    private static double _next; // server thread

    /// <summary>Whether the list of goods is open. Input step, read anywhere.</summary>
    public static volatile bool ShowGoods;

    /// <summary>Client scene, every frame. Null when nothing that can be asked about is selected.</summary>
    public static void Watch(Selectable? selected) => _wanted = selected switch
    {
        ScannedGrid g when GridScanner.Alive(g.Entity) => new(g.Entity, 0, g.Entity.Data.GetWorldTransform().Position, g.Name ?? "", ShowGoods),
        Commander => new(Army.CommanderId, Army.CommanderId, default, "", ShowGoods),
        Trooper t => new(t.Person.Id, t.Person.Id, default, "", ShowGoods),
        _ => null,
    };

    /// <summary>Client scene, every frame while the player chooses what to load there.</summary>
    /// <param name="crafts">Only crafts load it: they also take what people leave alone, like tools.</param>
    public static void WatchLoads(Vector3D at, string name, bool crafts) => _wanted = new((at, name), 0, at, name, true, true, crafts);

    /// <summary>Any thread. What can be loaded there, null while that is not known yet.</summary>
    public static IReadOnlyList<Goods>? LoadsOf(Vector3D at, string name) => _known is { } known && Equals(known.Key, (at, name)) ? known.Goods : null;

    /// <summary>Any thread.</summary>
    public static GridPower? PowerOf(ScannedGrid grid) => _known is { } known && ReferenceEquals(known.Key, grid.Entity) ? known.Power : null;

    /// <summary>Any thread. Null while the list is closed or not known yet.</summary>
    public static IReadOnlyList<Goods>? GoodsOf(Selectable one) => !ShowGoods || _known is not { } known ? null
        : one switch { Commander => known.Key is Army.CommanderId, Trooper t => known.Key is int id && id == t.Person.Id, _ => ReferenceEquals(known.Key, one.Entity) } ? known.Goods : null;

    /// <summary>Server thread, after each tick of the server's scene.</summary>
    public static void AfterTick(Scene scene)
    {
        if (Sessions.Server is not { } server || !ReferenceEquals(scene, server.Scene))
            return;
        if (_wanted is not { } wanted)
        {
            _known = null;
            return;
        }
        // Something else was selected: answer at once.
        if (RtsView.Now < _next && _known is { } last && Equals(last.Key, wanted.Key) && last.Goods != null == wanted.Goods)
            return;
        _next = RtsView.Now + SecondsBetween;
        if (wanted.Person != 0)
        {
            var bags = new List<InventoryComponent>();
            if (wanted.Goods && Army.BodyOf(wanted.Person) is { } body)
                foreach (var bag in body.All<InventoryComponent>())
                    bags.Add(bag);
            _known = new(wanted.Key, default, wanted.Goods ? new[] { Read(bags, _ => true, "Inventory") } : null);
            return;
        }
        if (Find(server, wanted) is not { } grid)
        {
            _known = new(wanted.Key, default, wanted.Goods ? Goods.Apart() : null);
            return;
        }
        if (wanted.Loads)
        {
            // The same containers they take it from.
            var full = Fleet.Containers(grid);
            _known = new(wanted.Key, default, Goods.Apart(Read(full, b => !Wet(b), "Cargo", false, wanted.Crafts), Read(full, Wet, "Liquids", true, wanted.Crafts)));
            return;
        }
        // Only this building's own, not of those docked to it.
        var inside = wanted.Goods ? Economy.Parts(grid).SelectMany(p => Fleet.Inventories(p, own: true)).ToList() : new List<InventoryComponent>();
        _known = new(wanted.Key, Economy.Flow(grid), wanted.Goods ? Goods.Apart(Read(inside, b => Contains(b) && !Wet(b), "Cargo", false), Read(inside, b => Contains(b) && Wet(b), "Liquids", true), Gases(grid)) : null);
    }

    private static bool Wet(InventoryComponent bag) => BlockCopies.Inventories.TryGetValue(bag.Definition.Guid, out var role) && role == BlockRole.Container;

    /// <summary>What is in the tanks for oxygen and hydrogen, in litres.</summary>
    private static Goods Gases(CubeGridComponent grid)
    {
        var items = new List<Good>();
        double held = 0, room = 0;
        foreach (var part in Economy.Parts(grid))
            part.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
            {
                string name = (string)b.Definition.UIData.Name ?? "";
                if (name is GridRules.OxygenTank or GridRules.ShipOxygenTank or GridRules.HydrogenTank or GridRules.ShipHydrogenTank && b.Entity.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent>() is { } tank)
                {
                    items.Add(new Good(name is GridRules.OxygenTank or GridRules.ShipOxygenTank ? "Oxygen" : "Hydrogen", (double)tank.CurrentChargeValue));
                    held += (double)tank.CurrentChargeValue;
                    room += (double)tank.MaxChargeValue;
                }
            }, includeSubgrids: false);
        return Goods.Of(items, held, room, "Gases");
    }

    /// <summary>Machines hold things too, but how full they are says nothing about the room there is.</summary>
    private static bool Contains(InventoryComponent bag) => bag.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsContainer((string)block.Definition.UIData.Name ?? "");

    /// <param name="all">Everything in there can be carried away, not only goods.</param>
    /// <param name="liquid">Only what is liquid, or only what is not; null takes everything.</param>
    private static Goods Read(List<InventoryComponent> bags, Func<InventoryComponent, bool> counts, string name, bool? liquid = null, bool all = false)
    {
        var items = new List<Good>();
        double held = 0, room = 0;
        foreach (var bag in bags)
        {
            foreach (var stack in bag.Items)
                if (liquid == null || liquid == BlockCopies.Liquids.Contains(stack.Definition.Guid))
                    items.Add(new Good(BlockCatalog.Text(stack.Definition.DisplayName), (double)stack.Amount, all || Loot.Goods(stack.Definition) ? stack.Definition.Guid : default));
            if (!counts(bag))
                continue;
            held += (double)bag.Mass.Current;
            room += (double)bag.Mass.Max;
        }
        return Goods.Of(items, held, room, name);
    }

    private static CubeGridComponent? Find(Session server, Question wanted)
    {
        CubeGridComponent? best = null;
        double nearest = wanted.Loads ? 150 : Near; // a craft may have moved on since it was clicked
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!GridScanner.Alive(entity) || entity.TryGet<CubeGridComponent>() is not { GridClosing: false } grid)
                continue;
            double away = (entity.Data.GetWorldTransform().Position - wanted.At).Length();
            if (away < nearest && (grid.DisplayName.ToString() ?? "") == wanted.Name)
                (best, nearest) = (grid, away);
        }
        return best;
    }
}
