using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using SE2Core;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>What somebody, or a craft, has ground off and carries until it is in a storage. Server thread.</summary>
internal sealed class Loot
{
    private readonly Dictionary<ItemDefinition, int> _loose = new(); // found no room yet
    private readonly Dictionary<ItemDefinition, int> _held = new();  // in their bag or containers
    private readonly Dictionary<ItemDefinition, int> _falling = new(); // to be dropped on the ground
    private double _droppedAt = double.MinValue;
    private const double DropEvery = 4; // seconds: one heap at a time, not a piece per stroke

    /// <summary>Their bag is full and there is no storage with room for it, so what doesn't fit in falls to the ground, as in the game.</summary>
    public bool Lost;

    /// <summary>Pieces on them.</summary>
    public int Carried => _held.Values.Sum();

    public void Add(ItemDefinition item, int amount)
    {
        if (amount > 0)
            _loose[item] = _loose.GetValueOrDefault(item) + amount;
    }

    /// <summary>Dug up and in their bag already.</summary>
    /// <param name="all">So much of it they have on them now, <paramref name="more"/>: of which is new.</param>
    public void Dug(ItemDefinition ore, int all, int more) => _held[ore] = Math.Min(all, _held.GetValueOrDefault(ore) + more);

    /// <summary>They are full: all goods on them are to go to a storage, also what they took from somewhere before.</summary>
    public void Own(IEnumerable<InventoryComponent> bags, Func<ItemDefinition, bool> keep)
    {
        _held.Clear();
        foreach (var bag in bags)
            foreach (var stack in bag.Items.ToArray())
                if (Goods(stack.Definition) && !keep(stack.Definition) && (int)(double)stack.Amount is > 0 and var has)
                    _held[stack.Definition] = _held.GetValueOrDefault(stack.Definition) + has;
    }

    /// <summary>Puts what was ground off into these.</summary>
    /// <param name="at">Where what doesn't fit in falls, once they are full.</param>
    /// <returns>False when they are full.</returns>
    public bool Stow(IReadOnlyList<InventoryComponent> into, Vector3D at)
    {
        foreach (var (item, amount) in _loose.ToArray())
        {
            int left = amount;
            foreach (var bag in into)
            {
                if (left <= 0)
                    break;
                left -= Math.Max(0, (int)(double)bag.AddItemByDef(item, null, (FixedPoint)left, allowPartial: true));
            }
            if (left < amount)
                _held[item] = _held.GetValueOrDefault(item) + amount - left;
            if (left > 0)
                _loose[item] = left;
            else
                _loose.Remove(item);
        }
        if (_loose.Count == 0)
        {
            Drop(at, now: false);
            return true;
        }
        if (Lost)
        {
            foreach (var (item, amount) in _loose)
                _falling[item] = _falling.GetValueOrDefault(item) + amount;
            _loose.Clear();
            Drop(at, now: false);
        }
        return false;
    }

    /// <summary>Drops what fell off as floating items, a few seconds' worth at a time.</summary>
    public void Drop(Vector3D at, bool now)
    {
        if (_falling.Count == 0 || !now && RtsView.Now - _droppedAt < DropEvery)
            return;
        _droppedAt = RtsView.Now;
        if (Sessions.Server?.TryGet<IFloatingObjectSpawner>() is { } spawner)
        {
            int n = 0;
            foreach (var (item, amount) in _falling)
                try
                {
                    var place = new WorldTransform { Position = at + new Vector3D(0.3 * (n % 3 - 1), 0, 0.3 * (n++ / 3 % 3 - 1)), Orientation = Quaternion.Identity };
                    spawner.SpawnItem(new IFloatingObjectSpawner.Parameters(new ItemStack(item, (FixedPoint)amount), place));
                }
                catch (Exception ex)
                {
                    Log.Write($"Could not drop {amount} {item.Guid}: {ex.Message}");
                }
        }
        _falling.Clear();
    }

    /// <summary>What can be put away or taken: ore, ingots and parts, not tools and weapons.</summary>
    public static bool Goods(ItemDefinition item) => (item.Type & (ItemTypes.Ore | ItemTypes.Material | ItemTypes.Component)) != 0;

    /// <summary>Puts all goods they have on them into the containers of a building, also what they did not grind off themselves.</summary>
    /// <returns>How many pieces found room.</returns>
    public int UnloadAll(IReadOnlyList<InventoryComponent> from, CubeGridComponent storage, Func<ItemDefinition, bool> keep)
    {
        int brought = 0;
        foreach (var bag in from)
            foreach (var stack in bag.Items.ToArray())
            {
                int has = (int)(double)stack.Amount;
                if (!Goods(stack.Definition) || keep(stack.Definition) || has <= 0)
                    continue;
                int kept = Mines.Store(storage, stack.Definition, has);
                if (kept > 0)
                    bag.RemoveItemByDef(stack.Definition, (FixedPoint)kept);
                brought += kept;
            }
        foreach (var item in _held.Keys.ToList())
            if (from.Sum(b => (int)(double)b.CountItem(item)) is var left && left <= 0)
                _held.Remove(item);
            else
                _held[item] = Math.Min(_held[item], left);
        if (_held.Count == 0)
            Lost = false;
        return brought;
    }

    /// <summary>Takes goods out of the containers of a building into their bags, as much as fits in.</summary>
    /// <returns>How many pieces they took.</returns>
    /// <param name="only">Just this, or null for all goods.</param>
    public static int Take(IReadOnlyList<InventoryComponent> from, IReadOnlyList<InventoryComponent> into, ItemDefinition? only = null)
    {
        int taken = 0;
        foreach (var container in from)
            foreach (var stack in container.Items.ToArray())
            {
                int has = (int)(double)stack.Amount;
                if (!Goods(stack.Definition) || only != null && stack.Definition.Guid != only.Guid || has <= 0)
                    continue;
                foreach (var bag in into)
                {
                    int added = Math.Min(has, Math.Max(0, (int)(double)bag.AddItemByDef(stack.Definition, null, (FixedPoint)has, allowPartial: true)));
                    if (added <= 0)
                        continue;
                    container.RemoveItemByDef(stack.Definition, (FixedPoint)added);
                    (has, taken) = (has - added, taken + added);
                    if (has <= 0)
                        break;
                }
            }
        return taken;
    }

    /// <summary>Puts what was ground off or dug up into the containers of a building, and nothing else they have on them.</summary>
    /// <returns>How many pieces found room.</returns>
    public int Unload(IReadOnlyList<InventoryComponent> from, CubeGridComponent storage)
    {
        int brought = 0;
        foreach (var (item, amount) in _held.ToArray())
        {
            int left = amount, there = 0;
            foreach (var bag in from)
            {
                int has = Math.Min(left, (int)(double)bag.CountItem(item));
                if (has <= 0)
                    continue;
                int kept = Mines.Store(storage, item, has);
                if (kept > 0)
                    bag.RemoveItemByDef(item, (FixedPoint)kept);
                brought += kept;
                left -= kept;
                there += has - kept;
            }
            // Somebody may have taken some of it out in the meantime.
            if (Math.Min(left, there) is > 0 and var rest)
                _held[item] = rest;
            else
                _held.Remove(item);
        }
        return brought;
    }
}
