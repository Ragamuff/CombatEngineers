using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2CombatEngineers.Game;

/// <summary>Adds up the thrusters of a design by the way they push it, and what its containers hold. Any thread.</summary>
internal sealed class Thrusts
{
    private const float GroundAir = 1; // air density at the ground of a planet, as the game counts it
    private double _up, _down, _left, _right, _forward, _back, _lift, _cargo;
    private bool _any;

    /// <param name="at">Where the block stands, seen from the main grid of the design.</param>
    public void Add(string name, EntityCompositeDefinition block, Place at)
    {
        foreach (var thruster in block.DefsOfType<ThrusterDefinition>())
        {
            var way = Base6Directions.Directions[(int)thruster.ThrustDirection];
            Vector3D push = at.Direction(new Vector3D(way.X, way.Y, way.Z));
            double force = thruster.ThrustPower;
            _any = true;
            // Along the axis it mostly points to: blocks are turned in steps of 90 degrees.
            if (Math.Abs(push.Y) >= Math.Abs(push.X) && Math.Abs(push.Y) >= Math.Abs(push.Z))
            {
                if (push.Y > 0) { _up += force; _lift += force * AtGround(thruster.ThrustClass); }
                else _down += force;
            }
            else if (Math.Abs(push.X) >= Math.Abs(push.Z))
            {
                if (push.X > 0) _right += force; else _left += force;
            }
            else if (push.Z < 0)
                _forward += force; // the game's forward is -Z
            else
                _back += force;
        }
        if (GridRules.IsContainer(name))
            foreach (var inventory in block.DefsOfType<InventoryDefinition>())
                _cargo += (double)inventory.MaxMass;
    }

    /// <summary>Null when it has no thrusters at all: then there is nothing to say about them.</summary>
    public Thrust? Find() => _any ? new Thrust(_up, _down, _left, _right, _forward, _back, _lift, _cargo) : null;

    /// <summary>How much of its force a thruster of this class has at the ground, by the game's own classes.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<StringId, double> Ground = new();

    private static double AtGround(StringId thrustClass) => Ground.GetOrAdd(thrustClass, Read);

    private static double Read(StringId thrustClass)
    {
        try
        {
            foreach (var config in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ThrustClassesConfiguration>())
                if (config.ThrustClasses.TryGetValue(thrustClass, out var data))
                    return data.MaxThrustAirDensity >= data.MinThrustAirDensity
                        ? Math.Clamp((GroundAir - data.MinThrustAirDensity) / (data.MaxThrustAirDensity - data.MinThrustAirDensity), 0f, 1f)
                        : 1f - Math.Clamp((GroundAir - data.MaxThrustAirDensity) / (data.MinThrustAirDensity - data.MaxThrustAirDensity), 0f, 1f);
        }
        catch (Exception)
        {
            // Then by its name below.
        }
        string name = thrustClass.ToString() ?? "";
        return name.Contains("Ion", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
    }
}
