using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Serialization;
using SE2Core;
using System.Reflection;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The commander's own welder and grinder, outside the command view. Our world is a creative one, where the game welds for nothing;
/// while such a tool works it is told that it is survival, and then does everything itself: stages, parts out of the backpack, parts
/// back when grinding. What the backpack lacks comes from what the player builds with, see Treasury.
/// </summary>
internal static class HandBuilding
{
    private static FieldInfo _rules = null!, _owner = null!, _prefabs = null!, _backpack = null!;
    [ThreadStatic] private static bool _working;               // such a tool is at work on this thread
    [ThreadStatic] private static ItemDefinition? _firstPart;  // of the block it is about to begin, from the base
    private static double _toldAt = double.MinValue;

    public static void Declare(Feature f)
    {
        var tool = typeof(IntegrityToolComponent);
        _rules = f.NeedField(tool, "_gameMode")!;
        _owner = f.NeedField(tool, "_owner")!;
        _backpack = f.NeedField(tool, "_inventory")!;
        _prefabs = f.NeedField(typeof(GameModeSessionComponent), "_prefabs")!;
        f.Postfix(typeof(GameModeSessionComponent), "IsCreative", typeof(HandBuilding), nameof(ToolCreativePostfix), args: new[] { typeof(Entity) });
        f.Postfix(typeof(GameModeSessionComponent), "PrepareForSpawn", typeof(HandBuilding), nameof(NewBlockPostfix));
        f.Prefix(tool, "ApplyChange", typeof(HandBuilding), nameof(WorkPrefix));
        f.Postfix(tool, "ApplyChange", typeof(HandBuilding), nameof(WorkPostfix));
        f.Prefix(tool, "SecureItemForWeld", typeof(HandBuilding), nameof(FirstPartPrefix));
        f.Prefix(tool, "ConsumeItems", typeof(HandBuilding), nameof(ConsumePrefix));
        f.Postfix(tool, "TransferEligibleItemsToPool", typeof(HandBuilding), nameof(PartsPostfix));
    }

    private static void WorkPrefix(IntegrityToolComponent __instance)
    {
        _firstPart = null;
        _working = _rules.GetValue(__instance) is GameModeSessionComponent rules && _owner.GetValue(__instance) is IOwnerProvider owner && FactoryWorld.ByHand(rules, owner.Owner);
    }

    private static void WorkPostfix() => _working = false;

    /// <summary>The tool asks for the whole session, not for a thing: only that answer changes, not the one for blocks that come into being meanwhile.</summary>
    private static void ToolCreativePostfix(Entity contextEntity, ref bool __result)
    {
        if (__result && _working && ReferenceEquals(contextEntity, Sessions.Server?.SessionComponents))
            __result = false;
    }

    /// <summary>
    /// A block begins with its first part, not whole. The game sees to that itself where it asks our IsCreative; it does not when
    /// that small method was built into this one. Doing it twice changes nothing.
    /// </summary>
    private static void NewBlockPostfix(GameModeSessionComponent __instance, IdentityId owner, IAccessible? entities)
    {
        if (entities == null || !FactoryWorld.ByHand(__instance, owner))
            return;
        SurvivalClearing.RunOn((DefaultPrefabsPostProcessor)_prefabs.GetValue(__instance)!, entities);
        if (entities is EntityBundle bundle)
            foreach (var block in bundle.Builders)
                BlockSettings.EmptyBattery(block);
        else if (entities is EntityObjectBuilder one)
        {
            BlockSettings.EmptyBattery(one);
            if (one.Has<HierarchyComponent>())
                foreach (var block in one.GetChildren())
                    BlockSettings.EmptyBattery(block);
        }
    }

    /// <summary>The first part of a new block, when the backpack has none but the base does.</summary>
    /// <returns>False when that settles it.</returns>
    private static bool FirstPartPrefix(IntegrityToolComponent __instance, CubeBlockComponent? block, ItemDefinition requiredItem, ref (bool Ready, bool Crafting, bool Blocked) __result)
    {
        if (!_working || block != null)
            return true;
        _firstPart = null;
        if (((IInventoryAdapter)_backpack.GetValue(__instance)!).Inventory.CountItem(requiredItem) >= 1 || !DebugMenu.Free && Treasury.InStock(requiredItem.Guid) < 1)
            return true;
        _firstPart = requiredItem; // taken once the block is there
        __result = (true, false, false);
        return false;
    }

    private static void ConsumePrefix(CubeBlockComponent? block)
    {
        if (!_working || _firstPart is not { } part || block == null)
            return;
        _firstPart = null;
        Treasury.Take(part.Guid, 1);
        block.AddPrepaidItems(new ItemAmount(part, 1), 1);
    }

    /// <summary>The backpack has given what it had: the rest of the block's parts comes from the base, as far as there is any.</summary>
    private static void PartsPostfix(CubeBlockComponent block)
    {
        if (!_working)
            return;
        using Buffer<ItemAmount> buffer = default;
        BufferReference<ItemAmount> parts = buffer;
        block.Definition.GetItemsForProgress(parts, block.EffectiveBuildProgress, 1f);
        List<string>? told = null;
        foreach (var part in buffer.ToArray().Where(p => p.Item != null && p.Amount > 0).GroupBy(p => p.Item))
        {
            var needs = part.Aggregate((FixedPoint)0, (sum, p) => sum + p.Amount);
            int lacks = (int)Math.Ceiling((double)(needs - block.CountPrepaidItem(part.Key)));
            if (Treasury.Take(part.Key.Guid, lacks) is not (> 0 and var taken))
                continue;
            block.AddPrepaidItems(new ItemAmount(part.Key, needs), taken);
            (told ??= new()).Add($"{taken} {BlockCatalog.Text(part.Key.DisplayName)}");
        }
        if (told == null || RtsView.Now - Volatile.Read(ref _toldAt) < 5)
            return;
        Volatile.Write(ref _toldAt, RtsView.Now);
        Log.Write($"By hand: {string.Join(", ", told)} from the base for {BlockCatalog.Text(block.Definition.UIData.Name)}.");
    }
}
