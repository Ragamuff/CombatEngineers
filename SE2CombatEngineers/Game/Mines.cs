using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using VoxelOperationsComponent = Keen.VRage.Voxels.Components.VoxelOperationsComponent;
using Keen.VRage.Voxels.Storage.Operations;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Takes ore out of the real ground, a few small holes at a time, for stations and for people who dig. Server thread.</summary>
internal static class Mines
{
    private const int MostHoles = 8, MostLater = 400; // holes for all together in one go
    private const double Loaded = 400;                // metres around a view or a person where the ground is surely there

    private static int _holes;
    private static double _refilled;

    /// <summary>Everybody together makes so many holes every two seconds, however many dig.</summary>
    private static bool MayDig()
    {
        if (RtsView.Now - _refilled >= 1.9)
            (_refilled, _holes) = (RtsView.Now, MostHoles);
        return _holes > 0;
    }

    /// <summary>Digs until there is as much as should have come up by now, or until it has to wait for the next time.</summary>
    /// <param name="wide">How much ground around the foot goes last.</param>
    /// <param name="shaft">Makes a way down to ore that lies deep.</param>
    public static void Work(Session server, Dig dig, ItemDefinition item, Vector3D foot, Vector3D up, double wide, bool shaft)
    {
        double before = dig.Bank;
        Dig(server, dig, item, foot, up, wide, shaft);
        Ores.Took(dig, dig.Bank - before);
    }

    private static void Dig(Session server, Dig dig, ItemDefinition item, Vector3D foot, Vector3D up, double wide, bool shaft)
    {
        bool near = Near(dig.Center);
        for (int i = 0; near && i < 2 && dig.Later.Count > 0 && MayDig(); i++)
            Hole(server, dig.Later.Dequeue(), item);
        while (dig.Bank < dig.Owed)
        {
            if (dig.Bites.Count == 0)
            {
                if (dig.Rest is not { } rest || Mining.Next(rest, foot, up, wide) is not { } piece)
                    return;
                foreach (var bite in Mining.Split(piece, rest.Spacing, foot))
                    dig.Bites.Enqueue(bite);
                (dig.Piece, dig.Worth) = (piece, rest.Amount / rest.Samples.Length / dig.Bites.Count);
            }
            if (!near)
            {
                // Nobody sees it and the ground may not be there: the hole is made when somebody comes by.
                if (dig.Later.Count < MostLater)
                    dig.Later.Enqueue(dig.Bites.Peek());
                dig.Bites.Dequeue();
                dig.Bank += dig.Worth;
            }
            else
            {
                if (!MayDig())
                    return;
                double down = Vector3D.Dot(foot - dig.Bites.Peek(), up) - Mining.BiteRadius;
                if (shaft && dig.Shaft < down - Mining.ShaftPiece / 2)
                {
                    Shaft(server, foot - up * (dig.Shaft + Mining.ShaftPiece / 2), up);
                    dig.Shaft += Mining.ShaftPiece;
                    continue;
                }
                dig.Bank += Hole(server, dig.Bites.Dequeue(), item);
            }
            if (dig.Bites.Count == 0 && dig.Rest is { } before)
                dig.Rest = Mining.Without(before, dig.Piece);
        }
    }

    /// <summary>Whole pieces that are due now, taken out of the bank. Give back what found no room.</summary>
    public static int Due(Dig dig)
    {
        int due = (int)Math.Floor(Math.Min(dig.Owed, dig.Bank) + 1e-6);
        dig.Owed -= due;
        dig.Bank -= due;
        return due;
    }

    /// <summary>Makes a round hole.</summary>
    /// <returns>How much of the item came out of it.</returns>
    private static double Hole(Session server, Vector3D at, ItemDefinition item)
    {
        _holes--;
        if (Ground(server, at) is not { } ground)
            return 0;
        var mine = new OperationMine();
        ground.Tool.ApplyVoxelOperator(ref mine, new ShapeSphere((float)Mining.BiteRadius), new WorldTransform(at, Quaternion.Identity));
        double cell = Math.Pow(ground.Storage.VoxelSize, 3), got = 0;
        var kinds = Singleton<DefinitionManager>.Instance.GetPostProcessor<VoxelMaterialGameDefinitionPostProcessor>();
        foreach (var (material, count) in mine.Mined)
            if (kinds.Get(material) is { } yields && ReferenceEquals(yields.YieldType, item))
                got += count * cell * yields.YieldAmountPerM;
        return got;
    }

    private static void Shaft(Session server, Vector3D at, Vector3D up)
    {
        _holes--;
        if (Ground(server, at) is not { } ground)
            return;
        var mine = new OperationMine();
        // A bit longer than a piece, so they run into each other.
        ground.Tool.ApplyVoxelOperator(ref mine, new ShapeCapsule((float)(Mining.ShaftPiece + 2 * Mining.ShaftRadius), (float)Mining.ShaftRadius),
            new WorldTransform(at, Quaternion.CreateFromTwoVectors(new Vector3(0, 1, 0), (Vector3)up)));
    }

    private static (VoxelOperationsComponent Tool, VoxelStorageComponentBase Storage)? Ground(Session server, Vector3D at)
    {
        if (server.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is not { } closest || closest.Distance >= closest.Planet.Component.MaxAltimeterRadius)
            return null;
        var planet = closest.Planet.Component.Entity;
        return planet.TryGet<VoxelOperationsComponent>() is { } tool && planet.TryGet<VoxelStorageComponentBase>() is { } storage ? (tool, storage) : null;
    }

    private static bool Near(Vector3D at) => Ores.Interest is { } view && (view - at).Length() < Loaded
        || Army.BodyOf(Army.CommanderId) is { } commander && GridScanner.Alive(commander) && (commander.Data.GetWorldTransform().Position - at).Length() < Loaded;

    /// <summary>
    /// Puts something into the containers of a building. Only when they are full it goes on to where their conveyors lead,
    /// not to just anything that is docked: a smelter next to a water station would swallow all the water.
    /// </summary>
    /// <returns>How much found room.</returns>
    public static int Store(CubeGridComponent grid, ItemDefinition item, int amount)
    {
        int left = amount;
        void Fill(IEnumerable<InventoryComponent> into)
        {
            foreach (var container in into)
            {
                if (left <= 0)
                    return;
                left -= (int)(double)container.AddItemByDef(item, null, (FixedPoint)left, allowPartial: true);
            }
        }

        var own = Economy.Parts(grid).SelectMany(p => Fleet.Inventories(p, GridRules.IsContainer, own: true)).Distinct().ToList();
        Fill(own);
        foreach (var from in own)
        {
            if (left <= 0)
                break;
            var led = new List<InventoryComponent>();
            foreach (var other in SteamPower.Reachable(from, item))
                if (!own.Contains(other) && other.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsContainer((string)block.Definition.UIData.Name ?? ""))
                    led.Add(other);
            Fill(led);
        }
        return amount - Math.Max(left, 0);
    }
}
