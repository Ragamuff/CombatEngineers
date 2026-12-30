using System.Collections.Immutable;
using System.Reflection;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.RuntimeSystems;
using Keen.Game2.Client.UI.Shared.UGC;
using Keen.Game2.Client.UI.Shared.UGC.Scenario;
using Keen.Game2.Simulation.WorldObjects.Characters.AnimationsBlackboard;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Animation.Client.GameObjects;
using Keen.VRage.Animation.Client.Data;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The mode's own entry in the game's scenario list. It starts from the game's Classic Survival world
/// (planet Verdure, a drop pod, no story), under our own name. No game files are changed.
/// Once the commander has landed, our world runs in creative: oxygen, hydrogen and energy don't run out
/// and building is free. Unlike normal creative, the commander can still be hurt and killed.
/// </summary>
internal static class FactoryWorld
{
    private const string BaseWorld = "ClassicSurvival";
    private const string MenuName = "Combat Engineers: Factory";
    private const string SaveName = "Combat Engineers Factory"; // the game doesn't allow ':' in save names

    public static PropertyInfo? Scenarios, ModifiableInCreative;

    private static Scenario? _ours;
    private static DateTime _startedAt;
    private static volatile bool _loadingOurs, _fresh; // fresh: started new, not loaded

    // Client scene only, except the reset in Tick.
    private static volatile Session? _session;
    private static bool _ourSession, _creativeDone;
    private static readonly List<StatDefinition> Unfrozen = new(); // locked

    /// <summary>Engine thread, 1 Hz. Adds the entry once the game's definitions are loaded.</summary>
    public static void Tick()
    {
        if (Sessions.Client == null)
            FreezeHealthAgain();
        MoveLikePlayers();
        if (_ours != null || Scenarios == null
            || !Singleton<DefinitionManager>.Instance.TryGetConfiguration<ScenarioConfiguration>(out var config)
            || config.Scenarios.IsDefaultOrEmpty)
            return;

        var template = config.Scenarios.FirstOrDefault(s => s.Save.SaveName == BaseWorld);
        if (template == null)
            throw new InvalidOperationException($"the game no longer has the {BaseWorld} world");
        var ours = new Scenario
        {
            // Text without a translation is shown as it is.
            Name = LocKey.FromString(MenuName),
            Description = LocKey.FromString("ALPHA, work in progress: expect bugs and unfinished things. Build a base, design your own units and lead them from the command view (F8)."),
            Author = LocKey.FromString("Combat Engineers"),
            Save = template.Save,
            Background = ShippedDesigns.Picture("Pictures/story5.png", "world") is Keen.VRage.Library.Utils.ResourceHandle<Keen.VRage.Core.Render.GUIAsset> picture ? picture : template.Background,
        };
        Scenarios.SetValue(config, config.Scenarios.Insert(0, ours));
        _ours = ours;
        Log.Write($"World \"{MenuName}\" added to the scenario list.");
    }

    private static string? NameOf(IUGCItemViewModel item) => item is ScenarioViewModel s ? (string)s.Model.Name : null;

    /// <summary>By name: the game may have copied its scenario list since we added the entry.</summary>
    public static bool IsEntry(IUGCItemViewModel item) => NameOf(item) == MenuName;

    /// <summary>UI thread: the player started an entry of the scenario list, by double click or from its details page.</summary>
    public static void OnStart(IUGCItemViewModel item)
    {
        string? entry = NameOf(item);
        _startedAt = entry == MenuName ? DateTime.UtcNow : default;
        Log.Write($"World list: starting \"{entry ?? item.ID}\".");
    }

    /// <summary>Any thread. Our world, started new and not loaded from a save.</summary>
    public static bool Fresh => _fresh;

    /// <summary>The load that follows gets our name, so its saves are ours too and not "Classic Survival".</summary>
    public static void OnLoad(ref WorldLoadArgs args)
    {
        bool ours = DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(30);
        _startedAt = default;
        _builder = null;
        _fresh = ours;
        // A saved world of ours needs our ores too, and it has to be known before its planet is made.
        _loadingOurs = ours || args.SaveId is { } save && save.ToString().StartsWith(SaveName, StringComparison.Ordinal);

        if (_loadingOurs && !ours)
            Log.Write($"Loading our world \"{args.SaveId}\".");
        if (!ours)
            return;
        args.OverrideDisplayName = SaveName;
        Log.Write("Starting our own world.");
        Census.Soon();
    }

    /// <summary>Client scene, every frame: sets our world up once the commander is in it.</summary>
    private static bool _god;

    public static void Step(Session session)
    {
        if (!ReferenceEquals(session, _session))
        {
            FreezeHealthAgain();
            _session = session;
            _creativeDone = false;
            _builder = null;
            StartOutpost.Forget();
            // A new world only gets its name with the first save; a loaded save already has it.
            _ourSession = IsOurs(session);
        }
        Builder(session);
        if (_ourSession && _creativeDone && _god != DebugMenu.God)
        {
            // Creative keeps the health as it is; that is all it takes.
            _god = DebugMenu.God;
            if (_god)
                FreezeHealthAgain();
            else
                UnfreezeHealth();
            Log.Write($"God mode {(_god ? "on" : "off")}.");
        }
        if (_ourSession && _creativeDone && Hooks.Build.On && session.Get<ClientPlayersSessionComponent>().LocalPlayerController?.GetTopObservableEntity() is { } commander_)
            StartOutpost.Step(session, commander_);
        // Their kit is in the bag they start with, like the game's own tools; older bodies get what they lack. Nothing is drawn for them.
        if (_ourSession && _creativeDone && Hooks.Soldiers.On && session.Get<ClientPlayersSessionComponent>().LocalPlayerController?.GetTopObservableEntity() is { } body_ && body_.TryGet<CharacterComponent>() != null)
            Army.EquipPlayers();
        if (!_ourSession || _creativeDone)
            return;

        // Not before they have a body: a creative start skips the drop pod.
        var players = session.Get<ClientPlayersSessionComponent>();
        var body = players.LocalPlayerController?.GetTopObservableEntity();
        if (body == null || body.TryGet<CharacterComponent>() == null && body.TryGet<CubeGridComponent>() == null)
            return;

        // Red begins on the other planet. The game has usually put them there already.
        if (_fresh && Lobby.Chosen.Red && !OreWorld.AtRedStart(session, body))
            return;
        _creativeDone = true;
        RtsView.OpenSoon();
        OreWorld.CommanderAt(body.Data.GetWorldTransform().Position);
        _god = false; // looked at again on the next step
        UnfreezeHealth();
        var mode = session.Get<GameModeSessionComponent>();
        var commander = players.LocalPlayerIdentity;
        if (!mode.IsPersonalCreative(commander))
            mode.SetCreative(commander, true).Task.SkipWait(); // the game's own switch, carried out by the server
        Log.Write("Our world: creative on, commander can be hurt.");
        // The player places the first population centre themselves.
    }

    /// <summary>The commander while they are alive in our world, with the client's and the server's side of it.</summary>
    private sealed record BuilderOf(IdentityId Who, GameModeSessionComponent Client, GameModeSessionComponent Server);
    private static BuilderOf? _builder; // replaced as a whole
    private static int _placing;

    private static void Builder(Session session)
    {
        var players = session.Get<ClientPlayersSessionComponent>();
        // Without a body they come back as creative players do, not in a drop pod.
        bool lives = _ourSession && _creativeDone && players.LocalPlayerController?.GetTopObservableEntity() is { } body
            && (body.TryGet<CharacterLifeComponent>() is { } life ? life.IsAlive : body.TryGet<CubeGridComponent>() != null);
        if (!lives || Sessions.Server?.TryGet<GameModeSessionComponent>() is not { } server || session.TryGet<GameModeSessionComponent>() is not { } client)
        {
            Volatile.Write(ref _builder, null);
            return;
        }
        var who = players.LocalPlayerIdentity;
        if (_builder is not { } known || !known.Who.Equals(who) || !ReferenceEquals(known.Client, client) || !ReferenceEquals(known.Server, server))
            Volatile.Write(ref _builder, new BuilderOf(who, client, server));
    }

    /// <summary>Any thread. Until it is disposed what the plugin itself builds is there at once and costs no parts.</summary>
    public static IDisposable Placing() => new PlacingNow();

    private sealed class PlacingNow : IDisposable
    {
        private int _done;
        public PlacingNow() => Interlocked.Increment(ref _placing);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                Interlocked.Decrement(ref _placing);
        }
    }

    /// <summary>
    /// Any thread. The world is a creative one for the commander, but blocks they place by hand outside the command
    /// view go by the rules of survival: a first part to begin with, then welding.
    /// </summary>
    public static bool ByHand(GameModeSessionComponent rules, IdentityId who) => !RtsView.Active && Volatile.Read(ref _placing) == 0
        && Volatile.Read(ref _builder) is { } b && (ReferenceEquals(rules, b.Server) || ReferenceEquals(rules, b.Client)) && b.Who.Equals(who);

    public static PropertyInfo? Animations;
    private static readonly Guid MovesOfOthers = new("63b56e42-0506-4255-92ff-9c4c5c384e9b"), MovesOfPlayers = new("a209dc77-0c1e-4eef-bd68-252e158f5c25");
    private static AnimationControllerDefinition? _theirs;

    /// <summary>
    /// The game's own people only know how to hold a rifle and a rocket launcher; with anything else they stand
    /// with their arms out. In our worlds they move like players, who can hold every tool.
    /// Any thread. The game reads its people anew while a world loads, after OnLoad: so this is asked again
    /// and again, and it has to be done before the first of them is there.
    /// </summary>
    public static void MoveLikePlayers()
    {
        lock (MovesGate)
        {
            var all = Singleton<DefinitionManager>.Instance;
            if (Animations == null || !all.TryGetDefinition<CharacterAnimationThirdPersonStrategyDefinition>(MovesOfOthers, out var others)
                || !all.TryGetDefinition<CharacterAnimationThirdPersonStrategyDefinition>(MovesOfPlayers, out var players))
                return; // no world yet
            var have = others.AnimationControllerDefinition;
            if (!ReferenceEquals(have, players.AnimationControllerDefinition))
                _theirs = have;
            var wanted = _loadingOurs ? players.AnimationControllerDefinition : _theirs ?? have;
            if (ReferenceEquals(have, wanted))
                return;
            Animations.SetValue(others, wanted);
            Log.Write($"People move like {(_loadingOurs ? "players" : "they did")}.");
        }
    }

    private static readonly object MovesGate = new();

    /// <summary>Players walk and sprint. The game's people also run, which the moves of players have no steps for.</summary>
    public static StringId Gait(StringId intent)
    {
        var known = ImmutableSingleton<BlackboardConstants.GroundMovementIntents>.Instance;
        return _loadingOurs && intent == known.Running ? known.Moving : intent;
    }

    /// <summary>Our world is being loaded, or is the last one that was.</summary>
    public static bool LoadingOurs => _loadingOurs;

    /// <summary>The client's or the server's side of a world. Stays right until the next world is loaded.</summary>
    public static bool IsOurs(Session session) =>
        _loadingOurs || session.TryGet<GameSaveInfoSessionComponent>()?.SaveName is { } name && name.StartsWith(SaveName, StringComparison.Ordinal);

    /// <summary>Creative normally freezes the character's health stat along with oxygen and the rest.</summary>
    private static void UnfreezeHealth()
    {
        lock (Unfrozen)
        {
            foreach (var life in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<CharacterLifeComponentDefinition>())
            {
                if (life.HealthStat is not { ModifiableInCreative: false } health)
                    continue;
                ModifiableInCreative!.SetValue(health, true);
                Unfrozen.Add(health);
            }
        }
    }

    /// <summary>Definitions outlive the world, so other creative worlds must get the normal rule back.</summary>
    public static void FreezeHealthAgain()
    {
        lock (Unfrozen)
        {
            foreach (var health in Unfrozen)
                ModifiableInCreative!.SetValue(health, false);
            Unfrozen.Clear();
        }
    }
}