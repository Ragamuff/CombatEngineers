using Keen.VRage.DCS.ObjectBuilders;
using System.Text.Json;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>Something to place or edit: one of the game's own ships and bases, or one of the player's blueprints.</summary>
/// <param name="Key">Stays the same between sessions; the building/unit choice is stored under it.</param>
/// <param name="Bounds">Around the main grid, in its own space, metres.</param>
/// <param name="Own">Saved by the player from the editor or the command view.</param>
internal sealed record Design(string Key, string Name, IReadOnlyList<BlockTally> Blocks, float MassKg, bool AsBuilding,
    Classification Category, BoundingBox Bounds, object? Icon, Func<Task<EntityBundle?>> Load, bool Own = false)
{
    public string Group => DesignGroups.Of(Category);

    /// <summary>Where its thrusters push it, null without thrusters.</summary>
    public Thrust? Thrust { get; init; }

    /// <summary>A design of the renegades, only there while the player has switched sides.</summary>
    public bool Renegade { get; init; }

    /// <summary>One of the game's odd ones, like a wreck or a probe: for the player to change, the computer does not fly it.</summary>
    public bool Odd { get; init; }

    /// <summary>The parts its blocks are made of in the game, by item.</summary>
    public IReadOnlyDictionary<Guid, int> Cost { get; init; } = Costs.Nothing;

    /// <summary>Litres of oxygen and hydrogen that go into its tanks. A unit leaves its building with full ones, so they are part of its price.</summary>
    public IReadOnlyDictionary<Guid, int> Gas { get; init; } = Costs.Nothing;

    /// <summary>Its drills, also those on pistons and hinges, seen from the main grid.</summary>
    public IReadOnlyList<DrillHead> Drills { get; init; } = Array.Empty<DrillHead>();

    /// <summary>The connectors on its main grid.</summary>
    public IReadOnlyList<Port> Ports { get; init; } = Array.Empty<Port>();

    /// <summary>Metres of it below the floor of the editor, from its lowest block: that part goes into the ground.</summary>
    public double Under { get; init; }


    /// <summary>Whether the containers on its main grid are joined to the connectors. Null for tools and what was not read yet.</summary>
    public Links? Links { get; init; }

    /// <summary>Not a design but the tool that lays conveyors: true for liquids, false for solid things.</summary>
    public bool? Line { get; init; }

    /// <summary>The tool that runs cables.</summary>
    public bool Cable { get; init; }

    /// <summary>Something the selected building can make.</summary>
    public Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemRecipeDefinition? Recipe { get; init; }

    /// <summary>Somebody to train in the selected building: one of the names in Army.</summary>
    public string? Soldier { get; init; }

    /// <summary>Not a design but something to research.</summary>
    public Topic? Topic { get; init; }

    /// <summary>Nothing to place or to edit, but one of the tools.</summary>
    public bool IsTool => Line != null || Cable || Soldier != null || Topic != null;
}

/// <summary>
/// The designs on the bar: ships and bases of the game itself, and those the player saved here. They are kept
/// as blueprints of the game; designs.json lists which of those belong on the bar. Reading happens off the game's threads.
/// </summary>
internal static class Designs
{
    private static readonly string ChoiceFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "CombatEngineers", "designs.json");

    private static readonly object Gate = new();
    private static Dictionary<string, bool>? _choice;                         // under Gate
    private static readonly Dictionary<string, (DateTime Edited, Design Design)> Read = new(); // under Gate
    private static int _busy;
    private static volatile bool _again;
    private static volatile IReadOnlyList<Design> _all = Array.Empty<Design>();

    /// <summary>All the player's own, also one that is built in by now and therefore not on the bar twice.</summary>
    public static IReadOnlyList<Design> Saved { get; private set; } = Array.Empty<Design>();

    /// <summary>What is on the bar of either side.</summary>
    public static IReadOnlyList<Design> All => _all;

    /// <summary>What is on the bar of the side the player is on.</summary>
    public static IEnumerable<Design> OfSide => _all.Where(d => d.Renegade == DebugMenu.Renegades);

    /// <summary>The player's other blueprints. Not on the bar, but the editor can open them. Not read yet, so without blocks.</summary>
    public static IReadOnlyList<Design> Others { get; private set; } = Array.Empty<Design>();

    /// <summary>Blueprints the player subscribed to in the workshop. Like the others not read yet; they belong to somebody else, so what is made of them is saved as a new design.</summary>
    public static IReadOnlyList<Design> Subscribed { get; private set; } = Array.Empty<Design>();

    /// <summary>Any thread. Looks for new blueprints again soon.</summary>
    public static void Reread() => _again = _subscribedAgain = true;

    /// <summary>What the keys of subscribed blueprints begin with.</summary>
    public const string WorkshopKey = "workshop:";
    private static volatile bool _subscribedAgain = true; // their pictures are not read each time a design is saved

    /// <summary>Set from the engine thread.</summary>
    public static Keen.Game2.Simulation.RuntimeSystems.Serialization.GameWorldsComponent? Worlds;

    private static readonly List<Design> Vanilla = new(); // only touched by the one running refresh
    private static bool _vanillaRead;
    private static volatile bool _renegadesRead, _complete;

    /// <summary>All designs of the player's side are there.</summary>
    public static bool Complete => _complete;

    private static readonly HashSet<string> BuiltIn = new(); // likewise

    /// <summary>Client scene. Reads what is new or changed since last time.</summary>
    public static void Refresh(Session client, RuleSettings rules)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            _again = true;
            return;
        }
        _again = false;
        var blueprints = client.Get<IBlueprints>();
        var worlds = Worlds;
        _ = Task.Run(async () =>
        {
            try
            {
                await Keen.VRage.Library.Threading.Parallel.MoveTo(); // the game's readers only work on its own threads
                var own = await ReadBlueprints(blueprints, rules);

                Saved = own;
                own = own.Where(d => (!d.AsBuilding || !BuiltIn.Contains(d.Key)) && OnBar(d.Key)).ToList();
                if (!_vanillaRead && worlds != null)
                {
                    // Takes a while the first time, so they appear one by one.
                    Vanilla.Clear();
                    foreach (var info in ShippedDesigns.All)
                        try { Vanilla.Add(await ShippedDesigns.Read(info, rules)); }
                        catch (Exception ex) { Log.Write($"Built-in design \"{info.Name}\" left out: {ex}"); }
                    int builtIn = Vanilla.Count;
                    Show();
                    await foreach (var design in VanillaGrids.Defaults(worlds, rules, renegades: false))
                    {
                        Vanilla.Add(design);
                        Show();
                    }
                    await foreach (var design in VanillaGrids.FromSurvival(rules))
                    {
                        Vanilla.Add(design);
                        Show();
                    }
                    _vanillaRead = true;
                    Log.Write($"{builtIn} built-in designs read.");
                }
                if (!_renegadesRead && worlds != null && DebugMenu.Renegades)
                {
                    _renegadesRead = true;
                    await foreach (var design in VanillaGrids.Defaults(worlds, rules, renegades: true))
                    {
                        Vanilla.Add(design);
                        Show();
                    }
                }
                Show();
                _complete = _vanillaRead;
                if (_subscribedAgain)
                {
                    _subscribedAgain = false;
                    await ReadSubscribed(blueprints);
                }
                foreach (var d in _all.Where(d => d.AsBuilding && !d.Category.Complete))
                    Log.Write($"Not a whole building: \"{d.Name}\", {d.Category.Title}: {string.Join("; ", d.Category.Reasons.Where(r => r.State is LineState.Missing or LineState.Wrong).Select(r => $"{r.Block} x{r.Count} {r.Role}"))}");
                Log.Write($"Designs: {own.Count} own, {Vanilla.Count} default, {Others.Count} other blueprints, {Subscribed.Count} from the workshop.");

                void Show() => _all = own.Concat(Vanilla.Select(v => Sorted(v, Chosen(v.Key) ?? v.AsBuilding, rules))).ToArray();
            }
            catch (Exception ex) { Log.Write($"Reading blueprints failed: {ex}"); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
    }

    /// <summary>A refresh was asked for while one was running.</summary>
    public static bool WantsRefresh => (_again || DebugMenu.Renegades && !_renegadesRead && Worlds != null) && Volatile.Read(ref _busy) == 0;

    /// <summary>Steam may be slow or away, and then the others are there all the same.</summary>
    private static async Task ReadSubscribed(IBlueprints blueprints)
    {
        var found = new List<Design>();
        try
        {
            await foreach (var blueprint in blueprints.EnumerateAllAsync(UGCEnumerationFlags.IncludeExternal))
                try
                {
                    string key = WorkshopKey + blueprint.Id.Id;
                    found.Add(new Design(key, blueprint.Meta.BaseMetadata?.Title ?? key, Array.Empty<BlockTally>(), 0, false, FromWorkshop, default, await blueprint.LoadIconAsync(blueprints),
                        async () => (await blueprint.TryLoadGridAsync(blueprints))?.Bundle));
                }
                catch (Exception ex) { Log.Write($"Workshop blueprint \"{blueprint.Id.Id}\" left out: {ex.Message}"); }
        }
        catch (Exception ex) { Log.Write($"Reading the workshop failed: {ex.Message}"); }
        Subscribed = found.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static readonly Classification FromWorkshop = new("From the workshop", false, false, Array.Empty<ReasonLine>());

    private static async Task<List<Design>> ReadBlueprints(IBlueprints blueprints, RuleSettings rules)
    {
        var found = new List<Design>();
        var others = new List<Design>();
        await foreach (var blueprint in blueprints.EnumerateAllAsync(UGCEnumerationFlags.IncludeLocal))
        {
            string key = blueprint.Id.Id;
            try
            {
                string title = blueprint.Meta.BaseMetadata?.Title ?? key;
                if (Chosen(key) is not { } building)
                {
                    others.Add(new Design(key, title, Array.Empty<BlockTally>(), 0, false, NotRead, default, await blueprint.LoadIconAsync(blueprints), Load));
                    continue;
                }
                var edited = blueprint.Meta.LastEdited;
                if (ShippedDesigns.IsSame(key, edited)) BuiltIn.Add(key);
                else BuiltIn.Remove(key);
                Design? known = null;
                lock (Gate)
                    if (Read.TryGetValue(key, out var had) && had.Edited == edited)
                        known = had.Design;
                if (known == null)
                {
                    var bundle = await blueprint.TryLoadGridAsync(blueprints);
                    if (bundle == null || !bundle.GridRoot.Has<CubeGridComponent>())
                    {
                        Log.Write($"Blueprint \"{key}\" left out: it can't be loaded.");
                        continue;
                    }
                    known = From(key, title, bundle.Bundle, building, rules, await blueprint.LoadIconAsync(blueprints), Load) with { Own = true };
                    lock (Gate) Read[key] = (edited, known);
                }
                found.Add(Sorted(known, building, rules) with { Renegade = OfRenegades.Has(key) });

                async Task<EntityBundle?> Load() => (await blueprint.TryLoadGridAsync(blueprints))?.Bundle;
            }
            catch (Exception ex) { Log.Write($"Blueprint \"{key}\" left out: {ex.Message}"); }
        }
        Others = others.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        return found.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static readonly Classification NotRead = new("Your blueprint", false, false, Array.Empty<ReasonLine>());

    /// <summary>The blocks by kind and size, and what they weigh.</summary>
    public static (List<BlockTally> Blocks, float MassKg) Count(IEnumerable<CubeBlockDefinition> cubes)
    {
        var counts = new Dictionary<(string, float), int>();
        float mass = 0;
        foreach (var block in cubes)
        {
            mass += block.Mass;
            var kind = ((string)block.UIData.Name ?? "", block.DisplaySize);
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
        }
        return (counts.Select(c => new BlockTally(c.Key.Item1, c.Key.Item2, c.Value)).ToList(), mass);
    }

    /// <summary>Counts the blocks of a bundle and sorts it. <paramref name="building"/> null: decided by whether it can move.</summary>
    public static Design From(string key, string name, EntityBundle bundle, bool? building, RuleSettings rules, object? icon, Func<Task<EntityBundle?>> load)
    {
        var cubes = new List<CubeBlockDefinition>();
        var joints = new List<(EntityObjectBuilder, Entity?, Place)>();
        var drills = new List<DrillHead>();
        var gas = new Dictionary<Guid, double>();
        var ports = new List<Port>();

        var pipes = new Pipes();
        var thrusts = new Thrusts();
        double pistons = 0;
        Place main = EditorSheet.Standing(bundle.RootBuilders[0]).Inverse;
        foreach (var root in bundle.RootBuilders.ToArray())
        {
            if (!root.Has<HierarchyComponent>())
                continue;
            Place at = main * EditorSheet.Standing(root);
            foreach (var child in root.GetChildren())
                if (child.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } block)
                {
                    cubes.Add(block);
                    if (BlockSettings.TankOf(child) is { } tank)
                        gas[tank.Gas] = gas.GetValueOrDefault(tank.Gas) + tank.Room;
                    var standsIn = child.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
                    thrusts.Add((string)block.UIData.Name ?? "", child.Definition, at * new Place((Vector3D)standsIn.Position, standsIn.Orientation));

                    pistons += Ores.PistonReach(child.Definition);
                    if (ReferenceEquals(root, bundle.RootBuilders[0]))
                    {
                        var stands = child.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
                        pipes.Add((string)block.UIData.Name ?? "", child.Definition, new Place((Vector3D)stands.Position, stands.Orientation));
                    }
                    if (ReferenceEquals(root, bundle.RootBuilders[0]) && Game.Ports.Of(child) is { } port)
                        ports.Add(port);
                    if (Ores.DrillOf(child) is { } drill)
                        drills.Add(drill with { At = at.Point(drill.At) });
                    if (BlockSettings.Find<MechanicalBlockObjectBuilder>(child) is { ConnectedEntity: not null })
                        joints.Add((child, bundle.IndexOf(child) is >= 0 and var i ? bundle.Entities[i] : null, at));
                }
        }
        try { Joints.Learn(joints); }
        catch (Exception ex) { Log.Write($"Joints of \"{name}\" not measured: {ex.Message}"); }
        var (blocks, mass) = Count(cubes);
        bool asBuilding = building ?? !GridRules.CanMove(blocks);
        drills = drills.ConvertAll(d => d with { Down = pistons + (asBuilding ? rules.AutoMiningMetres : 0) });
        if (pipes.Find() is { Dig: false } or { Boil: false } or { Dry: false } or { Wet: false } or { Gas: false } || asBuilding && pipes.Find() is { Weld: false })
            foreach (string line in pipes.Explain())
                Log.Write($"Conveyors of \"{name}\": {line}");
        var bounds = CubeGridCoords.GridToLocal(ComplexTopologyAggregator.GetBoundingBox(bundle.RootBuilders[0]));
        var thrust = thrusts.Find();
        return new Design(key, name, blocks, mass, asBuilding, GridRules.Classify(blocks, mass, asBuilding, rules, links: pipes.Find(), thrust: thrust, design: true), bounds, icon, load) { Links = pipes.Find(), Drills = drills, Ports = ports, Under = UnderOf(key), Thrust = thrust, Cost = Treasury.Of(cubes), Gas = gas.ToDictionary(g => g.Key, g => (int)Math.Ceiling(g.Value)) };
    }

    private static Design Sorted(Design design, bool asBuilding, RuleSettings rules) =>
        design with { AsBuilding = asBuilding, Category = GridRules.Classify(design.Blocks, design.MassKg, asBuilding, rules, links: design.Links, thrust: design.Thrust, design: true) };

    /// <summary>Switches a design between building and unit and remembers it.</summary>
    public static Design Toggle(Design design, RuleSettings rules)
    {
        var changed = Sorted(design, !design.AsBuilding, rules);
        Remember(design.Key, changed.AsBuilding);
        _all = _all.Select(d => d.Key == design.Key ? changed : d).ToArray();
        return changed;
    }

    // ------------------------------------------------------------------ saving a grid

    /// <summary>Client scene. Saves a grid from the world as a blueprint of the game, so it also shows in the game's own list.</summary>
    public static void Save(Session client, ScannedGrid grid, Action<string> note)
    {
        _ = SaveAsync(client, grid, note);
    }

    private static async Task SaveAsync(Session client, ScannedGrid grid, Action<string> note)
    {
        try
        {
            string name = string.IsNullOrWhiteSpace(grid.Name) ? grid.Category.Title.Replace(":", "") : grid.Name.Trim();
            note($"Saving \"{name}\"...");
            var tool = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<BlockPlacerEntityComponentDefinition>().First();
            var copied = (await BlockPlacerNetworkStories.TryCopy(grid.Entity, tool.CopyMode)).Value;
            if (copied == null)
            {
                note("The game did not allow copying this grid.");
                return;
            }
            note(await SaveBundle(client, name, copied.Bundle, grid.AsBuilding, null) == null
                ? "The blueprint could not be created." : $"Saved \"{name}\" to the blueprint bar.");
        }
        catch (Exception ex)
        {
            note("Saving failed, see the log.");
            Log.Write($"Saving a design failed: {ex}");
        }
    }

    /// <summary>Writes a blueprint with a picture of what is on screen now and puts it on the bar. Gives its id, or null if it failed.</summary>
    /// <param name="over">Id of the player's design to replace, or null for a new one.</param>
    /// <param name="onBar">Also show it on the bar. A replaced one stays there if it was.</param>
    /// <param name="under">Metres of it below the floor of the editor.</param>
    public static async Task<string?> SaveBundle(Session client, string name, EntityBundle bundle, bool building, string? over, bool onBar = true, double under = 0, bool picture = true)
    {
        var blueprints = client.Get<IBlueprints>();
        BlueprintWriter? writer = null;
        if (over != null)
            await foreach (var blueprint in blueprints.EnumerateAllAsync(UGCEnumerationFlags.IncludeLocal))
                if (blueprint.Id.Id == over)
                {
                    writer = await blueprint.TryGetWriter();
                    break;
                }
        writer ??= await blueprints.CreateAsync(name);
        if (writer == null)
            return null;
        writer.UserInfo.DisplayName = name;
        if (LooseEnds.Cut(bundle) is { Count: > 0 } cut)
            Log.Write($"\"{name}\": left out links to blocks that are not in it: {string.Join(", ", cut.GroupBy(c => c).Select(g => $"{g.Count()} x {g.Key}"))}.");
        await writer.UpdateGridData(bundle);
        if (picture)
        {
            try { await writer.TakeScreenshotAsync(client); }
            catch (Exception ex) { Log.Write($"No picture for \"{name}\": {ex.Message}"); }
        }
        await writer.CommitAsync();
        string key = writer.Blueprint.Id.Id;
        lock (Gate) Read.Remove(key);
        Overlay.ForgetPictures();
        if (over == null || onBar || Chosen(key) == null)
            SetOffBar(key, !onBar);
        if (over == null)
            OfRenegades.Set(key, DebugMenu.Renegades);
        Remember(key, building);
        SetUnder(key, under);
        _again = true;
        Log.Write($"Saved design \"{name}\" as {key}.");
        return key;
    }

    /// <summary>Deletes a blueprint the player saved, for good. Null if it worked, else what went wrong.</summary>
    public static async Task<string?> Delete(Session client, string key)
    {
        var blueprints = client.Get<IBlueprints>();
        await foreach (var blueprint in blueprints.EnumerateAllAsync(UGCEnumerationFlags.IncludeLocal))
        {
            if (blueprint.Id.Id != key)
                continue;
            if (blueprint.Id.UGCItemId.HasValue)
                return "It is published. Delete it in the game's own blueprint list.";
            if (await blueprint.TryGetWriter() is not { } writer || !await writer.DeleteAsync())
                return "The game did not allow deleting it.";
            break;
        }
        SetOffBar(key, false);
        OfRenegades.Set(key, false);
        lock (Gate)
        {
            Read.Remove(key);
            if (Choices().Remove(key))
                WriteChoices();
        }
        Saved = Saved.Where(d => d.Key != key).ToArray();
        _all = _all.Where(d => d.Key != key).ToArray();
        _again = true;
        Log.Write($"Deleted design {key}.");
        return null;
    }

    // ------------------------------------------------------------------ on the bar or not

    private static readonly KeyFile Off = new("not-on-bar.json"), OfRenegades = new("renegade-designs.json");

    /// <summary>Remembers for some designs that something is so, in a file beside designs.json. Any thread.</summary>
    private sealed class KeyFile(string name)
    {
        private readonly string _path = Path.Combine(Path.GetDirectoryName(ChoiceFile)!, name);
        private HashSet<string>? _keys;

        public bool Has(string key)
        {
            lock (this) return Keys().Contains(key);
        }

        public void Set(string key, bool on)
        {
            lock (this)
            {
                if (!(on ? Keys().Add(key) : Keys().Remove(key)))
                    return;
                try { File.WriteAllText(_path, JsonSerializer.Serialize(_keys, new JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { Log.Write($"{name} not written: {ex.Message}"); }
            }
        }

        private HashSet<string> Keys()
        {
            if (_keys != null)
                return _keys;
            try { _keys = File.Exists(_path) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_path)) : null; }
            catch (Exception ex) { Log.Write($"{name} not used: {ex.Message}"); }
            return _keys ??= new();
        }
    }

    /// <summary>Whether a saved design of the player is on the bar.</summary>
    public static bool OnBar(string key)
    {
        lock (Gate) return Choices().ContainsKey(key) && !Off.Has(key);
    }

    /// <summary>Puts a blueprint of the player on the bar or takes it off. Taken off it stays saved and the editor still lists it.</summary>
    public static void PutOnBar(string key, bool building, bool on)
    {
        SetOffBar(key, !on);
        Remember(key, building);
        _again = true;
    }

    private static void SetOffBar(string key, bool off) => Off.Set(key, off);

    // ------------------------------------------------------------------ building/unit choice

    private static bool? Chosen(string key)
    {
        lock (Gate) return Choices().TryGetValue(key, out bool building) ? building : null;
    }

    private static void Remember(string key, bool building)
    {
        lock (Gate)
        {
            Choices()[key] = building;
            WriteChoices();
        }
    }

    private static readonly string FloorFile = Path.Combine(Path.GetDirectoryName(ChoiceFile)!, "floors.json");
    private static Dictionary<string, double>? _under; // under Gate

    /// <summary>Any thread. Metres of a saved design below the floor of the editor, 0 if none.</summary>
    public static double UnderOf(string? key)
    {
        if (key == null)
            return 0;
        lock (Gate)
        {
            if (_under == null)
            {
                try { _under = File.Exists(FloorFile) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FloorFile)) : null; }
                catch (Exception ex) { Log.Write($"floors.json not used: {ex.Message}"); }
                _under ??= new();
            }
            return _under.GetValueOrDefault(key);
        }
    }

    private static void SetUnder(string key, double under)
    {
        UnderOf(key); // read first
        lock (Gate)
        {
            if (under <= 0.01 ? !_under!.Remove(key) : _under!.TryGetValue(key, out double was) && Math.Abs(was - under) < 0.01)
                return;
            if (under > 0.01)
                _under![key] = under;
            try { File.WriteAllText(FloorFile, JsonSerializer.Serialize(_under, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) { Log.Write($"floors.json not written: {ex.Message}"); }
        }
    }

    private static void WriteChoices()
    {
        try { File.WriteAllText(ChoiceFile, JsonSerializer.Serialize(_choice, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Log.Write($"designs.json not written: {ex.Message}"); }
    }

    private static Dictionary<string, bool> Choices()
    {
        if (_choice != null)
            return _choice;
        try { _choice = File.Exists(ChoiceFile) ? JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(ChoiceFile)) : null; }
        catch (Exception ex) { Log.Write($"designs.json not used: {ex.Message}"); }
        return _choice ??= new();
    }
}