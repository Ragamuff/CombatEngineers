using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>What a side knows and works on. Never changed, only replaced.</summary>
internal sealed record Studies(IReadOnlyDictionary<string, double> Progress, string? Topic)
{
    public static readonly Studies None = new(new Dictionary<string, double>(), null);
}

/// <summary>
/// Research modules make notes to order, into the containers of their building; the topic somebody chose takes them out of the
/// containers of all buildings again. What it unlocks is asked for here. The opponent goes by the same rules, but
/// its notes never lie in a container.
/// </summary>
internal static class Research
{
    private static readonly Dictionary<Vector3D, Writing> Begun = new(); // server thread
    private static double _last, _passed;                                // server thread, in seconds

    /// <summary>Any thread. Whoever plays the renegades, or unlocked everything, knows all of it.</summary>
    public static bool Knows(string topic, Team hostile = default) =>
        !FactoryWorld.LoadingOurs || !hostile && (DebugMenu.UnlockAll || DebugMenu.Renegades) || ResearchRules.Done(WorldState.StudiesOf(hostile).Progress, topic);

    /// <summary>What has to be researched before a design can be built, or null.</summary>
    public static string? Later(Design design) => GridRules.Later(design.Blocks, t => Knows(t), design.AsBuilding ? null : design.Category.Title);

    // ------------------------------------------------------------------ the bar, input step

    public static readonly IReadOnlyList<Design> Tiles = ResearchRules.Topics.Select(t => new Design($"topic:{t.Name}", t.Name, Array.Empty<BlockTally>(), 0, false,
        new Classification(t.Name, false, true, Array.Empty<ReasonLine>(), DesignGroups.Topics), default, null, () => System.Threading.Tasks.Task.FromResult<EntityBundle?>(null)) { Topic = t }).ToArray();

    public static string? Current => WorldState.StudiesOf(DebugMenu.Renegades).Topic;

    public static string Title(Topic topic) => ResearchRules.Title(WorldState.StudiesOf(DebugMenu.Renegades).Progress, topic, Current == topic.Name);

    public static string? Why(Topic topic) => ResearchRules.Why(WorldState.StudiesOf(DebugMenu.Renegades).Progress, topic);

    /// <summary>The tile was clicked: this is researched next. What was begun before keeps its notes.</summary>
    public static void Choose(Topic topic)
    {
        if (Why(topic) is { } why)
        {
            BuildTool.Say($"{topic.Name}: {char.ToLowerInvariant(why[0])}{why[1..]}.", 3);
            return;
        }
        WorldState.ChangeStudies(DebugMenu.Renegades, s => s with { Topic = topic.Name });
        BuildTool.Say($"{topic.Name}: research begins. It takes {topic.Notes} notes Mk{topic.Mark}.", 3);
        Census.Soon();
    }

    public static void Stop(Topic topic)
    {
        if (Current != topic.Name)
            return;
        WorldState.ChangeStudies(DebugMenu.Renegades, s => s with { Topic = null });
        BuildTool.Say($"{topic.Name}: research stopped. Its notes are kept.", 3);
    }

    /// <summary>Any thread. What a research building does, for its window.</summary>
    public static IEnumerable<string> LinesOf(ScannedGrid grid)
    {
        if (grid.Category.Group != DesignGroups.Research)
            return Array.Empty<string>();
        return new[] { ResearchRules.Of(Current) is { } topic ? $"Researches {topic.Name}: {ResearchRules.Title(WorldState.StudiesOf(DebugMenu.Renegades).Progress, topic, false)}" : "Researches nothing: choose a topic in the bar below" };
    }

    // ------------------------------------------------------------------ server thread

    public static void Forget()
    {
        Begun.Clear();
        _last = 0;
        lock (Gate)
            (_left, _hit) = (ResearchRules.ShieldPoints, double.NegativeInfinity);
    }

    /// <summary>What the modules of a building write now, by the building's place. Server thread.</summary>
    private sealed class Writing
    {
        public ItemRecipeDefinition? Recipe; // its material is already taken
        public double Done;                  // seconds of work in it
    }

    /// <summary>Every two seconds, with all grids of the player.</summary>
    public static void Update(IReadOnlyList<Counted> grids)
    {
        double now = RtsView.Now;
        _passed = _last == 0 ? 0 : Math.Clamp(now - _last, 0, 5);
        _last = now;
        if (!FactoryWorld.LoadingOurs)
            return;
        Read();
        // Its topics take the notes as they are written.
        foreach (var team in Team.Rivals)
        {
            int theirs = Fleet.Ships.Count(s => s.Side == team.Side && s is { Moves: false, Category: { Complete: true, Group: DesignGroups.Research } });
            if (theirs > 0 && ResearchRules.Next(WorldState.StudiesOf(team).Progress) is { } next)
                Advance(team, next, ResearchRules.Uses(WorldState.StudiesOf(team).Progress, next, theirs * RtsView.Rules.NotesPerMinute * _passed / 60));
        }
    }

    private static ItemRecipeDefinition[]? _recipes;

    /// <summary>The five kinds of notes, or none while the game does not know them.</summary>
    private static ItemRecipeDefinition[] Recipes => _recipes ??= BlockCopies.NotesRecipes.Select(id => Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemRecipeDefinition>(id, out var found) ? found : null).OfType<ItemRecipeDefinition>().ToArray();

    /// <summary>
    /// The modules are no machines of the game, so their work is done here, to order like that of machines: material out
    /// of the containers of the building and of what is connected, and the notes back into the building's.
    /// </summary>
    /// <returns>Null if the building has no module.</returns>
    public static Plant? Work(Counted grid)
    {
        if (!FactoryWorld.LoadingOurs || grid.Category is not { Complete: true, Group: DesignGroups.Research } || Recipes.Length == 0)
            return null;
        int modules = 0, work = 0;
        foreach (var part in Economy.Parts(grid.Grid))
            part.VisitAllBlocksWithComponent<PowerableBlockComponent>(b =>
            {
                if ((string)b.Definition.UIData.Name != GridRules.ResearchModule)
                    return;
                if (!b.Enabled)
                    b.Enabled = true; // switched off in its design
                modules++;
                work += b.Supplied ? 1 : 0;
            }, includeSubgrids: false);
        var lines = new List<string>();
        if (!Begun.TryGetValue(grid.At, out var writing))
            Begun[grid.At] = writing = new Writing();
        string? stops = work == 0 ? "Writes no notes: no electricity" : null;
        double left = work * _passed;
        var stock = Fleet.StockOf(grid.Grid);
        var containers = stock.All;
        while (stops == null && left > 0)
        {
            if (writing.Recipe == null)
            {
                var missing = new List<string>();
                writing.Recipe = Begin(grid.At, stock, missing);
                writing.Done = 0;
                if (writing.Recipe == null)
                {
                    stops = missing.Count > 0 ? "Waits for " + string.Join(", ", missing.Distinct().Take(4)) : "Writes no notes: press Production";
                    break;
                }
            }
            double needs = writing.Recipe.TimeToConvert.TotalSeconds - writing.Done;
            if (left < needs)
            {
                writing.Done += left;
                break;
            }
            left -= needs;
            writing.Done += needs;
            var note = writing.Recipe.Outputs[0].Item;
            if (!containers.Any(c => { var before = c.CountItem(note); c.AddItemByDef(note, null, (FixedPoint)1); return c.CountItem(note) > before; }))
                stops = "Writes no notes: its containers are full"; // the finished one waits
            else
                writing.Recipe = null;
        }
        lines.Add(stops ?? $"Writes {BlockCatalog.Text(writing.Recipe?.Outputs[0].Item.DisplayName ?? default)}{(modules > 1 ? $" in {work} modules" : "")}{(work < modules ? $", {modules - work} have no electricity" : "")}");
        return new Plant(grid.At, Recipes, lines);
    }

    /// <summary>Takes the material of the first ordered kind there is enough for.</summary>
    private static ItemRecipeDefinition? Begin(Vector3D at, Fleet.Stock stock, List<string> missing)
    {
        foreach (var order in WorldState.WorksAt(at))
        {
            if (Recipes.FirstOrDefault(r => r.Guid == order.Recipe) is not { } recipe)
                continue;
            var material = recipe.Inputs.Select(i => (i.Item, Need: (double)i.Amount, From: From(stock.For(i.Item), i.Item))).ToList();
            var few = material.Where(m => m.From.Sum(c => (double)c.CountItem(m.Item)) < m.Need - 1e-6).ToList();
            if (few.Count > 0)
            {
                missing.AddRange(few.Select(m => BlockCatalog.Text(m.Item.DisplayName)));
                continue;
            }
            foreach (var (item, need, from) in material)
            {
                double owed = need;
                foreach (var container in from)
                    if (owed > 1e-6)
                        owed -= (double)container.RemoveItemByDef(item, (FixedPoint)Math.Min(owed, (double)container.CountItem(item))).Amount;
            }
            WorldState.ChangeWorks(at, all => ProductionRules.Started(all, recipe.Guid, 1));
            return recipe;
        }
        return null;
    }

    /// <summary>The containers of the building with this, then those that conveyors and docked connectors lead to.</summary>
    private static List<InventoryComponent> From(List<InventoryComponent> own, ItemDefinition item)
    {
        var found = own.Where(c => c.CountItem(item) > 0).ToList();
        foreach (var container in own)
            foreach (var other in SteamPower.Reachable(container, item, back: true))
                if (!found.Contains(other) && other.Entity.TryGet<CubeBlockComponent>() is { } block && GridRules.IsContainer((string)block.Definition.UIData.Name ?? ""))
                    found.Add(other);
        return found;
    }

    /// <summary>The player's topic takes its kind of notes out of their containers.</summary>
    private static void Read()
    {
        var studies = WorldState.StudiesOf(false);
        if (ResearchRules.Of(studies.Topic) is not { } topic || !Singleton<DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(BlockCopies.Notes[topic.Mark - 1], out var notes))
            return;
        double wanted = Math.Ceiling(ResearchRules.Uses(studies.Progress, topic, double.MaxValue)), got = 0;
        foreach (var container in wanted > 0 ? Fleet.Storages(false) : new List<InventoryComponent>())
        {
            double take = Math.Min(wanted - got, Math.Floor((double)container.CountItem(notes)));
            if (take >= 1)
                got += (double)container.RemoveItemByDef(notes, (FixedPoint)take).Amount;
        }
        Advance(false, topic, got);
    }

    private static void Advance(Team hostile, Topic topic, double notes)
    {
        if (notes <= 0)
            return;
        WorldState.ChangeStudies(hostile, s => s with { Progress = new Dictionary<string, double>(s.Progress) { [topic.Name] = Math.Min(topic.Notes, s.Progress.GetValueOrDefault(topic.Name) + notes) } });
        if (!ResearchRules.Done(WorldState.StudiesOf(hostile).Progress, topic.Name))
            return;
        Log.Write($"{SideText.NameOf(hostile)}: researched {topic.Name}.");
        if (hostile)
            return;
        WorldState.ChangeStudies(false, s => s.Topic == topic.Name ? s with { Topic = null } : s);
        BuildTool.Say($"{topic.Name} researched: {char.ToLowerInvariant(topic.What[0])}{topic.What[1..]}. Choose the next topic.", 10);
    }

    // ------------------------------------------------------------------ the commander's shield

    private static readonly object Gate = new();
    private static double _left = ResearchRules.ShieldPoints, _hit = double.NegativeInfinity; // under Gate

    private static double ShieldLeft => ResearchRules.ShieldNow(_left, RtsView.Now - _hit);

    /// <summary>What gets through the shield.</summary>
    public static float Shielded(float damage)
    {
        if (damage <= 0 || !Knows(ResearchRules.Shield))
            return damage;
        lock (Gate)
        {
            double takes = Math.Min(ShieldLeft, damage);
            (_left, _hit) = (ShieldLeft - takes, RtsView.Now);
            return (float)(damage - takes);
        }
    }

    /// <summary>For the commander's window, null without one.</summary>
    public static string? ShieldText
    {
        get
        {
            if (!Knows(ResearchRules.Shield))
                return null;
            lock (Gate) return $"Shield: {ShieldLeft:0} of {ResearchRules.ShieldPoints:0}";
        }
    }
}
