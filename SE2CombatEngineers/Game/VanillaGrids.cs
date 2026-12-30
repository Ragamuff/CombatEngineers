using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using System.Globalization;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Ships and bases that come with the game. They live in small worlds the game uses for encounters and
/// missions; this reads those worlds and takes single grids out of them. Nothing is written back.
/// </summary>
internal static class VanillaGrids
{
    /// <summary>The ones on the blueprint bar, out of about 320. Picked for being whole and a sensible size; B = building.</summary>
    private static readonly (string World, string Grid, char Kind)[] Picked =
    {
        ("VerdureEncounter_S2_AWB_Outpost1", "AWB Outpost - Living Module", 'B'),
        ("PalatineEncounter_S3_AWB_LargeOutpost1", "AWB Settlement - Living Module", 'B'),
        ("VerdureEncounter_S3_AWB_LargeOutpost1", "AWB Outpost - Living Module 2", 'B'),
        ("KemikEncounter_S3_LOE_LargeOutpost1", "LOE Outpost - Module", 'B'),
        ("KemikEncounter_S2_LOE_Outpost1", "LOE Outpost - Living Module", 'B'),
        ("VerdureEncounter_S2_AWB_Outpost3", "AWB Outpost - Living Module", 'B'),
        ("VerdureEncounter_ExcavationSite1", "Field Camp", 'B'),
        ("VerdureEncounter_RadioStation", "Radio station", 'B'),
        ("CaligoEncounter_S2_LOE_Outpost1", "LOE Outpost - Living Module", 'B'),
        ("Mission_UnfinishedResearchOutpost", "Research Outpost - Main Building", 'B'),
        ("Mission_AsteroidExpedition", "Scientific Field Station", 'B'),
        ("Mission_TestLaunch", "Probe Testing Site", 'B'),
        ("VerdureEncounter_ExcavationSite1", "Drilling Site", 'B'),
        ("Mission_WelcomeToVerdure - Edit", "Grasshopper", 'U'),
        ("Mission_Kemik_Bounty11", "Renegade Sandhopper", 'U'),
        ("Mission_BlueprintTutorial", "Keen - Blue Miner (atmospheric)", 'U'),
        ("Mission_StrandedFreighter", "Spacehopper (Tug Variant)", 'U'),
        ("Mission_SupplyAndDemand", "Bullfrog SM-31 Miner", 'U'),
        ("Mission_SectorFoundations", "Bullfrog SC-24", 'U'),
        ("Mission_RenegadeSuppression", "Bullfrog SM-24 Combat Retrofit", 'U'),
        ("Mission_ConcordiaResearchFacility - Edit", "Blue Fighter", 'U'),
        ("SpaceCargo_ArmedGladius", "Gladius - Armed Patrol Ship", 'U'),
        ("SpaceCargo_ArmedRenegadePathfinder", "Pathfinder SP - Renegade Ship", 'U'),
        ("Mission_Bounty4_BlockadeRunner", "Renegade Blockade Runner", 'U'),
        ("SpaceCargo_ArmedCenterlineC", "Centerline C - Armed Cargo Ship", 'U'),
        ("SpaceCargo_UnarmedPathfinderSP", "Pathfinder SP - Prospector Ship", 'U'),
        ("SpaceCargo_UnarmedNova35", "Nova 35 - Cargo Ship", 'U'),
        // The big ones of the creative world's start.
        ("Mission_ConcordiaResearchFacility - Edit", "Blue Ship", 'U'),
        ("Mission_ConcordiaResearchFacility - Edit", "Red Ship", 'U'),
        // More that fly with hydrogen.
        ("Mission_StrandedFreighter", "Freighter", 'U'),
        ("Mission_Bounty5_ArmedCargoShip", "Captured Eione Freighter", 'U'),
        ("Mission_Incident", "Gladius Prototype", 'U'),
        ("Mission_AsteroidExpedition", "Bullfrog SM-31", 'U'),
        ("Mission_AsteroidExpedition", "Spacehopper (Science Variant)", 'U'),
        ("Mission_Bounty3_PirateBase", "Keen - Blockade Runner - Armed Rocket", 'U'),
        ("Mission_RenegadeSalvage", "Bullfrog SG-31 Grinder", 'U'),
        ("Mission_Bounty10", "Renegade Tisiphone", 'U'),
        ("Mission_Bounty9", "Renegade Centerline Dropship", 'U'),
        ("SpaceCargo_ArmedCenterlineH2", "Centerline H2 - Armed Cargo Ship", 'U'),
        ("Mission_Verdure_Bounty6", "Renegade Dropship", 'U'),
        ("Mission_Verdure_Bounty7", "Renegade Bullfrog AF-14", 'U'),
        ("Mission_ConcordiaResearchFacility - Edit", "Blue Miner", 'U'),
        // What else there is that flies or did: see Odd.
        ("Mission_RenegadeSalvage", "Pathfinder SP - Renegade Ship", 'U'),
        ("Mission_ShipBreakers", "Shipwreck", 'U'),
        ("SpaceEncounter_ArmedGladiusShipwreck", "Gladius Debris", 'U'),
        ("VerdureEncounter_ShipwreckNova35 - NPC", "Nova35 Crash Site", 'U'),
        ("Mission_WelcomeToVerdure - Edit", "FTUE Drop Pod", 'U'),
        ("Mission_SectorFoundations", "Unknown Ship", 'U'),
        ("Mission_TestLaunch", "Probe", 'U'),
        ("Mission_Conveyors", "Rocket", 'U'),
    };

    /// <summary>Wrecks, probes and the like, and the names they get here.</summary>
    private static readonly Dictionary<string, string> Odd = new()
    {
        ["Mission_RenegadeSalvage/Pathfinder SP - Renegade Ship"] = "Pathfinder SP - Salvaged",
        ["Mission_ShipBreakers/Shipwreck"] = "Shipwreck",
        ["SpaceEncounter_ArmedGladiusShipwreck/Gladius Debris"] = "Gladius - Wreck",
        ["VerdureEncounter_ShipwreckNova35 - NPC/Nova35 Crash Site"] = "Nova 35 - Wreck",
        ["Mission_WelcomeToVerdure - Edit/FTUE Drop Pod"] = "Drop Pod",
        ["Mission_SectorFoundations/Unknown Ship"] = "Unknown Ship",
        ["Mission_TestLaunch/Probe"] = "Probe",
        ["Mission_Conveyors/Rocket"] = "Rocket",
    };

    /// <summary>Everything the game has with "renegade" in its name, or from their hideouts. The same camp parts stand in several worlds; each is here once.</summary>
    private static readonly (string World, string Grid, char Kind)[] OfRenegades =
    {
        ("Mission_Bounty3_PirateBase", "Renegade Base", 'B'),
        ("Mission_RenegadeSuppression", "Renegade Base A", 'B'),
        ("Mission_RenegadeSuppression", "Renegade Base B", 'B'),
        ("Mission_RenegadeSuppression", "SAM Site", 'B'),
        ("Mission_RenegadeHideout", "Renegade Hideout A", 'B'),
        ("Mission_RenegadeHideout", "Renegade Hideout B", 'B'),
        ("Mission_Kemik_Bounty11", "Renegade Construction Site", 'B'),
        ("Mission_Kemik_Bounty12", "Renegade Turret 1", 'B'),
        ("VerdureEncounter_CaveHideout1 - Vault", "Renegade Hideout", 'B'),
        ("VerdureEncounter_CaveHideout2 - Vault", "Renegade Camp", 'B'),
        ("VerdureEncounter_CaveHideout2 - Vault", "Renegade Workshop", 'B'),
        ("VerdureEncounter_ExcavationSite1 - NPC", "Renegade Field Camp", 'B'),
        ("VerdureEncounter_ExcavationSite1 - NPC", "Renegade Drilling Site", 'B'),
        ("VerdureEncounter_ContainerHome - Vault", "Renegade Container Home", 'B'),
        ("VerdureEncounter_ContainerHome - Vault", "Renegade Vault", 'B'),
        ("VerdureEncounter_ContainerHome - Vault", "Renegade Container", 'B'),
        ("VerdureEncounter_S2_AWB_Outpost4 - Vault", "Renegade Outpost - Comm Tower", 'B'),
        ("VerdureEncounter_S2_AWB_Outpost4 - Vault", "Renegade Outpost - Cave Storage", 'B'),
        ("VerdureEncounter_ArcticRenegadeHideout", "Arctic Hideout Habitats", 'B'),
        ("VerdureEncounter_ArcticRenegadeHideout", "Arctic Hideout Bunker", 'B'),
        ("PalatineEncounter_S2_Renegade_Camp1", "Renegade Camp - Warehouse", 'B'),
        ("PalatineEncounter_S2_Renegade_Camp1", "Renegade Camp - Shelter 1", 'B'),
        ("PalatineEncounter_S2_Renegade_Camp1", "Renegade Camp - Landing Pad", 'B'),
        ("VerdureEncounter_S2_Renegade_Camp1", "Renegade Camp - Shelter 2", 'B'),
        ("KemikEncounter_S2_Renegade_Camp1", "Renegade Camp - Storage", 'B'),
        ("KemikEncounter_S2_Renegade_Camp1", "Renegade Camp - Landing Platform", 'B'),
        ("CaligoEncounter_S2_Renegade_Camp1", "Renegade Camp - Cave Storage", 'B'),
        ("CaligoEncounter_S2_Renegade_Camp1", "Renegade Camp - Antenna", 'B'),
        ("CaligoEncounter_S2_Renegade_Camp1", "Renegade Camp - Turret", 'B'),
        ("KemikEncounter_S3_Renegade_LargeCamp1", "Large Renegade Camp", 'B'),
        ("Mission_Kemik_Bounty11", "Renegade Sandhopper", 'U'),
        ("Mission_Verdure_Bounty7", "Renegade Bullfrog AF-14", 'U'),
        ("Mission_Verdure_Bounty6", "Renegade Dropship", 'U'),
        ("Mission_Bounty9", "Renegade Centerline Dropship", 'U'),
        ("Mission_Bounty4_BlockadeRunner", "Renegade Blockade Runner", 'U'),
        ("Mission_Bounty10", "Renegade Tisiphone", 'U'),
        ("SpaceCargo_ArmedRenegadePathfinder", "Pathfinder SP - Renegade Ship", 'U'),
        // Not theirs in the game, but spacecraft they can use.
        ("Mission_ConcordiaResearchFacility - Edit", "Red Ship", 'U'),
        ("Mission_Bounty3_PirateBase", "Keen - Blockade Runner - Armed Rocket", 'U'),
        ("Mission_Bounty5_ArmedCargoShip", "Captured Eione Freighter", 'U'),
        ("Mission_Incident", "Gladius Prototype", 'U'),
        ("Mission_StrandedFreighter", "Freighter", 'U'),
        ("Mission_RenegadeSalvage", "Bullfrog SG-31 Grinder", 'U'),
        ("SpaceCargo_ArmedGladius", "Gladius - Armed Patrol Ship", 'U'),
        ("SpaceCargo_ArmedCenterlineC", "Centerline C - Armed Cargo Ship", 'U'),
        ("SpaceCargo_ArmedCenterlineH2", "Centerline H2 - Armed Cargo Ship", 'U'),
    };

    /// <summary>Grids of the survival world, and the file they were in when this was written.</summary>
    private static readonly (string World, string Grid, char Kind, string File)[] OfSurvival =
    {
        ("Survival", "AREV-E6", 'U', "69f0a5ca-a1a8-40fc-ae78-0811baeeb8c7"),
        ("Survival", "The Barn", 'B', "69f0a5ca-a1a8-40fc-ae78-0811baeeb8c7"),
        ("Survival", "Unpainted Fighter", 'U', "d44d7580-ac98-4225-ae5a-bd3af83b33ee"),
    };

    /// <summary>The game's only craft on wheels, the barn and a fighter, out of the survival world.</summary>
    public static async System.Collections.Generic.IAsyncEnumerable<Design> FromSurvival(RuleSettings rules)
    {
        foreach (var (world, name, kind, likely) in OfSurvival)
        {
            (string File, EntityBundle Bundle)? found = null;
            try { found = await AreaGrids.Find(world, name, likely); }
            catch (Exception ex) { Log.Write($"Vanilla design \"{name}\" left out: {ex.Message}"); }
            if (found is not { } there)
            {
                Log.Write($"Vanilla design \"{name}\" is not in {world}.");
                continue;
            }
            yield return Designs.From($"vanilla:{world}/{name}", name, there.Bundle, kind == 'B', rules, null, () => AreaGrids.Load(there.File, name));
        }
    }

    /// <summary>The picked designs, read one world at a time.</summary>
    /// <param name="renegades">Those of the renegades instead of ours.</param>
    public static async System.Collections.Generic.IAsyncEnumerable<Design> Defaults(GameWorldsComponent worlds, RuleSettings rules, bool renegades)
    {
        foreach (var group in (renegades ? OfRenegades : Picked.Where(p => ShippedDesigns.All.All(s => s.Replaces != $"{p.World}/{p.Grid}"))).GroupBy(p => p.World))
        {
            string world = group.Key;
            List<(string Name, EntityBundle Bundle)> grids;
            try { grids = await Read(worlds, world); }
            catch (Exception ex)
            {
                Log.Write($"Vanilla world {world} left out: {ex.Message}");
                continue;
            }
            foreach (var (_, name, kind) in group)
            {
                if (Biggest(grids, name) is not { } bundle)
                {
                    Log.Write($"Vanilla design \"{name}\" is not in {world}.");
                    continue;
                }
                string? odd = Odd.GetValueOrDefault($"{world}/{name}");
                // Only what it is gets remembered. The blocks are read again when it is used.
                yield return Designs.From($"{(renegades ? "renegade" : "vanilla")}:{world}/{name}", odd ?? name, bundle, kind == 'B', rules, null,
                    async () => Biggest(await Read(worlds, world), name)) with { Renegade = renegades, Odd = odd != null };
            }
        }
    }

    private static EntityBundle? Biggest(List<(string Name, EntityBundle Bundle)> grids, string name) =>
        grids.Where(g => g.Name == name).OrderByDescending(g => g.Bundle.Builders.Count).Select(g => g.Bundle).FirstOrDefault();

    /// <summary>Every grid of one of the game's worlds, each as a design of its own.</summary>
    public static async System.Threading.Tasks.Task<List<(string Name, EntityBundle Bundle)>> Read(GameWorldsComponent worlds, string world)
    {
        if (worlds.TryFindDefaultWorldContainerId(world) is not { } id || await SaveHelper.TryGetSaveAsync(id) is not { } container)
            return new();
        // The game's reader needs memory that only its own worker threads have. On any other it fails at random.
        await Keen.VRage.Library.Threading.Parallel.MoveTo();
        EntityBundle all;
        using (var reader = new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(container, Singleton<DefinitionManager>.Instance.GetPostProcessor<DefaultPrefabsPostProcessor>()))
            all = await reader.Deserialize();
        return Split(all);
    }

    /// <summary>Every grid of a world or an area with its name.</summary>
    public static List<(string Name, EntityBundle Bundle)> Split(EntityBundle all)
    {
        var found = new List<(string, EntityBundle)>();
        for (int r = 0; r < all.Roots; r++)
        {
            var root = all.Builders[r];
            if (!root.Has<CubeGridComponent>() || !root.Has<HierarchyComponent>())
                continue;
            var bundle = new EntityBundle();
            bundle.Add(root, all.Entities[r], isRoot: true);
            foreach (var child in root.GetChildren())
            {
                int i = all.IndexOf(child);
                bundle.Add(child, i < 0 ? null : all.Entities[i]);
            }
            bundle.AssignPivot(root.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform);
            Unlock(bundle);
            found.Add((root.OB<CubeGridComponent, CubeGridObjectBuilder>().DisplayName.ToString() ?? "", bundle));
        }
        return found;
    }

    /// <summary>Landing gear remembers what it was locked to. That stayed behind in the other world, and the game fails over it.</summary>
    public static void Unlock(EntityBundle bundle)
    {
        foreach (var builder in bundle.Builders)
            if (builder.Has<MagneticBlockComponent>())
            {
                var magnet = builder.OB<MagneticBlockComponent, MagneticBlockObjectBuilder>();
                magnet.LockedEntity = null;
                magnet.ReadyToLockEntity = null;
            }
    }

    /// <summary>Engine thread. The game's list of worlds it ships with.</summary>
    public static GameWorldsComponent Worlds() => ((GameCoreScene)Singleton<VRageCore>.Instance.Engine.Scene!.UserObject!).Single<GameWorldsComponent>();

    /// <summary>For development: lists every grid the game ships with, next to the logs.</summary>
    public static async System.Threading.Tasks.Task Survey(GameWorldsComponent worlds, string file, RuleSettings rules)
    {
        using var csv = new StreamWriter(file);
        string folder = Path.Combine(AppContext.BaseDirectory, "..", "GameData", "Vanilla", "Worlds");
        foreach (string name in Directory.EnumerateFiles(folder, ".container-info", SearchOption.AllDirectories).Select(f => Path.GetFileName(Path.GetDirectoryName(f)!)))
        {
            try
            {
                foreach (var (grid, bundle) in await Read(worlds, name))
                {
                    var d = Designs.From(name, grid, bundle, null, rules, null, null!);
                    var size = d.Bounds.Max - d.Bounds.Min;
                    if (d.Blocks.Sum(b => b.Count) < 15)
                        continue;
                    csv.WriteLine(string.Join("|", name, grid, d.Blocks.Sum(b => b.Count), (d.MassKg / 1000).ToString("0", CultureInfo.InvariantCulture) + "t",
                        FormattableString.Invariant($"{size.X:0}x{size.Y:0}x{size.Z:0}"), d.AsBuilding ? "B" : "U", d.Category.Title, d.Category.Complete));
                }
            }
            catch (Exception ex) { csv.WriteLine($"{name}|FAILED|{ex.GetType().Name}: {ex.Message.Split('\n')[0]}"); }
            csv.Flush();
        }
        csv.WriteLine("END");
        Log.Write("Survey of vanilla grids finished.");
    }
}