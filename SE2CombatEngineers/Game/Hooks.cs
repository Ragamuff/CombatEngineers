using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core;
using Keen.Game2.Client.WorldObjects.Character.Effects;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Client.RuntimeSystems;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Client.UI.Menu.ScenarioSelection;
using Keen.Game2.Client.UI.Shared.Mission.ColonizationNotification;
using Keen.Game2.Client.UI.Shared.UGC;
using Keen.Game2.Client.UI.Shared.UGC.Detail.DetailActions;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Localization;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using Keen.VRage.Input;
using Keen.VRage.UI.Screens;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>The plugin's features and the game hooks each one needs. Checked before anything is patched.</summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Fog = null!, ThirdSide = null!, Clock = null!, View = null!, World = null!, Loader = null!, Signals = null!, ViewAntennas = null!, Build = null!, Edit = null!, AllIcons = null!, Ore = null!, OreFields = null!, NewOre = null!, Names = null!, Steam = null!, Dock = null!, Soldiers = null!, Crafts = null!, Screens = null!, Count = null!, Cables = null!, People = null!, NoHud = null!, NoColonization = null!, NoQuests = null!, Tough = null!, Make = null!, Costs = null!, Rival = null!, NoPcu = null!, Quiet = null!, NoAirMaps = null!, Shots = null!, Survival = null!;
    private static System.Reflection.FieldInfo? StartedItem;

    public static void Declare()
    {
        // The first one: its postfix has to run before ours that do the work.
        Clock = Feature.Define("Timing in the log", f =>
        {
            f.Prefix(typeof(Scene), "Tick", typeof(Hooks), nameof(ClockPrefix));
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(ClockPostfix));
        });
        View = Feature.Define("Command view", f =>
        {
            f.Prefix(typeof(InputContext), "Dispatch", typeof(Hooks), nameof(DispatchPrefix));
            f.Postfix(typeof(UI3DSessionComponent), "UpdateTransform", typeof(Hooks), nameof(WorldPostfix));
            f.Postfix(typeof(SharedUIComponent), "OpenLoadingTransitionScreenIfNeeded", typeof(Hooks), nameof(LoadingOpenPostfix));
            f.Postfix(typeof(SharedUIComponent), "CloseLoadingTransitionScreenIfNeeded", typeof(Hooks), nameof(LoadingClosePostfix));
            CommanderBody.FirstPerson = f.NeedField(typeof(FirstPersonModeRenderCharacterAdapterComponent), "_firstPersonModeRequested");
            CommanderBody.Controlled = f.NeedField(typeof(FirstPersonModeRenderCharacterAdapterComponent), "_characterIsControlled");
        });
        Loader = Feature.Define("Load ships around the view", f =>
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(TickPostfix)));
        Signals = Feature.Define("Clickable signal icons", f =>
        {
            f.Prefix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(Hooks), nameof(DrawMarkersPrefix));
            f.Prefix(typeof(GPSMarkerHelpers), "DisplayMarker", typeof(Hooks), nameof(DisplayMarkerPrefix));
        });
        ViewAntennas = Feature.Define("Antenna icons around the view", f =>
        {
            ViewSignals.Antennas = f.NeedField(typeof(GPSMarkerRenderSessionComponent), "_antennas");
            ViewSignals.Bind(f.NeedProperty(typeof(AntennaMarkersSessionComponent.AntennaHUDMarker), "BroadcastRange"));
            f.Prefix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(Hooks), nameof(AntennasPrefix));
            f.Postfix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(Hooks), nameof(AntennasPostfix));
        });
        Build = Feature.Define("Blueprint bar", f =>
        {
            ShippedDesigns.GameVersion = f.NeedProperty(typeof(BlueprintMetadata), "GameVersion");
            ShippedDesigns.GameBuildNumber = f.NeedProperty(typeof(BlueprintMetadata), "GameBuildNumber");
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(BuildTickPostfix));
        });
        Edit = Feature.Define("Editor", f =>
        {
            f.Prefix(typeof(ProjectionDefinition), "Apply", typeof(Hooks), nameof(HologramPrefix), allOverloads: true);
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(EditTickPostfix));
        });
        AllIcons = Feature.Define("Icons for every grid", f =>
        {
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(IconsTickPostfix));
            f.Prefix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(Hooks), nameof(IconsPrefix));
            f.Postfix(typeof(GPSMarkerHelpers), "GetAnchorPosition", typeof(Hooks), nameof(AnchorPostfix));
        });
        Ore = Feature.Define("Show ores", f =>
        {
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(OreTickPostfix));
            f.Prefix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(Hooks), nameof(OrePrefix));
        });
        NewOre = Feature.Define("New ores and blocks", f =>
        {
            const string Planet = "Keen.VRage.Voxels.Storage.Planet.PlanetMaterialProvider";
            NewOres.Locator = f.NeedField(Planet, "_locator");
            NewOres.Known = f.NeedField("Keen.VRage.Voxels.Storage.RemappedMaterialsData", "KnownMaterials");
            NewOres.Reserve = f.NeedMethod(NewOres.Locator?.FieldType, "AddStartingValue");
            NewOres.Next = f.NeedMethod(NewOres.Locator?.FieldType, "UpdateNextValue");
            f.Postfix(typeof(ProjectBasedDefinitionSetManagerComponent), "GetDefinitionLocator", typeof(Hooks), nameof(LocatorPostfix));
            f.Postfix(Planet, "IndexKnownMaterials", typeof(Hooks), nameof(PlanetMaterialsPostfix));
        });
        Names = Feature.Define("Names of the new blocks", f =>
        {
            Texts.Source = f.NeedField(typeof(TextManager), "_textSource");
            Texts.Loaded = f.NeedField(typeof(LocalizationPackage), "_baseLanguageStrings");
            f.Postfix(typeof(CultureInfoDefinitionPostProcessor), "TryGetBaseCultureTexts", typeof(Hooks), nameof(TextsPostfix));
        });
        Steam = Feature.Define("Steam power and liquids", f =>
        {
            f.Postfix(typeof(InventoryComponent), "Init", typeof(Hooks), nameof(InventoryPostfix));
            f.Prefix(typeof(ItemToResourceConverterComponent), "UpdateFuelTags", typeof(Hooks), nameof(FuelPrefix));
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(SteamTickPostfix));
        });
        Dock = Feature.Define("Dock placed buildings", f =>
        {
            Docking.Join = (System.Reflection.MethodInfo)f.NeedMethod(typeof(MechanicalBlockComponent), "UpdateConnectionWithCounterpart")!;
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(DockTickPostfix));
        });
        Soldiers = Feature.Define("Soldiers and orders", f =>
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(ArmyTickPostfix)));
        ThirdSide = Feature.Define("Locals as a third side", f =>
        {
            Sides.Bind(f.NeedMethod(typeof(Keen.Game2.Simulation.GameSystems.Ownership.IdentityId), ".ctor", new[] { typeof(long) }));
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Relations.RelationsSessionComponent), "GetRelationFromOwners", typeof(Hooks), nameof(RelationPostfix));
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Identities.IdentitiesSessionComponent), "IsNPCIdentity", typeof(Hooks), nameof(NpcPostfix));
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Identities.IdentitiesSessionComponent), "IsNPC", typeof(Hooks), nameof(NpcPostfix), args: new[] { typeof(Keen.Game2.Simulation.GameSystems.Ownership.IdentityId) });
        }, Soldiers);
        Tough = Feature.Define("The commander takes more", f =>
            f.Prefix(typeof(CharacterLifeComponent), "DoDamage", typeof(Hooks), nameof(DamagePrefix)), Soldiers);
        Crafts = Feature.Define("Orders for vehicles, aircraft and spacecraft", f =>
        {
            Fleet.TurretTarget = f.NeedField(typeof(AutoTargetingComponent), "_target");
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(FleetTickPostfix));
        }, Soldiers);
        Fog = Feature.Define("Line of sight and radar", f =>
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(FogTickPostfix)), Soldiers);
        Count = Feature.Define("Count population and electricity", f =>
            f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(CensusTickPostfix)));
        Cables = Feature.Define("Cables carry electricity", f =>
        {
            CableGrid.Recount = (System.Reflection.MethodInfo)f.NeedMethod(typeof(ResourceDistributorComponent), "ConveyorLinkingChanged")!;
            f.Postfix(typeof(ConveyorGroupConnectionData), "GetConnectedSystems", typeof(Hooks), nameof(GatheredPostfix));
            f.Postfix(typeof(UI3DSessionComponent), "UpdateTransform", typeof(Hooks), nameof(CablesPostfix));
        }, Count);
        Screens = Feature.Define("Names on cloning machines", f =>
            f.Postfix(typeof(UI3DSessionComponent), "UpdateTransform", typeof(Hooks), nameof(ScreensPostfix)), Count);
        People = Feature.Define("Population centres grow", f =>
            f.Postfix(typeof(PowerableBlockComponent), "RecomputeConsumedResource", typeof(Hooks), nameof(DrawPostfix)), Count);
        Make = Feature.Define("Production in buildings", _ => { }, Count);
        Costs = Feature.Define("Buildings cost their parts", _ => { }, Count, Crafts);
        Rival = Feature.Define("Computer opponent", _ => { }, Costs, Soldiers, Build, Loader);
        OreFields = Feature.Define("Ore by distance from the start", f =>
        {
            const string Sector = "Keen.VRage.Voxels.Storage.Planet.PlanetEnvironment.PlanetEnvironmentSectorObjectBuilder", Deposit = "Keen.VRage.Voxels.Storage.Planet.PlanetEnvironment.GeneratedPlanetOre";
            OreWorld.Planet = f.NeedField(typeof(PlanetEnvironmentComponent), "Planet");
            OreWorld.OresOfSector = f.NeedField(Sector, "_ores");
            OreWorld.SectorStorage = f.NeedProperty(Sector, "Storage");
            OreWorld.Sector = f.NeedProperty(Sector, "SectorId");
            OreWorld.Range = f.NeedProperty(Sector, "Range");
            OreWorld.Spawner = f.NeedProperty("Keen.VRage.Voxels.Storage.Planet.PlanetEnvironment.IEnvironmentSectorStorage", "EnvironmentSpawner");
            OreWorld.OrePosition = f.NeedField(Deposit, "Position");
            OreWorld.OreRadius = f.NeedField(Deposit, "Radius");
            OreWorld.OreMaterial = f.NeedField(Deposit, "Material");
            OreWorld.AddOre = f.NeedMethod(OreWorld.OresOfSector?.FieldType, "Add", pick: m => m.GetParameters().Length == 1);
            f.Prefix(typeof(PlanetEnvironmentComponent), "Keen.VRage.Voxels.Storage.Planet.PlanetEnvironment.IEnvironmentSpawner.GenerateNonEntityOre", typeof(Hooks), nameof(DepositPrefix));
            f.Postfix(Sector, "GenerateOres", typeof(Hooks), nameof(SectorPostfix));
        });
        NoHud = Feature.Define("Hide the hotbar and gauges in the command view", f =>
        {
            f.Postfix(typeof(ScreenManager), "AddScreen", typeof(Hooks), nameof(ScreenPostfix));
            f.Postfix(typeof(ScreenManager), "ReopenCachedScreen", typeof(Hooks), nameof(ScreenPostfix));
        });
        World = Feature.Define("Own world", f =>
        {
            FactoryWorld.Scenarios = f.NeedProperty(typeof(ScenarioConfiguration), "Scenarios");
            FactoryWorld.Animations = f.NeedProperty(typeof(Keen.VRage.Animation.Client.GameObjects.CharacterAnimationStrategyBaseDefinition), "AnimationControllerDefinition");
            f.Postfix(typeof(CharacterAnimationBlackboardServerComponent), "ResolveGroundMovementIntent", typeof(Hooks), nameof(GaitPostfix));
            FactoryWorld.ModifiableInCreative = f.NeedProperty(typeof(StatDefinition), "ModifiableInCreative");
            f.Postfix(typeof(UI3DSessionComponent), "UpdateTransform", typeof(Hooks), nameof(WorldRulesPostfix));
            f.Prefix(typeof(ScenarioSelectionScreenViewModel), "StartAction", typeof(Hooks), nameof(StartPrefix));
            // One click on an entry opens its details page, which has a start button of its own.
            StartedItem = f.NeedField(typeof(WorldDetailViewModel), "_viewModel");
            f.Prefix(typeof(WorldDetailViewModel), "Start", typeof(Hooks), nameof(DetailStartPrefix));
            // The class is internal; a public neighbour leads to its assembly, so the offline check finds it too.
            if (typeof(Keen.Game2.GameAppComponentObjectBuilder).Assembly.GetType("Keen.Game2.GameAppComponent") is { } app)
                f.Prefix(app, "LoadGameAsync", typeof(Hooks), nameof(LoadPrefix));
            else
                f.Need("type Keen.Game2.GameAppComponent", () => false);
        });
        Survival = Feature.Define("Blocks placed by hand cost parts", f =>
        {
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Player.GameModeSessionComponent), "IsCreative", typeof(Hooks), nameof(CreativePostfix), args: new[] { typeof(Keen.Game2.Simulation.GameSystems.Ownership.IdentityId) });
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Progression.ProgressionSessionComponent), "IsProgressionEnabled", typeof(Hooks), nameof(ProgressionPostfix));
            HandBuilding.Declare(f);
        }, Costs);
        NoColonization = Feature.Define("Hide colonization progress", f =>
            f.Postfix(typeof(ColonizationNotificationView), "InitializeComponent", typeof(Hooks), nameof(ColonizationPostfix)));
        // The game's contracts start by themselves when the commander comes near a base of the game. Without them it clears what a saved world still has.
        NoQuests = Feature.Define("No quests of the game", f =>
        {
            f.Postfix(typeof(Keen.Game2.Simulation.GameSystems.Encounters.ContractSessionComponent), "get_Enabled", typeof(Hooks), nameof(ContractsPostfix));
            f.Postfix(typeof(Keen.Game2.Client.GameSystems.Missions.MissionObjectiveNotificationSessionComponent), "ShouldBeVisible", typeof(Hooks), nameof(ObjectivePostfix));
        });
        // These have no place in the world, so one hears them however far away it happens.
        Quiet = Feature.Define("No hit markers and hit sounds in the command view", f =>
        {
            f.Prefix(typeof(Keen.Game2.Client.UI.HUD.HitMarker.HitMarkerUISessionComponent), "ShowHitMarker", typeof(Hooks), nameof(HitSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacementClientSessionComponent), "OnBlocksAddedAudio", typeof(Hooks), nameof(PlacingSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacementClientSessionComponent), "OnBlocksRemovedAudio", typeof(Hooks), nameof(HitSoundPrefix));
            // Being hit: the red edge of the screen, where it came from, the heartbeat, and the sounds with it.
            HideHurt = f.NeedMethod(typeof(CharacterHitEffectsComponent), "HideCriticalHealthOverlay");
            f.Prefix(typeof(CharacterHitEffectsComponent), "OnDamageFromSource", typeof(Hooks), nameof(HitSoundPrefix));
            f.Prefix(typeof(CharacterHitEffectsComponent), "OnNearMiss", typeof(Hooks), nameof(HitSoundPrefix));
            f.Prefix(typeof(CharacterHitEffectsComponent), "UpdateOverlay", typeof(Hooks), nameof(HurtPrefix));
            f.Prefix(typeof(CharacterHitEffectsComponent), "OnHit", typeof(Hooks), nameof(HitSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.GameSystems.ProjectileSystems.ProjectileVisualsSessionComponent), "PlayProjectileHitSound", typeof(Hooks), nameof(ImpactPrefix));
            // Landing gear has no place either.
            f.Prefix(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.MagneticBlockEffectsComponent), "PlayLockAudio", typeof(Hooks), nameof(HitSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.WorldObjects.Character.CharacterNotificationsComponent), "OnStatChanged", typeof(Hooks), nameof(HitSoundPrefix));
            // Blocks that are built, taken down or destroyed, and explosions: the game starts these sounds before they have a place.
            f.Prefix("Keen.Game2.Client.GameSystems.ItemKnowledge.ItemDiscoveryFanfareSessionComponent", "OnItemDiscovered", typeof(Hooks), nameof(FanfarePrefix));
            f.Prefix("Keen.VRage.Audio.AudioManager", "Play", typeof(Hooks), nameof(PlacedSoundPrefix), args: new[] { typeof(Keen.VRage.Core.Game.GameSystems.Audio.AudioEvent), typeof(WorldTransform), typeof(float) });
            f.Prefix(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.BlockEffectsComponent), "PlayConstructionAudio", typeof(Hooks), nameof(BlockSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.ContainerBlockEffectsComponent), "OnBlockDestroyed", typeof(Hooks), nameof(BlockSoundPrefix));
            f.Prefix(typeof(Keen.Game2.Client.GameSystems.Explosions.ExplosionEffectsSessionComponent), "PlayExplosionSound", typeof(Hooks), nameof(ExplosionSoundPrefix), allOverloads: true);
        });
        Shots = Feature.Define("Finished sounds make room for new ones", f =>
        {
            f.Prefix(typeof(Keen.VRage.Audio.Components.SpatialAudioComponent), "PlayOneShot", typeof(Hooks), nameof(OneShotPrefix));
            f.Prefix(typeof(Scene), "Tick", typeof(Hooks), nameof(SoundTickPrefix));
        });
        NoAirMaps = Feature.Define("No maps of the air for flying people", f =>
            f.Prefix(typeof(Keen.VRage.AI.Kythera.KytheraSessionComponent), "UpdateAuxAgentWindows", typeof(Hooks), nameof(AirMapPrefix)));
        // Grinding gives back PCU with a message for every block; in our world that is only noise.
        NoPcu = Feature.Define("No PCU messages while grinding", f =>
            f.Prefix(typeof(Keen.Game2.Client.GameSystems.PCU.PCUNotificationSessionComponent), "OnPCUReturned", typeof(Hooks), nameof(PcuPrefix)));
    }

    /// <summary>The soldiers shoot in the player's name, so the game tells the player of every hit and kill.</summary>
    private static bool HitSoundPrefix() => !RtsView.Active;

    /// <summary>What the commander has from the start is nothing new. Everything else still gets its jingle.</summary>
    private static bool FanfarePrefix(ItemDefinition item) => !(Army.InKit(item.Guid) && Sessions.Server is { } server && FactoryWorld.IsOurs(server));

    /// <summary>Far from the camera of the command view these are not heard.</summary>
    private static bool PlacedSoundPrefix(WorldTransform transform) => !RtsView.Active || RtsView.Hears(transform.Position);
    private static bool BlockSoundPrefix(Keen.VRage.DCS.Components.Component __instance) => !RtsView.Active || RtsView.Hears(__instance.Entity.Data.GetWorldTransform().Position);
    private static bool ExplosionSoundPrefix(Vector3D explosionCenter) => !RtsView.Active || RtsView.Hears(explosionCenter);

    private static System.Reflection.MethodBase? HideHurt;

    /// <summary>The command view was opened: what the screen shows of the commander's wounds goes away, until they change outside of it.</summary>
    public static void HideWounds(Keen.VRage.DCS.Components.Entity commander) => Quiet.Run(() =>
    {
        if (commander.TryGet<CharacterHitEffectsComponent>() is { } hurt)
            HideHurt?.Invoke(hurt, null);
    });

    private static bool HurtPrefix(CharacterHitEffectsComponent __instance)
    {
        if (!RtsView.Active)
            return true;
        HideHurt?.Invoke(__instance, null);
        return false;
    }

    /// <summary>Bullets that hit people are not heard in the command view, those that hit anything else are.</summary>
    private static bool ImpactPrefix(Keen.VRage.Core.Game.GameSystems.Audio.AudioEvent? audioEvent) => !RtsView.Active || audioEvent?.Path?.StartsWith("event:/SFX/Character/", StringComparison.Ordinal) != true;

    private static void OneShotPrefix(Keen.VRage.Audio.Components.SpatialAudioComponent __instance, Keen.VRage.Core.Game.GameSystems.Audio.AudioEvent path) => Sounds.Starts(__instance, path);

    private static void SoundTickPrefix(Scene __instance)
    {
        if (Sessions.Client is { } client && ReferenceEquals(client.Scene, __instance))
            Sounds.Step(client);
    }

    /// <summary>
    /// The game makes a map of the air around everybody who can fly, in the background, and crashed in there on 2026-12-28.
    /// Our people fly without it; on foot they have the map of the ground.
    /// </summary>
    private static bool AirMapPrefix(bool surface) => surface || !FactoryWorld.LoadingOurs;

    private static bool PlacingSoundPrefix() => !RtsView.Active || BuildTool.HearsPlacing;

    private static void RelationPostfix(Keen.Game2.Simulation.GameSystems.Ownership.IdentityId ownerA, Keen.Game2.Simulation.GameSystems.Ownership.IdentityId ownerB, ref Keen.Game2.Simulation.GameSystems.Relations.RelationState __result)
    {
        if (Sides.Fight(ownerA, ownerB) is { } fight)
            __result = fight ? Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile : Keen.Game2.Simulation.GameSystems.Relations.RelationState.NonHostile;
    }

    private static void NpcPostfix(Keen.Game2.Simulation.GameSystems.Ownership.IdentityId identity, ref bool __result) => __result = Sides.IsNpc(identity, __result);

    private static void CreativePostfix(Keen.Game2.Simulation.GameSystems.Player.GameModeSessionComponent __instance, Keen.Game2.Simulation.GameSystems.Ownership.IdentityId identity, ref bool __result)
    {
        if (__result && FactoryWorld.ByHand(__instance, identity))
            __result = false;
    }

    /// <summary>In survival blocks have to be researched first. In our world they all stay open.</summary>
    private static void ProgressionPostfix(ref bool __result) => __result &= !FactoryWorld.LoadingOurs;

    /// <summary>Only in our world.</summary>
    private static void ContractsPostfix(ref bool __result)
    {
        if (!FactoryWorld.LoadingOurs || !__result)
            return;
        __result = false;
        if (Interlocked.Exchange(ref _noQuests, 1) == 0)
            Log.Write("The game's contracts are off in our world.");
    }

    private static int _noQuests;

    private static void ObjectivePostfix(ref bool __result) => __result &= !FactoryWorld.LoadingOurs;

    /// <summary>Skips the game's message only in our world.</summary>
    private static bool PcuPrefix() => !FactoryWorld.LoadingOurs;

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        View.Run(RtsView.Tick);
        World.Run(FactoryWorld.Tick);
    }

    /// <summary>Skips the game's input actions only while the command view is on.</summary>
    private static bool DispatchPrefix(InputContext __instance, InputControl control, ControlActivation activation) =>
        !RtsView.Swallow(__instance, control, activation);

    private static void WorldPostfix(UI3DSessionComponent __instance)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        RtsView.World(__instance);
        if (RtsView.Active && Sessions.Client is { } session && ReferenceEquals(__instance.Entity.Scene, session.Scene))
            Timers.Since("command view frame", start);
    }

    private static void ClockPrefix(Scene __instance) => Timers.Before(__instance);

    private static void ClockPostfix(Scene __instance) => Timers.After(__instance);

    private static void LoadingOpenPostfix(SharedUIComponent __instance)
    {
        Ending.Ui = __instance;
        RtsView.Loading = true;
    }

    private static void LoadingClosePostfix() => RtsView.Loading = false;

    private static void TickPostfix(Scene __instance) => Timers.RunSmall(__instance, AreaLoader.AfterTick);

    private static void BuildTickPostfix(Scene __instance) => Timers.RunSmall(__instance, BuildTool.AfterTick);

    private static void EditTickPostfix(Scene __instance) => Timers.RunSmall(__instance, Editor.AfterTick);

    /// <summary>Leaves the hologram look off while the editor's design is set up.</summary>
    private static bool HologramPrefix() => !Ghost.Solid;

    private static void IconsTickPostfix(Scene __instance) => Timers.RunSmall(__instance, GridIcons.AfterTick);

    private static void OreTickPostfix(Scene __instance) => Timers.RunSmall(__instance, Ores.AfterTick);

    private static void GaitPostfix(ref StringId __result) => __result = FactoryWorld.Gait(__result);
    private static void InventoryPostfix(InventoryComponent __instance) => SteamPower.OnInventory(__instance);

    private static void FuelPrefix(ItemToResourceConverterComponent __instance, ref bool isCreative, ref bool isNPC) => SteamPower.OnFuelRule(__instance, ref isCreative, ref isNPC);


    private static void DockTickPostfix(Scene __instance) => Timers.RunSmall(__instance, Docking.AfterTick);

    private static void ArmyTickPostfix(Scene __instance) => Timers.Run("our people", __instance, Army.AfterTick);

    private static void FleetTickPostfix(Scene __instance) => Timers.Run("our crafts", __instance, Fleet.AfterTick);

    private static void FogTickPostfix(Scene __instance) => Timers.RunSmall(__instance, SE2CombatEngineers.Game.Fog.AfterTick);

    private static void CensusTickPostfix(Scene __instance)
    {
        Timers.RunSmall(__instance, Census.AfterTick);
        Timers.RunSmall(__instance, Inspector.AfterTick);
    }

    private static void GatheredPostfix(ConveyorSystemComponent system, IConveyorGroupConnections.LinkFilterArgs args, HashSet<ConveyorSystemComponent> results) => CableGrid.OnGathered(system, args, results);

    private static void CablesPostfix(UI3DSessionComponent __instance)
    {
        if (Sessions.Client is { } session && ReferenceEquals(__instance.Entity.Scene, session.Scene) && !Editor.IsOpen)
            CableGrid.Draw(__instance);
    }

    private static void ScreensPostfix(UI3DSessionComponent __instance)
    {
        if (Sessions.Client is { } session && ReferenceEquals(__instance.Entity.Scene, session.Scene) && !Editor.IsOpen)
            CloningScreens.Draw(__instance);
    }

    private static void DamagePrefix(CharacterLifeComponent __instance, ref float damage) => damage = Army.Softened(__instance.Entity, damage);

    private static void DrawPostfix(PowerableBlockComponent __instance, ref FixedPoint __result) => CentreLife.OnDraw(__instance, ref __result);

    private static void SteamTickPostfix(Scene __instance) => Timers.RunSmall(__instance, SteamPower.AfterTick);

    private static void LocatorPostfix(string setName, ref IDefinitionObjectBuilderLocator __result) => NewOres.OnLocator(setName, ref __result);

    private static void TextsPostfix(bool __result, ref DictionaryReader<StringId, ContentText> texts)
    {
        if (__result)
            Texts.OnList(ref texts);
    }

    private static void PlanetMaterialsPostfix(object __instance, object __0) => NewOres.OnPlanetMaterials(__instance, __0);

    private static void DepositPrefix(PlanetEnvironmentComponent __instance, ref Vector3 position, ref float radius, ref VoxelMaterialDefinition material) =>
        OreWorld.Change(__instance, ref position, ref radius, ref material);

    private static void SectorPostfix(object __instance) => OreWorld.AddStart(__instance);

    private static void OrePrefix() => Ores.BeforeDraw();

    private static void IconsPrefix() => GridIcons.BeforeDraw();

    /// <summary>In the command view distances count from the camera.</summary>
    private static void AnchorPostfix(ref Vector3D __result)
    {
        if (GridIcons.Anchor is { } camera)
            __result = camera;
    }

    /// <summary>Hotbar, health/oxygen/hydrogen, cockpit, weapon and aiming displays. The game's messages stay.</summary>
    private static readonly HashSet<string> HudScreens = new()
    {
        "ToolbarScreen", "CharacterHUDScreen", "CockpitHUDScreen", "CockpitGyroScreen", "ProjectileWeaponScreen", "WeaponGroupScreen",
        "ReticleScreen", "InteractionHintScreen", "BlockActionDetailsScreen", "BlockIntegrityScreen",
    };

    private static void ScreenPostfix(ScreenView screen)
    {
        if (HudScreens.Contains(screen.GetType().Name))
            Overlay.AddHud(screen);
    }

    private static void AntennasPrefix(GPSMarkerRenderSessionComponent __instance) => ViewSignals.BeforeDraw(__instance);

    private static void AntennasPostfix() => ViewSignals.AfterDraw();

    private static void DrawMarkersPrefix() => SignalIcons.BeginFrame();

    private static void DisplayMarkerPrefix(ref GPSMarkerHelpers.MarkerDrawSettings settings, ref MarkerBunch bunch, ref LevelsOfDetail levelsOfDetail, ref Vector2 reticlePosition)
    {
        RedIcons.Paint(in bunch, ref settings);
        if (!RtsView.Active)
            return;
        SignalIcons.Add(in bunch, settings.IconHalfSize);
        // The game shows more of the icon in the middle of the screen. Here the mouse does the pointing.
        if (RtsView.Pointer is { } pointer)
            reticlePosition = pointer;
        Ores.Detail(in bunch, ref settings, ref levelsOfDetail);
    }

    private static void WorldRulesPostfix(UI3DSessionComponent __instance)
    {
        if (Sessions.Client is { } session && ReferenceEquals(__instance.Entity.Scene, session.Scene))
            FactoryWorld.Step(session);
    }

    // False only for our own entry, which opens the lobby first. Its start button comes back here.
    private static bool StartPrefix(ScenarioSelectionScreenViewModel __instance, IUGCItemViewModel ugcItemViewModel) =>
        Lobby.Passes(ugcItemViewModel, () => __instance.StartAction(ugcItemViewModel));

    private static bool DetailStartPrefix(WorldDetailViewModel __instance) =>
        StartedItem?.GetValue(__instance) is not IUGCItemViewModel item || Lobby.Passes(item, __instance.Start);

    private static void LoadPrefix(object __instance, ref WorldLoadArgs args)
    {
        Ending.App = __instance as Keen.Game2.Simulation.RuntimeSystems.IGameApp;
        FactoryWorld.OnLoad(ref args);
    }

    private static void ColonizationPostfix(ColonizationNotificationView __instance) => Overlay.Collapse(__instance);
}