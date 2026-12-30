using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Detectors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lights;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Sound;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Something about a block that can be changed in the editor. Set only gets builders that belong to nobody else yet.</summary>
internal abstract record BlockSetting(string Name);

internal sealed record NumberSetting(string Name, float Min, float Max, float Step, float Value, Func<float, string> Show, Action<EntityObjectBuilder, float> Set) : BlockSetting(Name);

internal sealed record SwitchSetting(string Name, bool Value, Action<EntityObjectBuilder, bool> Set) : BlockSetting(Name);

internal sealed record ChoiceSetting(string Name, IReadOnlyList<string> Options, int Value, Action<EntityObjectBuilder, int> Set) : BlockSetting(Name);

/// <summary>Only to be read.</summary>
internal sealed record InfoSetting(string Name, string Value) : BlockSetting(Name);

internal sealed record ColorSetting(string Name, ColorHSV Value, Action<EntityObjectBuilder, ColorHSV> Set) : BlockSetting(Name);

/// <summary>
/// The settings of the game's own control panel that a design can keep, with the limits the game has for
/// each kind of block. What only exists while a block is running (is the door open, is it aligned) is not here.
/// </summary>
internal static class BlockSettings
{
    private const float PerMinute = 30 / MathF.PI, Degrees = 180 / MathF.PI, OneG = 9.80665f;

    public static string? NameOf(EntityObjectBuilder block) =>
        Find<FunctionalBlockObjectBuilder>(block) is { } ob ? ob.DisplayName.EvaluateText() : null;

    public static bool CanName(EntityObjectBuilder block) => Find<FunctionalBlockObjectBuilder>(block) != null;

    public static void Rename(EntityObjectBuilder block, string name) => Find<FunctionalBlockObjectBuilder>(block)!.DisplayName = name;

    public static List<BlockSetting> Of(EntityObjectBuilder block)
    {
        var list = new List<BlockSetting>();
        var kind = block.Definition;

        if (Find<PowerableBlockObjectBuilder>(block) is { } power)
            Switch<PowerableBlockObjectBuilder>("Turned on", power.Enabled, (o, v) => o.Enabled = v);

        if (Find<AutoTargetingComponentObjectBuilder>(block) is { } aims && kind.DefsOfType<AutoTargetingDefinition>().FirstOrDefault() is { } turret)
        {
            var kinds = turret.TargetableCategories.Where(c => c != null).ToList();
            list.Add(new ChoiceSetting("Which blocks it shoots at", kinds.Select(c => BlockCatalog.Text(c.Name)).Prepend("Any").ToArray(), kinds.FindIndex(c => c.Guid == aims.TargetCategory?.Guid) + 1,
                (b, v) => Find<AutoTargetingComponentObjectBuilder>(b)!.TargetCategory = v == 0 ? null : kinds[v - 1]));
            list.Add(new InfoSetting("Reach", FormattableString.Invariant($"{turret.MaxEngagementRange:0} m")));
            list.Add(new InfoSetting("Turns", FormattableString.Invariant($"{turret.AzimuthSpeed:0}° in a second")));
            list.Add(new InfoSetting("Tilts", FormattableString.Invariant($"{turret.ElevationSpeed:0}° in a second")));
            list.Add(new InfoSetting("Up and down", FormattableString.Invariant($"{turret.MinElevation:0}° to {turret.MaxElevation:0}°")));
            list.Add(new InfoSetting("Looks for targets", FormattableString.Invariant($"every {turret.TargetCheckDelay.TotalSeconds:0.##} s")));
        }

        if (Find<PistonObjectBuilder>(block) is { } piston && kind.DefsOfType<PistonDefinition>().FirstOrDefault() is { } pistonKind)
        {
            float min = pistonKind.DistanceMin, max = pistonKind.DistanceMax;
            Number<PistonObjectBuilder>("Out now", piston.LocalDistanceMin ?? min, piston.LocalDistanceMax ?? max, 0.05f, piston.CurrentPosition, Metres, (o, v) => o.CurrentPosition = v);
            Number<PistonObjectBuilder>("Speed", pistonKind.VelocityMin, pistonKind.VelocityMax, 0.1f, piston.Velocity, Speed, (o, v) => o.Velocity = v);
            Number<PistonObjectBuilder>("Furthest out", min, max, 0.05f, piston.LocalDistanceMax ?? max, Metres, (o, v) =>
            {
                o.LocalDistanceMax = v;
                o.LocalDistanceMin = Math.Min(o.LocalDistanceMin ?? min, v);
                o.CurrentPosition = Math.Min(o.CurrentPosition, v);
            });
            Number<PistonObjectBuilder>("Furthest in", min, max, 0.05f, piston.LocalDistanceMin ?? min, Metres, (o, v) =>
            {
                o.LocalDistanceMin = v;
                o.LocalDistanceMax = Math.Max(o.LocalDistanceMax ?? max, v);
                o.CurrentPosition = Math.Max(o.CurrentPosition, v);
            });
            Force<PistonObjectBuilder>("Force", pistonKind.ForceMax, piston.Force, "N", (o, v) => o.Force = v);
            Number<PistonObjectBuilder>("Speed by hand", pistonKind.VelocityMin, pistonKind.VelocityMax, 0.1f, piston.DirectControlVelocity, Speed, (o, v) => o.DirectControlVelocity = v);
        }

        if (Find<HingeObjectBuilder>(block) is { } hinge && kind.DefsOfType<HingeDefinition>().FirstOrDefault() is { } hingeKind)
        {
            string Turns(float v) => FormattableString.Invariant($"{v:0.#} rpm");
            string Angle(float v) => FormattableString.Invariant($"{v:0}°");
            float slow = hingeKind.VelocityMin * PerMinute, fast = hingeKind.VelocityMax * PerMinute;
            bool limited = !hingeKind.IsRotor || hinge.EnableLocalLimits;
            float least = limited ? Math.Max(hinge.LocalMinLimit * Degrees ?? -180, hingeKind.Limits?.X ?? -180) : -180, most = limited ? Math.Min(hinge.LocalMaxLimit * Degrees ?? 180, hingeKind.Limits?.Y ?? 180) : 180;
            Number<HingeObjectBuilder>("Angle now", Math.Max(least, -180), Math.Min(most, 180), 1, MathF.IEEERemainder(hinge.Angle, 2 * MathF.PI) * Degrees, Angle, (o, v) => o.Angle = v / Degrees);
            Number<HingeObjectBuilder>("Speed", slow, fast, 0.5f, hinge.Velocity * PerMinute, Turns, (o, v) => o.Velocity = v / PerMinute);
            // A hinge always has limits, a rotor only if they are turned on.
            if (hingeKind.IsRotor)
                Switch<HingeObjectBuilder>("Limited angle", hinge.EnableLocalLimits, (o, v) => o.EnableLocalLimits = v);
            if (!hingeKind.IsRotor || hinge.EnableLocalLimits)
            {
                float min = hingeKind.Limits?.X ?? -360, max = hingeKind.Limits?.Y ?? 360;
                Number<HingeObjectBuilder>("Largest angle", min, max, 1, hinge.LocalMaxLimit * Degrees ?? max, Angle, (o, v) =>
                {
                    o.LocalMaxLimit = v / Degrees;
                    o.LocalMinLimit = Math.Min(o.LocalMinLimit ?? min / Degrees, v / Degrees);
                    o.Angle = Math.Min(o.Angle, v / Degrees);
                });
                Number<HingeObjectBuilder>("Smallest angle", min, max, 1, hinge.LocalMinLimit * Degrees ?? min, Angle, (o, v) =>
                {
                    o.LocalMinLimit = v / Degrees;
                    o.LocalMaxLimit = Math.Max(o.LocalMaxLimit ?? max / Degrees, v / Degrees);
                    o.Angle = Math.Max(o.Angle, v / Degrees);
                });
            }
            Force<HingeObjectBuilder>("Torque", hingeKind.ForceMax, hinge.Force, "Nm", (o, v) => o.Force = v);
            Number<HingeObjectBuilder>("Lifted by", hingeKind.VerticalOffsetMin, hingeKind.VerticalOffsetMax, 0.01f, hinge.VerticalOffset, Metres, (o, v) => o.VerticalOffset = v);
            Number<HingeObjectBuilder>("Speed by hand", slow, fast, 0.5f, hinge.DirectControlVelocity * PerMinute, Turns, (o, v) => o.DirectControlVelocity = v / PerMinute);
        }

        if (Find<WheelCornerModuleObjectBuilder>(block) is { } wheel)
        {
            Number<WheelCornerModuleObjectBuilder>("Suspension strength", 0, 1, 0.01f, wheel.SuspensionStiffness, Percent, (o, v) => o.SuspensionStiffness = o.ActualSuspensionStiffness = v);
            Number<WheelCornerModuleObjectBuilder>("Suspension damping", 0, 1, 0.01f, wheel.SuspensionDamping, Percent, (o, v) => o.SuspensionDamping = o.ActualSuspensionDamping = v);
            float most = kind.DefsOfType<WheelCornerModuleDefinition>().FirstOrDefault()?.PropulsionController?.MaxAccelerationRate ?? 0;
            Number<WheelCornerModuleObjectBuilder>("Acceleration", 0, most, 0.1f, wheel.TangentialAccelerationRate, v => FormattableString.Invariant($"{v:0.0}"), (o, v) => o.TangentialAccelerationRate = v);
        }

        if (Find<ThrusterObjectBuilder>(block) is { } thruster)
            Number<ThrusterObjectBuilder>("Always push with", 0, 1, 0.01f, thruster.OverridePower, Percent, (o, v) => o.OverridePower = v);

        if (Find<CockpitObjectBuilder>(block) is { } cockpit)
        {
            Switch<CockpitObjectBuilder>("Turn to where you look", cockpit.TargetBasedGyro, (o, v) => o.TargetBasedGyro = v);
            Switch<CockpitObjectBuilder>("Stall warning", cockpit.StallWarningEnabled, (o, v) => o.StallWarningEnabled = v);
        }

        if (Find<LightObjectBuilder>(block) is { } light)
        {
            float most = kind.DefsOfType<LightDefinition>().FirstOrDefault()?.MaxLightBrightness ?? 0;
            Number<LightObjectBuilder>("Brightness", 0, most, most / 100, light.LightBrightness, v => Percent(v / most), (o, v) => o.LightBrightness = v);
            list.Add(new ColorSetting("Light colour", light.LightColor.ToHSV(), (b, v) => Find<LightObjectBuilder>(b)!.LightColor = v.ToLinear()));
        }
        if (Find<ToggleWithLightsServerComponentObjectBuilder>(block) is { } toggled)
            Switch<ToggleWithLightsServerComponentObjectBuilder>("Switched from the cockpit", toggled.CockpitControl, (o, v) => o.CockpitControl = v);

        if (Find<ResourceContainerObjectBuilder>(block) is { } container)
            list.Add(new ChoiceSetting("Use", new[] { "Auto", "Only fill", "Only give" }, (int)container.Mode, (b, v) => Find<ResourceContainerObjectBuilder>(b)!.Mode = (ContainerMode)v));

        if (Find<MagneticBlockObjectBuilder>(block) is { } magnet)
        {
            Switch<MagneticBlockObjectBuilder>("Locks by itself", magnet.AutoLock, (o, v) => o.AutoLock = v);
            Switch<MagneticBlockObjectBuilder>("Locks when parking", magnet.ParkingControlEnabled, (o, v) => o.ParkingControlEnabled = v);
        }
        if (Find<MechanicalBlockCounterpartAlignmentObjectBuilder>(block) is { } align)
            Switch<MechanicalBlockCounterpartAlignmentObjectBuilder>("Aligns when parking", align.UseForParking, (o, v) => o.UseForParking = v);

        if (Find<GravityGeneratorObjectBuilder>(block) is { } gravity && kind.DefsOfType<GravityGeneratorDefinition>().FirstOrDefault() is { } gravityKind)
        {
            Number<GravityGeneratorObjectBuilder>("Gravity", gravityKind.MinGravitationalAcceleration / OneG, gravityKind.MaxGravitationalAcceleration / OneG, 0.05f,
                gravity.GravitationalAcceleration / OneG, v => FormattableString.Invariant($"{v:0.00} g"), (o, v) => o.GravitationalAcceleration = v * OneG);
            Number<GravityGeneratorObjectBuilder>("Reach", 1, gravityKind.MaxAffectDistance, 1, gravity.AffectDistance, v => FormattableString.Invariant($"{v:0} m"), (o, v) => o.AffectDistance = v);
        }

        if (Find<TimerBlockObjectBuilder>(block) is { } timer && kind.DefsOfType<TimerBlockDefinition>().FirstOrDefault() is { } timerKind)
            Number<TimerBlockObjectBuilder>("Time", (float)timerKind.DurationMin.TotalSeconds, (float)timerKind.DurationMax.TotalSeconds, 1, (float)timer.Duration.TotalSeconds,
                v => v < 60 ? FormattableString.Invariant($"{v:0} s") : FormattableString.Invariant($"{(int)v / 60} min {(int)v % 60} s"), (o, v) => o.TimeLeft = o.Duration = TimeSpan.FromSeconds(v));

        if (Find<SoundBlockServerComponentObjectBuilder>(block) is { } sound)
        {
            Number<SoundBlockServerComponentObjectBuilder>("Loudness", 0, 1, 0.01f, sound.Volume, Percent, (o, v) => o.Volume = v);
            Switch<SoundBlockServerComponentObjectBuilder>("Repeats", sound.Looping, (o, v) => o.Looping = v);
            Switch<SoundBlockServerComponentObjectBuilder>("Random order", sound.Random, (o, v) => o.Random = v);
        }
        if (Find<SilentModeObjectBuilder>(block) is { } silent)
            Switch<SilentModeObjectBuilder>("Silent", silent.Silent, (o, v) => o.Silent = v);
        if (Find<OreDetectorBlockObjectBuilder>(block) is { } ore)
            Switch<OreDetectorBlockObjectBuilder>("Shares what it finds", ore.Broadcast, (o, v) => o.Broadcast = v);

        if (Find<FilterComponentObjectBuilder>(block) is { } filter)
        {
            Switch<FilterComponentObjectBuilder>("Lets only listed items through", filter.IsWhitelist, (o, v) => o.IsWhitelist = v);
            Switch<FilterComponentObjectBuilder>("One way only", filter.IsDirected, (o, v) => o.IsDirected = v);
            Switch<FilterComponentObjectBuilder>("Pulls everything", filter.DrainAll, (o, v) => o.DrainAll = v);
        }

        if (Find<SensorComponentObjectBuilder>(block) is { } sensor && kind.DefsOfType<SensorComponentDefinition>().FirstOrDefault() is { } sensorKind)
        {
            Vector3 most = sensorKind.MaxDetectionBoxSize, half = sensorKind.InitialDetectionBoxSize;
            var start = new BoundingBox(-half, half);
            var box = sensor.DetectionBox ?? start;
            Side("Sees right", most.X, box.Max.X, (ref Vector3 _, ref Vector3 max, float v) => max.X = v);
            Side("Sees left", most.X, -box.Min.X, (ref Vector3 min, ref Vector3 _, float v) => min.X = -v);
            Side("Sees up", most.Y, box.Max.Y, (ref Vector3 _, ref Vector3 max, float v) => max.Y = v);
            Side("Sees down", most.Y, -box.Min.Y, (ref Vector3 min, ref Vector3 _, float v) => min.Y = -v);
            Side("Sees forward", most.Z, -box.Min.Z, (ref Vector3 min, ref Vector3 _, float v) => min.Z = -v);
            Side("Sees backward", most.Z, box.Max.Z, (ref Vector3 _, ref Vector3 max, float v) => max.Z = v);
            Switch<SensorComponentObjectBuilder>("Sees grids", sensor.DetectsGrids, (o, v) => o.DetectsGrids = v);
            Switch<SensorComponentObjectBuilder>("Sees people", sensor.DetectsPlayers, (o, v) => o.DetectsPlayers = v);
            Switch<SensorComponentObjectBuilder>("Sees loose things", sensor.DetectsFloatingObjects, (o, v) => o.DetectsFloatingObjects = v);
            Switch<SensorComponentObjectBuilder>("Sees ground", sensor.DetectsTerrain, (o, v) => o.DetectsTerrain = v);
            Switch<SensorComponentObjectBuilder>("Reacts to its owner", sensor.DetectsGridOwner, (o, v) => o.DetectsGridOwner = v);
            Switch<SensorComponentObjectBuilder>("Reacts to friends", sensor.DetectsFriendly, (o, v) => o.DetectsFriendly = v);
            Switch<SensorComponentObjectBuilder>("Reacts to enemies", sensor.DetectsEnemies, (o, v) => o.DetectsEnemies = v);

            void Side(string name, float furthest, float value, BoxSide set) =>
                Number<SensorComponentObjectBuilder>(name, 0.5f, furthest, 0.5f, value, Metres, (o, v) =>
                {
                    var now = o.DetectionBox ?? start;
                    Vector3 min = now.Min, max = now.Max;
                    set(ref min, ref max, v);
                    o.DetectionBox = new BoundingBox(min, max);
                });
        }

        if (Find<FunctionalBlockObjectBuilder>(block) is { } functional)
            Switch<FunctionalBlockObjectBuilder>("Shown on the HUD", functional.ShowOnHud, (o, v) => o.ShowOnHud = v);
        return list;

        void Number<T>(string name, float min, float max, float step, float value, Func<float, string> show, Action<T, float> set) where T : class
        {
            // Some kinds have no real limit, or none to choose from.
            if (max > min && max - min < 1e6f)
                list.Add(new NumberSetting(name, min, max, step, Math.Clamp(value, min, max), show, (b, v) => set(Find<T>(b)!, v)));
        }

        // In thousandths of the strongest: the numbers differ by thousands between small and large blocks.
        void Force<T>(string name, float most, float? value, string unit, Action<T, float> set) where T : class
        {
            if (most > 0 && most < 1e12f)
                Number<T>(name, 0, 1, 0.01f, (value ?? most) / most, v => FormattableString.Invariant($"{v * most / 1000:#,0.#} k{unit}"), (o, v) => set(o, v * most));
        }

        void Switch<T>(string name, bool value, Action<T, bool> set) where T : class =>
            list.Add(new SwitchSetting(name, value, (b, v) => set(Find<T>(b)!, v)));
    }

    private delegate void BoxSide(ref Vector3 min, ref Vector3 max, float value);

    private static string Speed(float v) => FormattableString.Invariant($"{v:0.0} m/s");
    private static string Metres(float v) => FormattableString.Invariant($"{v:0.00} m");
    private static string Percent(float v) => FormattableString.Invariant($"{v * 100:0} %");

    /// <summary>Which gas a block keeps and how many litres of it, or null if it is no tank.</summary>
    public static (Guid Gas, double Room)? TankOf(EntityObjectBuilder block) =>
        block.Definition.TryGetDefinition<ResourceContainerComponent, ResourceContainerDefinition>() is { ResourceType: { } type } tank && Costs.IsGas(type.Guid) ? (type.Guid, (double)tank.MaxCapacity) : null;

    /// <summary>A tank for oxygen or hydrogen, full or empty.</summary>
    public static void FillTank(EntityObjectBuilder block, bool full)
    {
        if (TankOf(block) != null && Find<ResourceContainerObjectBuilder>(block) is { } charge)
            charge.CurrentChargeLevel = full ? 1 : 0;
    }

    /// <summary>A battery without electricity. It is kept in the power cells inside, which come with the block and are 30 % full.</summary>
    public static void EmptyBattery(EntityObjectBuilder block)
    {
        if (Find<ResourceContainerObjectBuilder>(block) is not { } charge || block.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } cube || (string)cube.UIData.Name != GridRules.BatteryBlock)
            return;
        charge.CurrentChargeLevel = 0;
        for (int i = 0; i < block.ObjectBuilders.Count; i++)
            if (block.ObjectBuilders[i] is InventoryObjectBuilder { Items: { Count: > 0 } items } slot)
                // New ones: the list may still be the one all batteries are made from.
                slot.Items = items.Select(cell =>
                {
                    if (cell.MetaData is ResourceContainerItemMetaData)
                        cell.MetaData = new ResourceContainerItemMetaData { FillRatio = 0 };
                    return cell;
                }).ToList();
    }

    /// <summary>The saved part of a block that is a T. The order and number of parts differ per block.</summary>
    public static T? Find<T>(EntityObjectBuilder block) where T : class
    {
        for (int i = 0; i < block.ObjectBuilders.Count; i++)
            if (block.ObjectBuilders[i] is T found)
                return found;
        return null;
    }
}
