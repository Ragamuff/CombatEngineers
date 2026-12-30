using System.Diagnostics;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.GameSystems.Sun;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Input;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The strategy view. Work is split between two places, because the game only allows client-world
/// access from the client scene's own jobs:
///   input step (engine)  - reads keys and mouse, owns the cursor, records what the player wants
///   world step (client)  - moves the camera, casts rays, scans and draws grids
/// While the view is on, the game's input actions are swallowed so the character doesn't act underneath.
/// </summary>
internal static class RtsView
{
    private const string ToggleDefault = "Keyboard::F8", HintsDefault = "Keyboard::H", KindDefault = "Keyboard::T", CenterDefault = "Keyboard::R",
        SaveDefault = "Keyboard::B", UndoDefault = "Keyboard::Back", EditorDefault = "Keyboard::F10", OresDefault = "Keyboard::O",
        SnapDefault = "Keyboard::G", DebugDefault = "Keyboard::F9", DeleteDefault = "Keyboard::Delete", TutorialDefault = "Keyboard::F1";
    public static readonly DigitalInput[] Numbers = { KeyboardInputs.D1, KeyboardInputs.D2, KeyboardInputs.D3, KeyboardInputs.D4, KeyboardInputs.D5,
        KeyboardInputs.D6, KeyboardInputs.D7, KeyboardInputs.D8, KeyboardInputs.D9 };

    private static DigitalInput _toggleKey, _hintsKey, _kindKey, _centerKey, _saveKey, _undoKey, _editorKey, _oresKey, _snapKey, _debugKey, _deleteKey, _tutorialKey;
    private static InputDeviceManager? _devices;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly HashSet<(InputContext, InputControl)> Swallowed = new();

    private static volatile RuleSettings _rules = new();
    public static RuleSettings Rules => _rules;
    private static Vector2[]? _pointer; // replaced as a whole; in pixels of the rendered picture
    /// <summary>Where the mouse points in the picture, or null when the view is off.</summary>
    public static Vector2? Pointer => _active && Volatile.Read(ref _pointer) is { } at ? at[0] : null;
    private static (Vector3D At, double Until)? _selectNear; // world step only
    private static DateTime _rulesStamp;

    // Shared between the two steps.
    private static volatile bool _active;
    /// <summary>The game's loading screen is up.</summary>
    public static volatile bool Loading;
    public static bool Active => _active;
    public static double Now => Clock.Elapsed.TotalSeconds;
    private static volatile Session? _session;
    private static volatile Selectable? _selected, _hovered;
    private static volatile Selectable[] _many = Array.Empty<Selectable>(); // replaced as a whole: two or more people, and then _selected is null

    public static string SnapKey => PluginKeys.Label("snap", SnapDefault);
    public static string DeleteKey => PluginKeys.Label("delete-grid", DeleteDefault);
    public static string DebugKey => PluginKeys.Label("debug-menu", DebugDefault);

    /// <summary>For the text of the tutorial: the key somebody has for one of these ids.</summary>
    public static string KeyOf(string id) => PluginKeys.Label(id, id switch
    {
        "rts-view" => ToggleDefault, "hints" => HintsDefault, "center" => CenterDefault, "ores" => OresDefault, "snap" => SnapDefault, "editor" => EditorDefault, "tutorial" => TutorialDefault, _ => id,
    });

    public static string UndoKey => PluginKeys.Label("take-back", UndoDefault);

    /// <summary>Where the mouse is in the units the bar is laid out in. Input step only.</summary>
    public static (double X, double Y) BarPointer { get; private set; }

    /// <summary>Any thread. The selected grid, if it is one.</summary>
    public static ScannedGrid? SelectedGrid => _selected as ScannedGrid;

    /// <summary>Where the selected building or craft stands, null when there is none any more.</summary>
    public static Vector3D? SelectedAt => SelectedGrid is { } grid && GridScanner.Alive(grid.Entity) ? grid.Entity.Data.GetWorldTransform().Position : null;

    /// <summary>Whom the player can give orders to now.</summary>
    private static bool CanOrder => Hooks.Soldiers.On && (_many.Length > 0 || _selected is { } one && Obeys(one));

    /// <summary>The side the player commands now.</summary>
    public static Team Mine => DebugMenu.Renegades;

    private static bool Obeys(Selectable who) => who switch
    {
        Commander => !DebugMenu.Renegades,
        Trooper { Person: { Obeys: true } person } => person.Side == Mine.Side,
        ScannedGrid grid => Hooks.Crafts.On && Crafts.ShipOf(grid.Entity) is { Moves: true } ship && SideText.Belongs(ship.Side, Mine),
        _ => false,
    };

    private static int IdOf(Selectable who) => who is Trooper trooper ? trooper.Person.Id : who is ScannedGrid grid ? Crafts.ShipOf(grid.Entity)?.Id ?? 0 : Army.CommanderId;

    /// <summary>Whom the buttons for groups are about.</summary>
    private static int[] Chosen() => _many.Length > 0 ? _many.Select(IdOf).ToArray() : _selected is { } one && Obeys(one) ? new[] { IdOf(one) } : Array.Empty<int>();

    private static readonly DragBox Drag = new(); // input step only
    private static (Box Box, bool Adds)? _boxed; // under Gate: finished, in pixels of the window
    private static (Vector3D At, int First)? _sentTo; // world step: where several were sent last, and one of them
    private static int[]? _recall;  // under Gate: select these
    private static ListClick? _pick; // under Gate: clicked in the list
    private static (int Id, double Until)? _awaited; // world step only: select this one as soon as it is seen
    private static readonly UnitList List = new(); // input step only
    /// <summary>Any thread.</summary>
    public static string CommanderName => FactoryWorld.LoadingOurs ? SideText.Commander(Team.Yours) : _person is { Name: not "" } person ? person.Name : "Commander";

    public static bool IsSelected(Entity entity) => ReferenceEquals(_selected?.Entity, entity);

    /// <summary>Client scene. Away from the ground here, also outside the command view.</summary>
    public static Vector3 UpAt(Vector3D at) =>
        Sessions.Client is { } session && PlanetAt(session, at) is { } planet ? (Vector3)Vector3D.Normalize(at - planet.Transform.Position) : Camera.Up;

    /// <summary>The point being looked at. World step only.</summary>
    public static Vector3D Focus => Camera.Focus;

    public static string EditorKey => PluginKeys.Label("editor", EditorDefault);

    /// <summary>Any thread. The kind of units the selected building makes, or null. Other people's buildings make nothing for us.</summary>
    public static string? UnitsOfSelected =>
        _selected is ScannedGrid { Category.IsBuilding: true } grid && (DebugMenu.Renegades ? grid.Side == Side.Hostile : grid.Side is Side.Yours or Side.Unknown) ? DesignGroups.MadeIn(grid.Category) : null;

    /// <summary>Somebody comes out of it. A research building only has topics.</summary>
    private static bool Trains => UnitsOfSelected is not (null or DesignGroups.Topics);

    private static volatile Entity? _makesHere; // the building whose Production button is pressed
    private static bool ShowsProduction => _makesHere is { } there && _selected is ScannedGrid grid && ReferenceEquals(grid.Entity, there);

    /// <summary>Any thread. The selected building, when the bar is to show what it can make.</summary>
    public static Plant? PlantShown => ShowsProduction && _many.Length == 0 && BuildTool.Armed == null && !DebugMenu.Renegades ? Production.Of(_selected as ScannedGrid) : null;

    private static readonly object Gate = new();
    private static CameraInput _wanted;      // under Gate
    private static Vector2 _mouse;           // under Gate
    private static Vector2I _windowSize;     // under Gate
    private static bool _click, _doubleClick, _adds, _switchKind, _save, _delete, _overBar, _keepBuilding, _order, _halt, _advance; // under Gate. _adds: Shift or Ctrl was held during the click
    private static readonly List<(UnitAction Action, bool Queued)> Actions = new(); // under Gate: buttons that were pressed
    /// <summary>What the next right click is for, after one of the buttons was pressed. None: to go there, or to attack.</summary>
    private enum Aim { None, Patrol, Grind, Repair, Rally, Store, Take, HaulPatrol, Embark, Dig, Build, Heal }
    private static volatile Aim _aim;
    private static bool _aimedOnce;            // Load or Unload was used and stays on, for Shift + right click only
    private static Vector3D[]? _shownCentre;   // the one in the window; replaced as a whole
    /// <summary>What the player loads from: the window shows what is in there, and a click says what they take.</summary>
    /// <param name="Who">Who was selected then. With others selected it is over.</param>
    /// <param name="Queue">After everything else they were told.</param>
    private sealed record LoadPlace(Vector3D At, string Name, int[] Who, bool Crafts, bool Queue);
    private static volatile LoadPlace? _loading; // world step, read anywhere
    private static readonly Guid Beside = new("5b0b2c1e-5e0e-4b8e-9d0c-2f6f0c1d7a11"); // in that window, but on nothing one can choose
    private static readonly List<(Guid Item, bool More)> Taken = new(); // under Gate: what was clicked there
    private static Vector3D? _haulFrom; // world step only: the first building of a haul patrol was clicked

    // Input step only.
    private static bool _hintsVisible = true, _cursorOurs, _cursorBefore, _captureBefore;
    private static volatile bool _holdInput;
    private static bool _toggleWas, _hintsWas, _kindWas, _clickWas, _escapeWas, _cancelWas, _saveWas, _undoWas, _turnLeftWas, _turnRightWas, _tipWas, _tabWas, _editorWas, _oresWas, _snapWas, _debugWas, _deleteWas, _tutorialWas, _hudHidden;
    private static readonly bool[] NumberWas = new bool[9];
    private const double DoubleClickSeconds = 0.4;
    private const float DoubleClickPixels = 8;
    private static double _lastClickAt = double.NegativeInfinity;
    private static Vector2 _lastClickPos;
    private static (bool, bool, bool, double, string?) _shown;
    private static string? _shownBar;
    private static double _startHintFor, _reminderFor, _publishedAt; // seconds
    private static bool _everShown;

    // World step only.
    private static readonly RtsCamera Camera = new();
    private static CameraComponent? _camera;
    private static Session? _cameraSession;
    private static WorldTransform _cameraBefore;
    private static double _lastFrame;
    private static readonly List<PickCandidate> Candidates = new();
    private static readonly List<Selectable> CandidateTargets = new();
    private static readonly LoadPlanner Planner = new();
    private const double SignalViewDistance = 150; // how close a double-clicked signal is shown
    private static bool _wasEditing;
    private static Entity? _follow; // the camera goes with it; set by a click on the eye
    private static Vector3D? _followedAt; // world step: where it was one frame ago
    private static Vector3D? _jumpTo; // double-clicked, the view goes there on the next frame

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Engine thread, 1 Hz.</summary>
    public static void Tick()
    {
        if (_devices == null && Singleton<VRageCore>.Instance.Engine?.TryGet<InputEngineComponent>() is { } input)
        {
            _toggleKey = PluginKeys.Get("rts-view", ToggleDefault);
            _hintsKey = PluginKeys.Get("hints", HintsDefault);
            _kindKey = PluginKeys.Get("building-or-unit", KindDefault);
            _centerKey = PluginKeys.Get("center", CenterDefault);
            _saveKey = PluginKeys.Get("save-design", SaveDefault);
            _undoKey = PluginKeys.Get("take-back", UndoDefault);
            _editorKey = PluginKeys.Get("editor", EditorDefault);
            _oresKey = PluginKeys.Get("ores", OresDefault);
            _snapKey = PluginKeys.Get("snap", SnapDefault);
            _debugKey = PluginKeys.Get("debug-menu", DebugDefault);
            _deleteKey = PluginKeys.Get("delete-grid", DeleteDefault);
            _tutorialKey = PluginKeys.Get("tutorial", TutorialDefault);
            Overlay.Error = Log.Write;
            Overlay.Picture = BlockCatalog.Picture;
            _devices = input.DeviceManager;
            _devices.OnBeforeProcessInput += OnInput;
            Log.Write("Input attached.");
        }
        LoadRules();
        if (_devices != null && Designs.Worlds == null && Singleton<VRageCore>.Instance.Engine?.Scene != null)
            Designs.Worlds = VanillaGrids.Worlds();
        // Development: an empty survey.txt next to the logs asks for a list of the game's own grids.
        string survey = Path.Combine(Path.GetDirectoryName(Log.Path) ?? "", "survey.txt");
        if (_devices != null && File.Exists(survey) && new FileInfo(survey).Length == 0)
        {
            var worlds = VanillaGrids.Worlds();
            File.WriteAllText(survey, "START\n");
            _ = System.Threading.Tasks.Task.Run(() => VanillaGrids.Survey(worlds, survey, _rules));
        }
    }

    public static void Detach()
    {
        if (_devices != null)
            _devices.OnBeforeProcessInput -= OnInput;
        _devices = null;
        _active = false;
    }

    private static void LoadRules()
    {
        string path = Path.Combine(Path.GetDirectoryName(typeof(RtsView).Assembly.Location) ?? AppContext.BaseDirectory, "rules.json");
        try
        {
            if (!File.Exists(path))
            {
                File.WriteAllText(path, _rules.ToJson());
                _rulesStamp = File.GetLastWriteTimeUtc(path);
                return;
            }
            var stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == _rulesStamp)
                return;
            _rulesStamp = stamp; // also on failure, so a typo is reported once and not every second
            _rules = RuleSettings.Parse(File.ReadAllText(path));
            Log.Write("rules.json loaded.");
        }
        catch (Exception ex)
        {
            Log.Write($"rules.json not used: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ input step

    private static void OnInput(InputDeviceManager devices)
    {
        Hooks.View.Run(() => ReadInput(devices));
        // Switched off by an error while the view was open: the world step no longer runs, so undo it here.
        if (!Hooks.View.On && (_cursorOurs || _camera != null))
        {
            _active = false;
            try
            {
                Overlay.Show(null);
                Overlay.ShowDrag(null);
                ReleaseCursor(Window());
                LeaveCamera();
            }
            catch (Exception ex)
            {
                _camera = null;
                _cursorOurs = false;
                Log.Write($"Leaving the view failed: {ex.Message}");
            }
        }
    }

    private static void ReadInput(InputDeviceManager devices)
    {
        var session = Sessions.Client;
        if (!ReferenceEquals(session, _session))
        {
            _active = _holdInput = false;
            BuildTool.Close();
            Editor.Forget();
            _selected = _hovered = null;
            _many = Array.Empty<Selectable>();
            Tutorial.Close();
            UnitGroups.Clear();
            _sentTo = null;
            List.Clear();
            _session = session;
            _startHintFor = 0;
            ViewSignals.Around(null);
            GridIcons.Set(null);
            Ores.Set(null);
            AreaLoader.Request(null);
            lock (Swallowed) Swallowed.Clear();
        }

        var kb = devices.Keyboard;
        var mouse = devices.Mouse;
        var window = Window();
        // Also covers the world step giving up (no camera) and the world closing.
        if (!_active)
            ReleaseCursor(window);
        if (session == null || kb == null || mouse == null || window == null)
        {
            Publish(false, false);
            return;
        }

        bool toggle = kb.GetDigitalState(_toggleKey), escape = kb.GetDigitalState(KeyboardInputs.Escape);
        bool focused = window.IsActive;
        // A visible cursor outside the view means a menu or terminal is open: leave the keys to it.
        bool menuOpen = !_active && window.ShowCursor;

        bool togglePressed = Pressed(toggle, ref _toggleWas), escapePressed = Pressed(escape, ref _escapeWas), editorPressed = Pressed(kb.GetDigitalState(_editorKey), ref _editorWas);
        bool debugPressed = Pressed(kb.GetDigitalState(_debugKey), ref _debugWas), tutorialPressed = Pressed(kb.GetDigitalState(_tutorialKey), ref _tutorialWas);
        if (List.Typing && (escapePressed || !focused || !_active || Editor.IsOpen))
        {
            List.StopTyping();
            escapePressed = false; // only ends the typing
        }
        if (focused && _active && !Editor.IsOpen && (tutorialPressed || escapePressed && Tutorial.Open))
        {
            DebugMenu.Open = false;
            Tutorial.Switch(KeyOf);
        }
        else if (focused && _active && !Editor.IsOpen && (debugPressed || escapePressed && DebugMenu.Open))
        {
            Tutorial.Close();
            DebugMenu.Open = !DebugMenu.Open;
        }
        else if (focused && _active && Editor.IsOpen && (escapePressed || editorPressed))
        {
            if (editorPressed)
                Editor.Close();
            else
                Editor.Back();
        }
        else if (focused && _active && editorPressed && Hooks.Edit.On)
        {
            var design = BuildTool.Armed is { IsTool: false } inHand ? inHand : null; // with a design in hand, that one
            BuildTool.Arm(null);
            _selected = null;
            _many = Array.Empty<Selectable>();
            Tutorial.Close();
            Editor.Open(design);
        }
        else if (focused && _active && escapePressed && BuildTool.Armed != null)
            BuildTool.Arm(null); // the first Esc only puts the design away
        else if (focused && _active && (togglePressed || escapePressed))
        {
            BuildTool.Close();
            Editor.Close();
            DebugMenu.Open = false;
            Tutorial.Close();
            _active = false;
            _holdInput = true;
            ReleaseCursor(window);
        }
        else if (focused && !_active && (togglePressed || _openSoon) && !menuOpen && !Loading)
        {
            _openSoon = false;
            TakeCursor(window);
            _selected = null;
            _many = Array.Empty<Selectable>();
            _active = true;
        }
        // After leaving, keep the game from reacting to the key that did it until it is let go.
        if (_holdInput && !toggle && !escape)
            _holdInput = false;

        if (_active && Editor.IsOpen)
            RecordEditor(kb, mouse, window, focused);
        else if (_active)
            RecordView(kb, mouse, window, focused);
        Publish(true, menuOpen);
    }

    private static volatile bool _openSoon;

    /// <summary>Any thread. A world of ours begins in the command view.</summary>
    public static void OpenSoon() => _openSoon = true;

    private static void TakeCursor(IPlatformWindow window)
    {
        _cursorBefore = window.ShowCursor;
        _captureBefore = window.CaptureCursor;
        _cursorOurs = true;
        window.CaptureCursor = false;
        window.ShowCursor = true;
        _clickWas = true; // ignore a button that is already down
        lock (Gate)
        {
            _mouse = window.ClientMousePosition;
            _wanted = default;
            _click = _doubleClick = _switchKind = _save = _delete = _order = _halt = false;
            _boxed = null;
            _recall = null;
            _pick = null;
            Actions.Clear();
            Taken.Clear();
        }
        _aim = Aim.None;
        _loading = null;
    }

    private static void ReleaseCursor(IPlatformWindow? window)
    {
        if (!_cursorOurs || window == null)
            return;
        _cursorOurs = false;
        window.CaptureCursor = _captureBefore;
        // Back in the main menu the game has already decided about the cursor.
        if (_session != null)
            window.ShowCursor = _cursorBefore;
    }

    private static void RecordEditor(IInputDevice kb, IInputDevice mouse, IPlatformWindow window, bool focused)
    {
        if (focused && !window.ShowCursor)
            window.ShowCursor = true;
        if (Pressed(kb.GetDigitalState(_hintsKey), ref _hintsWas) && focused && !Editor.Typing)
            _hintsVisible = !_hintsVisible;
        _clickWas = _cancelWas = true; // the click that closes the editor is not one for the view
        Vector2 at = window.ClientMousePosition;
        Vector2I client = window.ClientSize;
        lock (Gate)
        {
            _wanted = default;
            _mouse = at;
            _click = _doubleClick = _switchKind = _save = _delete = false;
        }
        var ui = (at.X * Overlay.Size.Width / Math.Max(client.X, 1), at.Y * Overlay.Size.Height / Math.Max(client.Y, 1));
        Hooks.Edit.Run(() => Editor.ReadInput(kb, mouse, at, ui, client, focused, _kindKey, _undoKey));
    }

    private static void RecordView(IInputDevice kb, IInputDevice mouse, IPlatformWindow window, bool focused)
    {
        if (focused && !window.ShowCursor)
            window.ShowCursor = true; // a closing game screen hides it

        Vector2 at = window.ClientMousePosition;
        bool click = Pressed(mouse.GetDigitalState(MouseInputs.Left), ref _clickWas);
        bool doubled = false;
        // The blueprint bar is only drawn; its clicks are found here, in the overlay's own units.
        var (barWidth, barHeight) = Overlay.Size;
        Vector2I client = window.ClientSize;
        double barX = at.X * barWidth / Math.Max(client.X, 1), barY = at.Y * barHeight / Math.Max(client.Y, 1);
        BarPointer = (barX, barY);
        bool overBar = false;
        if (Tutorial.Open && TutorialLayout.Of(barWidth, barHeight, 0).Panel.Contains(barX, barY)) // it lies over everything else
        {
            if (focused && click)
                Tutorial.Click(barWidth, barHeight, barX, barY);
            overBar = true;
            click = false;
        }
        bool overGuide = overBar;
        overBar |= Hooks.Build.On && Hooks.Build.Run(() => BlueprintBar.Covers(barX, barY), false);
        if (overBar && click)
        {
            if (focused)
                BlueprintBar.Click(barX, barY, ProductionRules.Pieces(kb.GetDigitalState(KeyboardInputs.Shift), kb.GetDigitalState(KeyboardInputs.Alt)));
            click = false;
        }
        bool rightClick = focused && mouse.GetDigitalState(MouseInputs.Right) && !_cancelWas; // BuildKeys takes note of it later
        if (overBar && !overGuide && rightClick)
            BlueprintBar.RightClick(barX, barY);
        if (DebugMenu.Open)
        {
            var (panel, rows) = DebugMenu.Layout(barWidth, barHeight);
            if (panel.Contains(barX, barY))
            {
                if (focused && click)
                {
                    int row = rows.ToList().FindIndex(r => r.Contains(barX, barY));
                    DebugMenu.Switch(row);
                    if (row >= 0)
                        Log.Write($"Debug menu: \"{DebugMenu.Rows[row].Text}\" is {(DebugMenu.Rows[row].On == true ? "on" : "off")}.");
                }
                overBar = true;
                click = false;
            }
        }
        // The list at the right edge. While one types into its field, the keys of the view do nothing.
        bool overList = false;
        if (Hooks.Soldiers.On)
        {
            var all = Roster.All();
            double barTop = BarLayout.TopOf(barHeight, BlueprintBar.Out);
            overList = !overBar && List.Covers(all, barWidth, barTop, barX, barY);
            var how = kb.GetDigitalState(KeyboardInputs.Shift) ? ListPick.Range : kb.GetDigitalState(KeyboardInputs.Control) ? ListPick.Switch : ListPick.One;
            if (focused && click && !overBar && List.Click(all, barWidth, barTop, barX, barY, Now, Overlay.FieldEdges, how, _many.Length == 0 && _selected is { } only ? IdOf(only) : null) is { } picked)
                lock (Gate) _pick = picked;
            if (overBar && mouse.GetDigitalState(MouseInputs.Left) || mouse.GetDigitalState(MouseInputs.Right))
                List.StopTyping();
            if (List.Typing)
                List.Search = Editor.TypeInto(kb, List.Search);
            if (List.Typing && kb.GetDigitalState(KeyboardInputs.Enter))
                List.StopTyping();
            if (overList)
            {
                overBar = true;
                click = false;
            }
        }
        bool keys = focused && !List.Typing;
        if (Hooks.Soldiers.On && GroupButtons(out int shapes) is { Count: > 0 } buttons
            && BarLayout.At(UnitGroups.Layout(BarLayout.TopOf(barHeight, BlueprintBar.Out), buttons.Count - shapes, shapes), barX, barY) is >= 0 and var button)
        {
            if (focused && click)
                buttons[button].Press();
            overBar = true;
            click = false;
        }
        // The eye in the window of the selected unit.
        if (BuildTool.Armed == null && Overlay.EyeBox is { } eye && eye.Contains(barX, barY))
        {
            if (focused && click && _selected is { } watched)
                Volatile.Write(ref _follow, ReferenceEquals(Volatile.Read(ref _follow), watched.Entity) ? null : watched.Entity);
            overBar = true;
            click = false;
        }
        // What they are to load.
        if (BuildTool.Armed == null && _loading != null && (Overlay.GoodAt(barX, barY) ?? (Overlay.PanelBox?.Contains(barX, barY) == true ? Beside : null)) is { } item)
        {
            if (focused && click && item != Beside)
                lock (Gate) Taken.Add((item, kb.GetDigitalState(KeyboardInputs.Shift)));
            overBar = true;
            click = false;
        }
        // What a population centre is to take.
        if (BuildTool.Armed == null && Overlay.SwitchAt(barX, barY) is { } resource)
        {
            if (focused && click && Volatile.Read(ref _shownCentre) is { } shown)
                WorldState.Switch(shown[0], resource);
            overBar = true;
            click = false;
        }
        // Those of the selected units, below their window.
        if (Hooks.Soldiers.On && BuildTool.Armed == null && UnitActions() is { Count: > 0 } actions && Overlay.PanelBox is { } window_)
        {
            var (panel, boxes) = UnitButtons.Layout(window_, actions.Count);
            if (panel.Contains(barX, barY))
            {
                if (focused && click && BarLayout.At(boxes, barX, barY) is >= 0 and var pressed)
                    if (actions[pressed].Action == UnitAction.Inventory)
                        Inspector.ShowGoods = !Inspector.ShowGoods;
                    else
                        lock (Gate) Actions.Add((actions[pressed].Action, kb.GetDigitalState(KeyboardInputs.Shift)));
                if (rightClick && !overGuide && BarLayout.At(boxes, barX, barY) is >= 0 and var other && UnitButtons.RightClick(actions[other].Action) is { } switched)
                    lock (Gate) Actions.Add((switched, false));
                overBar = true;
                click = false;
            }
        }
        // Holding the left button and dragging selects everybody in the box.
        bool drags = focused && Hooks.Soldiers.On && BuildTool.Armed == null;
        if (!drags)
            Drag.Cancel();
        var boxed = drags ? Drag.Update(click, mouse.GetDigitalState(MouseInputs.Left), barX, barY) : null;
        Overlay.ShowDrag(Drag.Now);
        if (boxed is { } ended)
        {
            _lastClickAt = double.NegativeInfinity;
            double wide = Math.Max(client.X, 1) / barWidth, high = Math.Max(client.Y, 1) / barHeight;
            lock (Gate) _boxed = (new Box(ended.X * wide, ended.Y * high, ended.Width * wide, ended.Height * high), kb.GetDigitalState(KeyboardInputs.Shift) || kb.GetDigitalState(KeyboardInputs.Control));
        }
        if (BuildTool.Armed != null && click)
            _lastClickAt = double.NegativeInfinity; // placing twice is not a double click
        else if (focused && click)
        {
            double now = Clock.Elapsed.TotalSeconds;
            doubled = now - _lastClickAt < DoubleClickSeconds && (at - _lastClickPos).Length() < DoubleClickPixels;
            _lastClickAt = doubled ? double.NegativeInfinity : now; // a third click starts over
            _lastClickPos = at;
        }
        bool kind = Pressed(kb.GetDigitalState(_kindKey), ref _kindWas) && DebugMenu.SwitchKind && keys;
        bool hints = Pressed(kb.GetDigitalState(_hintsKey), ref _hintsWas);
        if (keys && hints)
            _hintsVisible = !_hintsVisible;
        if (Pressed(kb.GetDigitalState(_snapKey), ref _snapWas) && keys && Hooks.Build.On)
            BuildTool.SwitchSnap();
        if (Pressed(kb.GetDigitalState(_oresKey), ref _oresWas) && keys)
        {
            Ores.Switch();
            BuildTool.Say(Ores.Mode switch { OreText.Full => "Ores: full text", OreText.Short => "Ores: icons, point at one for its text", _ => "Ores: hidden" }, 2);
        }
        bool delete = Pressed(kb.GetDigitalState(_deleteKey), ref _deleteWas) && keys && Hooks.Build.On && BuildTool.Armed == null;
        bool save = Pressed(kb.GetDigitalState(_saveKey), ref _saveWas) && keys;
        if (Hooks.Build.On)
            BuildKeys(kb, mouse, keys, ref kind);
        else
            save = false;

        lock (Gate)
        {
            // Held keys are the latest state; wheel, drag and presses add up until the world step uses them.
            _wanted.PanForward = keys ? Axis(kb, KeyboardInputs.W, KeyboardInputs.S) : 0;
            _wanted.PanRight = keys ? Axis(kb, KeyboardInputs.D, KeyboardInputs.A) : 0;
            _wanted.Turn = keys ? Axis(kb, KeyboardInputs.E, KeyboardInputs.Q) : 0;
            bool down = kb.GetDigitalState(KeyboardInputs.Control);
            _wanted.Climb = !keys || down && overList ? 0 : Axis(kb, KeyboardInputs.Space, KeyboardInputs.Control);
            _wanted.Fast = keys && kb.GetDigitalState(KeyboardInputs.Shift);
            _wanted.Recenter = keys && kb.GetDigitalState(_centerKey);
            if (focused)
            {
                float wheel = mouse.GetAnalogState(MouseInputs.VerticalWheel);
                if (!overBar)
                    _wanted.Zoom += wheel;
                else if (overList)
                    List.Scroll(wheel > 0 ? -2 : wheel < 0 ? 2 : 0);
                else if (wheel != 0 && !overGuide)
                    BlueprintBar.TurnPage(wheel > 0 ? -1 : 1);
                if (mouse.GetDigitalState(MouseInputs.Middle))
                {
                    _wanted.DragYaw += (at.X - _mouse.X) * 0.005f;
                    _wanted.DragPitch += (at.Y - _mouse.Y) * 0.005f;
                }
                _click |= click;
                if (click)
                    _adds = down || _wanted.Fast;
                _doubleClick |= doubled && !_adds;
                _switchKind |= kind;
                _save |= save;
                _delete |= delete;
            }
            _overBar = overBar;
            _keepBuilding = _wanted.Fast;
            _mouse = at;
            _windowSize = window.ClientSize;
        }
    }

    /// <summary>Make or dissolve a group, one button to select each group, and at the end the formations while a whole group is selected.</summary>
    /// <param name="shapes">How many of them are for formations.</param>
    private static List<(string Text, bool On, Action Press)> GroupButtons(out int shapes)
    {
        var chosen = Chosen();
        var (action, groups) = UnitGroups.Buttons(chosen);
        var buttons = new List<(string, bool, Action)>();
        if (action != null)
            buttons.Add((action, false, () =>
            {
                if (UnitGroups.Of(chosen) is { } own)
                    UnitGroups.Dissolve(own.Number);
                else
                    BuildTool.Say($"Group {UnitGroups.Make(chosen).Number}: {chosen.Length} units.", 2.5);
            }));
        foreach (var (group, on) in groups)
            buttons.Add(($"Group {group.Number}: {group.Units.Count} {(group.Units.Count == 1 ? "unit" : "units")}", on, () =>
            {
                lock (Gate) _recall = group.Units.ToArray();
            }));
        shapes = 0;
        if (UnitGroups.Of(chosen) is { } whole)
            foreach (var shape in UnitGroups.Shapes)
            {
                shapes++;
                buttons.Add((shape.ToString(), shape == whole.Shape, () =>
                {
                    UnitGroups.Form(whole.Number, shape);
                    BuildTool.Say($"Group {whole.Number}: {shape.ToString().ToLowerInvariant()}, from the next move on.", 2.5);
                }));
            }
        return buttons;
    }

    private static void BuildKeys(IInputDevice kb, IInputDevice mouse, bool focused, ref bool kind)
    {
        bool cancel = Pressed(mouse.GetDigitalState(MouseInputs.Right), ref _cancelWas), undo = Pressed(kb.GetDigitalState(_undoKey), ref _undoWas);
        bool left = Pressed(kb.GetDigitalState(KeyboardInputs.Z), ref _turnLeftWas), right = Pressed(kb.GetDigitalState(KeyboardInputs.X), ref _turnRightWas);
        bool tip = Pressed(kb.GetDigitalState(KeyboardInputs.C), ref _tipWas), tab = Pressed(kb.GetDigitalState(KeyboardInputs.Tab), ref _tabWas);
        int number = -1;
        for (int i = 0; i < Numbers.Length; i++)
            if (Pressed(kb.GetDigitalState(Numbers[i]), ref NumberWas[i]))
                number = i;
        if (!focused)
            return;
        if (number >= 0)
            BlueprintBar.Key(number);
        if (tab)
            BlueprintBar.NextTab(kb.GetDigitalState(KeyboardInputs.Shift) ? -1 : 1);
        if (undo && DebugMenu.DeleteGrids) // only while deleting is allowed in the debug menu
            BuildTool.Undo();
        if (BuildTool.Armed is not { } design)
        {
            // Nothing in hand: the right button gives orders, and X stops.
            lock (Gate)
            {
                _order |= cancel && !_overBar;
                if (cancel)
                    _advance = kb.GetDigitalState(KeyboardInputs.Alt);
                _halt |= right;
            }
            return;
        }
        if (design.IsTool)
        {
            kind = false;
            if (cancel && !(design.Cable ? CableTool.StepBack() : ConveyorTool.StepBack()))
                BuildTool.Arm(null);
            return;
        }
        if (cancel)
            BuildTool.Arm(null);
        if (left)
            BuildTool.Turn(1);
        if (right)
            BuildTool.Turn(-1);
        if (tip)
            BuildTool.Tip();
        if (kind)
        {
            // The key means the design in hand, not the selected grid.
            kind = false;
            var changed = Designs.Toggle(design, _rules);
            BuildTool.Arm(changed);
            BlueprintBar.Open(changed.Group);
        }
    }

    /// <summary>True if the game should not see this action. Called for every input action.</summary>
    public static bool Swallow(InputContext context, InputControl control, ControlActivation activation)
    {
        lock (Swallowed)
        {
            if (activation is ControlActivation.End or ControlActivation.Cancel)
                return Swallowed.Remove((context, control)); // the game never saw it start, so it must not see it end
            if (!_active && !_holdInput)
                return false;
            if (activation == ControlActivation.Start)
                Swallowed.Add((context, control));
            return true;
        }
    }

    // ------------------------------------------------------------------ world step

    private static double _missedAt; // since when there is no camera or commander, 0: they are there

    /// <summary>Client scene, once per frame, in the window where world-space drawing is allowed.</summary>
    public static void World(UI3DSessionComponent ui)
    {
        double now = Clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _lastFrame, 0.0, 0.1);
        _lastFrame = now;

        var session = _session;
        if (_cameraSession != null && !ReferenceEquals(session, _cameraSession))
        {
            // The world the camera belonged to has closed, and the camera with it.
            _camera = null;
            _cameraSession = null;
            Paths.Clear();
            GridScanner.Clear();
            Troopers.Clear();
            Crafts.Clear();
            Fog.ShowAll();
            CommanderMind.Leave();
        }
        if (session == null || !ReferenceEquals(ui.Entity.Scene, session.Scene))
            return;
        if (Hooks.Build.On)
            Hooks.Build.Run(() =>
            {
                Workshop.World(session, _active ? _selected as ScannedGrid : null);
                Construction.World(session, Troopers.Seen.Select(t => t.Entity).Concat(ReadCommander(session) is { } me ? new[] { me.Entity } : Array.Empty<Entity>()));
            });
        Hooks.Rival.Run(() => Opponent.World(session));
        if (!_active)
        {
            LeaveCamera();
            return;
        }

        var camera = CameraOf(session);
        var commander = CommanderEntity(session);
        if (camera != null && commander != null)
            _missedAt = 0;
        else if (_missedAt == 0 || now - _missedAt < 1)
        {
            // Getting into a seat and out again takes the game a moment.
            _missedAt = _missedAt == 0 ? now : _missedAt;
            return;
        }
        if (camera == null || commander == null)
        {
            _missedAt = 0;
            Log.Write("Command view closed: no camera or commander.");
            LeaveCamera();
            _active = false;
            return;
        }
        if (!ReferenceEquals(camera, _camera))
        {
            bool first = _camera == null;
            LeaveCamera(); // respawning can bring a new camera; give the old one back first
            _cameraBefore = camera.Entity.Data.GetWorldTransform();
            _camera = camera;
            _cameraSession = session;
            Hooks.HideWounds(commander);
            if (first)
            {
                Vector3D start = commander.Data.GetWorldTransform().Position;
                Camera.Start(start, UpAt(PlanetAt(session, start), start, commander, fresh: true), _cameraBefore.Orientation.GetForward());
                GridScanner.Restart();
                if (Hooks.Build.On)
                    Hooks.Build.Run(() => Designs.Refresh(session, _rules));
                _jumpTo = null;
                Planner.Clear();
                Log.Write("Command view on.");
            }
            camera.SetNextTransitionNonSmooth();
        }

        bool editing = Editor.IsOpen;
        if (editing != _wasEditing)
        {
            _wasEditing = editing;
            camera.SetNextTransitionNonSmooth();
        }
        if (editing)
        {
            if (Hooks.Build.On && Designs.WantsRefresh)
                Hooks.Build.Run(() => Designs.Refresh(session, _rules));
            _hovered = _selected = null;
            CommanderMind.Leave();
            ViewSignals.Around(null);
            GridIcons.Set(null);
            Ores.Set(null);
            Hooks.Edit.Run(() => Editor.World(ui, session, camera, dt, _rules, () => EditorSite(session)));
            return;
        }

        CameraInput input;
        Vector2 mouse;
        Vector2I size;
        bool click, doubleClick, adds, switchKind, save, delete, overBar, keepBuilding, order, halt, advance;
        (UnitAction Action, bool Queued)[] actions;
        (Box Box, bool Adds)? boxed;
        int[]? recall;
        ListClick? pick;
        lock (Gate)
        {
            (boxed, recall) = (_boxed, _recall);
            (_boxed, _recall) = (null, null);
            (pick, _pick) = (_pick, null);
            (order, halt, advance) = (_order, _halt, _advance);
            _order = _halt = _advance = false;
            actions = Actions.ToArray();
            Actions.Clear();
            (save, delete, overBar, keepBuilding) = (_save, _delete, _overBar, _keepBuilding);
            _save = _delete = false;
            input = _wanted;
            mouse = _mouse;
            size = _windowSize;
            click = _click;
            adds = _adds;
            doubleClick = _doubleClick;
            switchKind = _switchKind;
            _wanted.Zoom = _wanted.DragYaw = _wanted.DragPitch = 0;
            _click = _doubleClick = _switchKind = false;
        }

        // Everything is asked at the point being looked at: it can be on the other side of the planet.
        Vector3D home = commander.Data.GetWorldTransform().Position;
        bool toCommander = input.Recenter;
        if (_jumpTo is { } jump && !toCommander)
        {
            home = jump;
            input.Recenter = true;
        }
        // Whoever the view follows: first it goes there, then it moves along.
        var followed = Volatile.Read(ref _follow);
        if (followed != null && (input.Recenter || !ReferenceEquals(_selected?.Entity, followed) || !GridScanner.Alive(followed)))
        {
            Interlocked.CompareExchange(ref _follow, null, followed);
            followed = null;
        }
        if (followed == null)
            _followedAt = null;
        else
        {
            Vector3D there = followed.Data.GetWorldTransform().Position;
            if (_followedAt is { } before)
                Camera.Move(there - before);
            else
                (home, input.Recenter) = (there, true);
            _followedAt = there;
            if (Camera.Altitude <= 0)
                input.Climb = Math.Max(input.Climb, 0); // not into the ground
        }
        _jumpTo = null;
        Vector3D at = input.Recenter ? home : Camera.Focus;
        Camera.Update(in input, home, UpAt(PlanetAt(session, at), at, commander, fresh: toCommander), dt);
        var planet = PlanetAt(session, Camera.Focus);
        Vector3D interest = Camera.Focus;
        if (planet == null)
            Camera.InSpace();
        else
        {
            Vector3D? terrain = TerrainAt(planet, Camera.Focus);
            // From high up one still looks at the ground, and bases there only load near the surface.
            if (terrain is { } below && Camera.Altitude < 8000)
                interest = below;
            // Down low a ray also finds dug ground and roofs, where the game has physics loaded.
            if (followed != null)
                Camera.Ride(terrain ?? Camera.Focus);
            Vector3D? surface = followed != null ? null : Camera.TerrainOnly ? terrain : Ground(session, terrain ?? Camera.Focus, Camera.Up) ?? terrain;
            if (surface is { } ground)
                Camera.FollowGround(ground, dt);
        }
        var (position, orientation) = Camera.Pose(point => TerrainAt(planet, point));
        camera.SetTransformOverride(new WorldTransform(position, orientation));
        // The camera only gets there with the next picture. What the mouse points at is seen from where it still is.
        Vector3D eye = camera.Entity.Data.GetWorldTransform().Position;

        ViewSignals.Around(interest);
        GridIcons.Set(position, _person);
        Ores.Set(Hooks.Ore.On ? interest : null);
        Hooks.Ore.Run(() => Ores.World(ui));
        if (Planner.Update(interest, now))
            AreaLoader.Request(Planner.Place);

        GridScanner.Step(session, _rules, now);
        var person = ReadCommander(session);
        if (person != null)
            CommanderBody.ShowNormal(person.Entity);
        if (Hooks.Soldiers.On)
            Hooks.Soldiers.Run(() =>
            {
                Troopers.Step(session, person?.Entity);
                CommanderMind.Step(person, person == null ? Vector3D.Zero : (Vector3D)UpAt(person.Entity.Data.GetWorldTransform().Position), dt);
                Barracks.World(_selected as ScannedGrid);
            });
        if (Hooks.Crafts.On)
            Hooks.Crafts.Run(Crafts.Step);
        if (Hooks.Fog.On)
            Hooks.Fog.Run(() => Fog.World(session, Troopers.Unseen));
        else
            Fog.ShowAll();
        Selectable? Latest(Selectable? was) => was switch
        {
            Commander => person,
            Trooper t => Array.Find(Troopers.Seen, s => s.Person.Id == t.Person.Id),
            ScannedGrid g => Fog.Hides(g.Entity) ? null : GridScanner.Latest(g),
            _ => null,
        };
        Selectable? selected = Latest(_selected);
        var many = _many.Select(Latest).OfType<Selectable>().Where(Obeys).ToArray();
        UnitGroups.Keep(id => id == Army.CommanderId || Army.People.Any(p => p.Id == id) || Fleet.Ships.Any(s => s.Id == id));
        Hooks.People.Run(() => CentreBuilder.World(session, person, _rules));
        bool building = BuildTool.Armed != null;
        Volatile.Write(ref _pointer, new[] { ToPicture(camera, size, mouse) });
        // A mining station that just got finished is selected, so the window goes on showing what it gets.
        if (BuildTool.TakePlacedMine() is { } mine && _selected == null && _many.Length == 0)
            _selectNear = (mine, now + 5);
        if (click || building)
            _selectNear = null;
        if (_selectNear is { } near && Array.Find(GridScanner.Grids, g => GridScanner.Alive(g.Entity) && (g.Entity.Data.GetWorldTransform().Position - near.At).Length() < 1) is { } placed)
        {
            selected = placed;
            _selectNear = null;
        }
        else if (now > _selectNear?.Until)
            _selectNear = null;
        // An error in here switches off the blueprint bar, not the command view.
        if (Hooks.Build.On)
            Hooks.Build.Run(() =>
            {
                if (Designs.WantsRefresh)
                    Designs.Refresh(session, _rules);
                Vector2 pointer = ToPicture(camera, size, mouse);
                Vector3D look = camera.ScreenToWorldPoint(in pointer) - eye;
                if (look.LengthSquared() > 1e-12)
                    BuildTool.World(ui, eye, Vector3D.Normalize(look), orientation.GetForward(), overBar, click, keepBuilding, person, _rules);
                var site = building || overBar || look.LengthSquared() < 1e-12 ? null : SiteUnder(eye, Vector3D.Normalize(look));
                Construction.Draw(ui, site);
                if (delete && !(DebugMenu.DeleteGrids && _selected is ScannedGrid) && site != null)
                {
                    BuildTool.Say(Construction.Cancel(site.Id) ? $"\"{site.Name}\" will not be built." : "It is being finished right now.", 3);
                    delete = false;
                }
            });
        else if (building)
            BuildTool.Arm(null);
        if (building)
            click = doubleClick = false;
        var hovered = building || overBar ? null : Pick(session, camera, size, mouse, person);
        Vector3D? signal = click || doubleClick ? SignalIcons.At(ToPicture(camera, size, mouse)) : null;
        if (click && adds)
        {
            // Shift or Ctrl: this one too, or no longer. Beside everything nothing changes.
            if (hovered != null && Obeys(hovered))
                AddOrDrop(hovered);
            else if (hovered != null)
                BuildTool.Say("Only units that take orders can be selected together.", 2);
        }
        else if (click && (hovered != null || signal == null))
        {
            selected = hovered;
            many = Array.Empty<Selectable>();
            _aim = Aim.None;
        }
        Selectable[] Together() => many.Length > 0 ? many : selected != null && Obeys(selected) ? new[] { selected } : Array.Empty<Selectable>();
        void AddOrDrop(Selectable one)
        {
            var before = Together();
            var now_ = UnitGroups.Switched(before.Select(IdOf).ToArray(), IdOf(one));
            (selected, many) = (null, before.Append(one).DistinctBy(IdOf).Where(b => now_.Contains(IdOf(b))).ToArray());
        }
        IEnumerable<Selectable> Everybody() => Troopers.Seen.Cast<Selectable>().Prepend(person!).Concat(GridScanner.Grids).Where(p => p != null && Obeys(p));
        Selectable[]? chosen = recall != null ? Everybody().Where(p => recall.Contains(IdOf(p))).ToArray()
            : boxed is { } frame ? Everybody().Where(p => p is not Trooper { Person.Aboard: true } && InBox(camera, size, frame.Box, p)).ToArray() : null;
        if (chosen is { Length: > 0 } && boxed is { Adds: true })
            (selected, many) = (null, Together().Concat(chosen).DistinctBy(IdOf).ToArray());
        else if (chosen is { Length: > 0 })
            (selected, many) = (null, chosen);
        else if (recall != null && Army.People.Where(p => recall.Contains(p.Id)).Select(p => (Vector3D?)p.At).Concat(Fleet.Ships.Where(s => recall.Contains(s.Id)).Select(s => (Vector3D?)s.At)).FirstOrDefault() is { } away)
        {
            // Only who is near the view can be selected: go there first.
            _jumpTo = away;
            BuildTool.Say("They are over here. Click the group again to select it.", 3);
        }
        else if (boxed != null)
            BuildTool.Say("Nobody who takes orders is in there.", 2);
        // Several in the list, with Shift or Ctrl: those who are near enough to the view to be there.
        if (pick is { How: not ListPick.One })
        {
            var seen = pick.Units.Select(id => (Id: id, Body: Body(id))).ToList();
            var able = seen.Where(s => s.Body != null && Obeys(s.Body)).Select(s => s.Body!).ToArray();
            if (pick.How == ListPick.Switch && able.Length == 1)
                AddOrDrop(able[0]);
            else if (able.Length > 0)
                (selected, many) = (null, able);
            int far = seen.Count(s => s.Body == null);
            if (far > 0)
                BuildTool.Say(far == 1 ? "One of them is too far from the view to be selected together with others. Double click it to go there." : $"{far} of them are too far from the view to be selected together with others.", 4);
            else if (able.Length == 0)
                BuildTool.Say("Buildings are selected one at a time.", 2);
            _awaited = null;
        }
        if (selected != null && many.Length > 0)
            many = Array.Empty<Selectable>(); // something placed or clicked took over
        if (many.Length == 1)
            (selected, many) = (many[0], Array.Empty<Selectable>());
        // Clicked in the list: select it, and go there when it is too far away to be seen.
        if (pick is { How: ListPick.One, Units: [var listed] })
        {
            _awaited = (listed, now + 10);
            if ((pick.Twice || Body(listed) == null) && (listed == Army.CommanderId ? person?.Entity.Data.GetWorldTransform().Position : Roster.Where(listed)) is { } there)
                _jumpTo = there;
        }
        else if (click || boxed != null || recall != null || now > _awaited?.Until)
            _awaited = null;
        if (_awaited is { } wait && Body(wait.Id) is { } found)
        {
            (selected, many) = (found, Array.Empty<Selectable>());
            _awaited = null;
        }
        Selectable? Body(int id) => id == Army.CommanderId ? person : Array.Find(Troopers.Seen, t => t.Person.Id == id) ?? (Selectable?)Crafts.Seen(id);
        // The icon of the very grid under the mouse: go to the grid, which also fits a big one on screen.
        if (signal is { } icon && hovered != null && GridScanner.Bounds(hovered.Entity) is { } own && (icon - own.Center).Length() < own.Size.Length() / 2)
            signal = null;
        if (doubleClick && signal != null)
        {
            _jumpTo = signal;
            Camera.ComeCloser(SignalViewDistance);
        }
        else if (doubleClick && hovered != null && GridScanner.Bounds(hovered.Entity) is { } target)
        {
            _jumpTo = target.Center;
            Camera.KeepDistance(target.Size.Length() * 0.8); // from the middle to clear of the corners
        }
        if (switchKind && selected is ScannedGrid grid)
            selected = GridScanner.Toggle(grid, _rules);
        if (save)
            SaveSelected(session, selected);
        // Building sites can always be given up, grids only with the debug menu.
        if (delete && DebugMenu.DeleteGrids)
        {
            if (selected is ScannedGrid unwanted)
            {
                BuildTool.Delete(session, unwanted);
                selected = null;
            }
            else
                BuildTool.Say("Select a grid first, then press " + PluginKeys.Label("delete-grid", DeleteDefault) + ".");
        }
        var listening = many.Length > 0 ? many : selected != null && Obeys(selected) ? new[] { selected } : Array.Empty<Selectable>();
        if ((order || halt) && Hooks.Soldiers.On && listening.Length > 0)
            Hooks.Soldiers.Run(() =>
            {
                Vector2 pointer = ToPicture(camera, size, mouse);
                Vector3D look = camera.ScreenToWorldPoint(in pointer) - eye;
                if (halt || look.LengthSquared() > 1e-12)
                    Command(listening, halt, hovered, hovered == null && !halt ? SignalIcons.At(pointer) : null, eye, halt ? look : Vector3D.Normalize(look), keepBuilding, advance);
            });
        if (listening.Length == 0)
        {
            if (_aim != Aim.Rally)
                _aim = Aim.None;
            Hooks.Soldiers.Run(() => AtBuilding(selected as ScannedGrid, actions.Select(a => a.Action), order, hovered, () =>
            {
                Vector2 pointer = ToPicture(camera, size, mouse);
                Vector3D look = camera.ScreenToWorldPoint(in pointer) - eye;
                return look.LengthSquared() > 1e-12 ? SpotUnder(eye, Vector3D.Normalize(look))?.At : null;
            }));
        }
        else
            foreach (var (action, queued) in actions)
                Hooks.Soldiers.Run(() => Act(listening, action, queued));
        _hovered = hovered;
        _selected = selected;
        _many = many;
        Load(many.Length > 0 ? many : selected != null && Obeys(selected) ? new[] { selected } : Array.Empty<Selectable>());
        if (_loading is { } source)
            Inspector.WatchLoads(source.At, source.Name, source.Crafts);
        else
            Inspector.Watch(many.Length > 0 ? null : selected);

        Draw(ui, camera, person, selected, many, hovered);
    }

    /// <summary>What was clicked in the window of what they load from. With Shift it stays open for more.</summary>
    private static void Load(Selectable[] listening)
    {
        (Guid Item, bool More)[] taken;
        lock (Gate)
        {
            taken = Taken.ToArray();
            Taken.Clear();
        }
        if (_loading is not { } source)
            return;
        if (!Hooks.Soldiers.On || !listening.Select(IdOf).Order().SequenceEqual(source.Who))
        {
            _loading = null;
            return;
        }
        foreach (var (item, more) in taken)
        {
            bool known = Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition>(item, out var only);
            if (item != Guid.Empty && !known)
                continue;
            foreach (var one in listening.Where(l => HasBag(l) && !(l is ScannedGrid && (l.Entity.Data.GetWorldTransform().Position - source.At).Length() < 0.1)))
                Tell(one, new Order(OrderKind.Fetch, source.At, 1, Ore: known ? only : null, Queued: source.Queue));
            _loading = source = source with { Queue = true };
            if (more)
                continue;
            _loading = null;
            break;
        }
    }

    /// <summary>The buttons of the selected building, and a right click while it is selected: new units go there.</summary>
    private static void AtBuilding(ScannedGrid? building, IEnumerable<UnitAction> actions, bool order, Selectable? over, Func<Vector3D?> spot)
    {
        bool trains = building != null && _selected is ScannedGrid was && ReferenceEquals(was.Entity, building.Entity) && Trains;
        foreach (var action in actions)
            if (action == UnitAction.Production)
                _makesHere = ShowsProduction ? null : building?.Entity;
            else if (action == UnitAction.Rally && trains)
            {
                if (Aims(Aim.Rally))
                    BuildTool.Say("Right click where new units are to go. Right click the building itself to let them wait next to it.", 6);
            }
        if (!order || !trains)
            return;
        _aim = Aim.None;
        Vector3D at = building!.Entity.Data.GetWorldTransform().Position;
        if (over != null && ReferenceEquals(over.Entity, building.Entity))
        {
            WorldState.SetRally(at, null);
            BuildTool.Say("New units wait next to the building.", 3);
        }
        else if (spot() is { } to)
        {
            WorldState.SetRally(at, to);
            BuildTool.Say("New units of this building go there.", 3);
        }
        else
            BuildTool.Say("Point at the ground.", 2);
    }

    /// <summary>What the selected units do now.</summary>
    private static Order? OrderOf(Selectable one) => one is Commander ? CommanderMind.Order : one is ScannedGrid ? Crafts.ShipOf(one.Entity)?.Order : (one as Trooper)?.Person.Order;

    private static IReadOnlyList<Order> NextOf(Selectable one) =>
        (one is Commander ? CommanderMind.Next : one is ScannedGrid ? Crafts.ShipOf(one.Entity)?.Next : (one as Trooper)?.Person.Next) ?? Array.Empty<Order>();

    private static bool OnFoot(Selectable one) => one is Trooper { Person.Aboard: false } || one is Commander && !Army.CommanderAboard;
    private static bool Rides(Selectable one) => one is Trooper { Person.Aboard: true } || one is Commander && Army.CommanderAboard;
    private static bool Heals(Selectable one) => one is Trooper { Person.Kind: Army.Medic };

    /// <summary>A button for the next right click was pressed: on, or off again.</summary>
    private static bool Aims(Aim aim)
    {
        _haulFrom = null;
        _loading = null;
        // Load or Unload that only waits for Shift: pressed again it is as if it was just switched on.
        if (_aimedOnce && _aim == aim)
        {
            _aimedOnce = false;
            return true;
        }
        _aimedOnce = false;
        return (_aim = _aim == aim ? Aim.None : aim) == aim;
    }

    /// <summary>The buttons for whoever is selected, none if nobody takes orders.</summary>
    private static IReadOnlyList<(UnitAction Action, string Text, bool On)> UnitActions()
    {
        var all = _many is { Length: > 0 } many ? many : _selected is { } one && Obeys(one) ? new[] { one } : Array.Empty<Selectable>();
        // What somebody else has inside is not for us to see.
        bool opens = _many.Length == 0 && Hooks.Count.On && _selected switch { ScannedGrid g => g.Side == Side.Neutral || SideText.Belongs(g.Side, Mine), Trooper or Commander => all.Length > 0, _ => false };
        var inventory = opens ? new[] { (UnitAction.Inventory, "Inventory", Inspector.ShowGoods) } : Array.Empty<(UnitAction, string, bool)>();
        if (all.Length == 0)
            return UnitButtons.OfBuilding(Trains, Hooks.Make.On && Hooks.Build.On && !DebugMenu.Renegades && Production.Of(_selected as ScannedGrid) != null, _aim == Aim.Rally, ShowsProduction).Concat(inventory).ToArray();
        var ships = all.OfType<ScannedGrid>().Select(g => Crafts.ShipOf(g.Entity)).OfType<Ship>().ToList();
        return UnitButtons.Of(ships.Any(s => s.Flies), ships.Any(s => s.Seats > 0), _aim == Aim.Patrol || all.All(a => OrderOf(a)?.Kind == OrderKind.Patrol),
            all.Any(Welds), all.Any(Grinds), _aim == Aim.Build || all.Where(Welds).All(a => OrderOf(a)?.Kind == OrderKind.Build), _aim == Aim.Grind || all.Where(Grinds).All(a => OrderOf(a)?.Kind == OrderKind.Grind), all.Select(BuildsAlone).Where(b => b != null).DefaultIfEmpty(null).Max(), all.Any(a => Hauls(a) == true),
            _aim == Aim.Store, _aim == Aim.Take, Flight(ships), _aim == Aim.Repair || all.Where(Welds).All(a => OrderOf(a)?.Kind == OrderKind.Repair), all.Any(a => RepairsAlone(a) == true), all.Any(HasBag),
            all.Any(OnFoot), all.Any(Rides), _aim == Aim.Embark, _aim == Aim.HaulPatrol || all.Where(HasBag).DefaultIfEmpty(null).All(a => a != null && OrderOf(a)?.Repeats == true),
            all.Any(Digs), _aim == Aim.Dig || all.Where(Digs).All(a => OrderOf(a)?.Kind == OrderKind.Harvest), flips: ships.Count > 0, tipped: ships.Any(s => s.Tipped),
            medics: all.Any(Heals), treats: _aim == Aim.Heal || all.Where(Heals).All(a => OrderOf(a)?.Kind == OrderKind.Heal), heals: all.Any(a => a is Trooper { Person: { Kind: Army.Medic, Heals: true } })).Concat(inventory).ToArray();
    }

    /// <summary>Land: all that fly among them are down with their thrusters off, or on their way down after a Land. Hover: all stay up. Else Autoland.</summary>
    private static FlightMode Flight(IReadOnlyList<Ship> ships)
    {
        var fliers = ships.Where(s => s.Flies).ToList();
        if (fliers.Count == 0)
            return FlightMode.Autoland;
        if (fliers.All(s => s.Landed || s.Order is { Kind: OrderKind.Land, Auto: false }))
            return FlightMode.Land;
        return fliers.All(s => s.Stays || s.Order.Kind == OrderKind.TakeOff) ? FlightMode.Hover : FlightMode.Autoland;
    }

    /// <summary>Whether a welder goes to building sites without being told. Null for the others; the commander never does.</summary>
    private static bool? BuildsAlone(Selectable one) => one is Commander ? Army.CommanderBuilds : one is Trooper { Person.Kind: Army.Welder } t ? t.Person.Builds : one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Welds: true } ship ? ship.Builds : null;

    /// <summary>Whether a welder goes to what is damaged without being told. Null for the others.</summary>
    private static bool? RepairsAlone(Selectable one) => one is Commander ? Army.CommanderRepairs : one is Trooper { Person.Kind: Army.Welder } t ? t.Person.Repairs : one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Welds: true } ship ? ship.Repairs : null;

    /// <summary>Whether somebody with a bag or containers brings what they got to a storage by themselves. Null for the others.</summary>
    private static bool? Hauls(Selectable one) => one is Commander ? Army.CommanderUnloads : one is Trooper { Person.Kind: Army.Grinder or Army.Miner or Army.Welder } t ? t.Person.Unloads : one is ScannedGrid && Crafts.ShipOf(one.Entity) is { } ship && (ship.Carries || ship.Grinds || ship.Drills || ship.Pumps) ? ship.Unloads : null;

    /// <summary>Brings goods to a building, or takes some from there, when told to.</summary>
    private static bool HasBag(Selectable one) => one is Commander or Trooper { Person.Kind: Army.Grinder or Army.Welder or Army.Miner } || one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Carries: true };

    private static bool Welds(Selectable one) => one is Commander or Trooper { Person.Kind: Army.Welder } || one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Welds: true };
    private static bool Digs(Selectable one) => one is Commander or Trooper { Person.Kind: Army.Miner } || one is ScannedGrid && Crafts.ShipOf(one.Entity) is { } ship && (ship.Drills || ship.Pumps);
    private static bool Grinds(Selectable one) => one is Commander or Trooper { Person.Kind: Army.Grinder } || one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Grinds: true };

    /// <summary>One of their buttons was pressed. <paramref name="queued"/>: after everything else they do.</summary>
    private static void Act(Selectable[] listening, UnitAction action, bool queued)
    {
        void All(OrderKind kind, Func<Ship, bool> can)
        {
            foreach (var one in listening)
                if (one is ScannedGrid && Crafts.ShipOf(one.Entity) is { } ship && can(ship))
                    Fleet.Give(ship.Id, new Order(kind, default, Queued: queued));
        }

        switch (action)
        {
            case UnitAction.Stop:
                _aim = Aim.None;
                _loading = null;
                foreach (var one in listening)
                    Tell(one, new Order(OrderKind.Stop, default));
                break;
            case UnitAction.Patrol:
                if (listening.All(l => OrderOf(l)?.Kind == OrderKind.Patrol))
                {
                    foreach (var one in listening)
                        Tell(one, new Order(OrderKind.Stop, default));
                    break;
                }
                if (Aims(Aim.Patrol))
                    BuildTool.Say("Right click where to patrol to. Shift + right click adds more places.", 6);
                break;
            case UnitAction.Build:
                if (Aims(Aim.Build))
                    BuildTool.Say("Right click the hologram to build. Shift + right click adds more. Right click the button: whether they go to building sites by themselves.", 6);
                break;
            case UnitAction.Haul when listening.Any(HasBag):
                if (Aims(Aim.Store))
                    BuildTool.Say("Right click the building they unload into. Shift + right click adds more." + (listening.Any(l => Hauls(l) != null) ? " Right click the button: whether they unload by themselves when full." : ""), 6);
                break;
            case UnitAction.Take:
                if (Aims(Aim.Take))
                    BuildTool.Say("Right click a building or craft and choose in the window what to load, or right click the ground to pick up what lies there. Shift + right click adds more places.", 6);
                break;
            case UnitAction.HaulPatrol:
                if (listening.Where(HasBag).All(l => OrderOf(l)?.Repeats == true))
                {
                    foreach (var one in listening.Where(HasBag))
                        Tell(one, new Order(OrderKind.Stop, default));
                    break;
                }
                if (Aims(Aim.HaulPatrol))
                    BuildTool.Say("Right click the building they load from, then the one they unload into. They go on until you tell them something else.", 8);
                break;
            case UnitAction.Embark:
                // Transports selected together with soldiers take these in, on their own they call who is near.
                var walkers = listening.Where(OnFoot).ToList();
                var rides = listening.Where(l => l is ScannedGrid && Crafts.ShipOf(l.Entity) is { Seats: > 0 }).Select(l => Crafts.ShipOf(l.Entity)!).ToList();
                if (walkers.Count == 0)
                    All(OrderKind.Load, s => s.Seats > 0);
                else if (rides.Count == 0)
                {
                    if (Aims(Aim.Embark))
                        BuildTool.Say("Right click the craft they get into. It needs passenger seats.", 6);
                }
                else
                    foreach (var ride in rides)
                        walkers = Board(walkers, ride, queued);
                break;
            case UnitAction.Disembark:
                All(OrderKind.Unload, s => s.Seats > 0);
                foreach (var rider in listening.Where(Rides))
                    Tell(rider, new Order(OrderKind.Unload, default));
                break;
            case UnitAction.Haul:
            case UnitAction.AutoHaul:
                var haulers = listening.Where(l => Hauls(l) != null).ToArray();
                if (haulers.Length == 0)
                    break;
                bool hauls = !haulers.Any(l => Hauls(l) == true);
                foreach (var one in haulers)
                    if (one is ScannedGrid)
                        Fleet.Unload(IdOf(one), hauls);
                    else
                        Army.Unload(IdOf(one), hauls);
                BuildTool.Say(hauls ? "When full, and at the end, they unload into the nearest storage with room." : "They keep what they have. When full, miners stop, and what others grind off falls to the ground.", 4);
                break;
            case UnitAction.AutoBuild:
                var alone = listening.Where(l => BuildsAlone(l) != null).ToArray();
                if (alone.Length == 0)
                    break;
                bool on = !alone.Any(l => BuildsAlone(l) == true); // one press makes all of them the same
                foreach (var one in alone)
                    if (one is ScannedGrid)
                        Fleet.BuildAlone(IdOf(one), on);
                    else
                        Army.BuildAlone(IdOf(one), on);
                BuildTool.Say(on ? "They go to building sites by themselves." : "They only build where you send them.", 4);
                break;
            case UnitAction.Repair:
                if (Aims(Aim.Repair))
                    BuildTool.Say("Right click the building or craft to repair, or a building site to work there. Right click the button: whether they go to what is damaged by themselves.", 6);
                break;
            case UnitAction.AutoRepair:
                var menders = listening.Where(l => RepairsAlone(l) != null).ToArray();
                if (menders.Length == 0)
                    break;
                bool cares = !menders.Any(l => RepairsAlone(l) == true);
                foreach (var one in menders)
                    if (one is ScannedGrid)
                        Fleet.RepairAlone(IdOf(one), cares);
                    else
                        Army.RepairAlone(IdOf(one), cares);
                BuildTool.Say(cares ? "They go to damaged buildings and crafts nearby by themselves." : "They only repair what you send them to.", 4);
                break;
            case UnitAction.Heal:
                if (Aims(Aim.Heal))
                    BuildTool.Say("Right click somebody on foot to heal them. Shift + right click adds more. Right click the button: whether they go to the wounded by themselves.", 6);
                break;
            case UnitAction.AutoHeal:
                var medics = listening.OfType<Trooper>().Where(Heals).ToArray();
                if (medics.Length == 0)
                    break;
                bool nurses = !medics.Any(m => m.Person.Heals);
                foreach (var one in medics)
                    Army.HealAlone(one.Person.Id, nurses);
                BuildTool.Say(nurses ? "They go to wounded people nearby by themselves." : "They only heal whom you send them to.", 4);
                break;
            case UnitAction.Grind:
                if (Aims(Aim.Grind))
                    BuildTool.Say("Right click what to grind down. It can be a building of yours too.", 6);
                break;
            case UnitAction.Dig:
                if (Aims(Aim.Dig))
                    BuildTool.Say("Right click the ore to dig up.", 6);
                break;
            case UnitAction.TakeOff: All(OrderKind.TakeOff, s => s.Flies); break;
            case UnitAction.Flip:
                foreach (var ship in listening.OfType<ScannedGrid>().Select(g => Crafts.ShipOf(g.Entity)).OfType<Ship>())
                    Fleet.Flip(ship.Id);
                break;
            // One button, round and round: Autoland, Land, Hover.
            case UnitAction.Land:
                var selectedShips = listening.OfType<ScannedGrid>().Select(g => Crafts.ShipOf(g.Entity)).OfType<Ship>().ToList();
                switch (UnitButtons.Next(Flight(selectedShips)))
                {
                    case FlightMode.Hover: All(OrderKind.TakeOff, s => s.Flies); break;
                    case FlightMode.Land: All(OrderKind.Land, s => s.Flies); break;
                    default:
                        foreach (var ship in selectedShips.Where(s => s.Flies))
                            Fleet.Autoland(ship.Id);
                        break;
                }
                break;
            default:
                foreach (var one in listening)
                    if (one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Flies: true } ship)
                        Fleet.Climb(ship.Id, action == UnitAction.Higher);
                break;
        }
    }

    private static void Tell(Selectable one, Order order)
    {
        if (one is Commander commander)
            CommanderMind.Give(commander, order);
        else if (one is ScannedGrid)
            Fleet.Give(IdOf(one), order);
        else
            Army.Give(IdOf(one), order);
    }

    /// <summary>Soldiers get into a transport, the closest first, as many as there are seats. What flies comes down for them.</summary>
    /// <returns>Those there is no seat for.</returns>
    private static List<Selectable> Board(List<Selectable> walkers, Ship ride, bool queued)
    {
        int free = ride.Seats - ride.Riders;
        var near = walkers.OrderBy(w => (w.Entity.Data.GetWorldTransform().Position - ride.At).LengthSquared()).ToList();
        foreach (var one in near.Take(free))
            Tell(one, new Order(OrderKind.Board, ride.At, ride.Id, Queued: queued));
        if (free > 0 && ride.Flies && !ride.Landed)
            Fleet.Give(ride.Id, new Order(OrderKind.Land, default, Auto: true));
        if (near.Count > free)
            BuildTool.Say(free <= 0 ? $"All seats of \"{ride.Name}\" are taken." : $"\"{ride.Name}\" only has {free} free {(free == 1 ? "seat" : "seats")}.", 4);
        return near.Skip(Math.Max(0, free)).ToList();
    }

    /// <summary>What a right click is about: the grid or person under the mouse, or what an icon there stands for.</summary>
    /// <param name="Person">Their number, 0 for a grid.</param>
    /// <param name="Entity">Null when it is too far from the view.</param>
    /// <param name="Wide">From its middle to its sides.</param>
    private sealed record Meant(Vector3D At, Side Side, int Person, bool Building, string Name, Entity? Entity, Ship? Ship, Vector3D Middle, double Wide);

    private static Meant? MeantBy(Selectable? over, Vector3D? icon)
    {
        if (over is ScannedGrid grid)
        {
            var box = GridScanner.Bounds(grid.Entity);
            Vector3D at = grid.Entity.Data.GetWorldTransform().Position;
            return new Meant(at, grid.Side, 0, grid.Category.IsBuilding, grid.Name, grid.Entity, Crafts.ShipOf(grid.Entity), box?.Center ?? at, box is { } b ? new Vector3D(b.HalfExtent.X, 0, b.HalfExtent.Z).Length() : 3);
        }
        if (over is Trooper { Person: var who })
            return new Meant(who.At, who.Side, who.Id, false, who.Name, over.Entity, null, who.At, 1);
        if (over is Commander us)
        {
            Vector3D at = us.Entity.Data.GetWorldTransform().Position;
            return new Meant(at, Side.Yours, Army.CommanderId, false, CommanderName, us.Entity, null, at, 1);
        }
        if (icon is not { } sign)
            return null;
        // Icons stand above or in the middle of what they are for.
        var ship = Fleet.Ships.MinBy(s => (s.At - sign).LengthSquared());
        var person = Army.People.MinBy(p => (p.At - sign).LengthSquared());
        double toShip = ship == null ? double.PositiveInfinity : (ship.At - sign).Length(), toPerson = person == null ? double.PositiveInfinity : (person.At - sign).Length();
        if (person != null && toPerson < 6 && toPerson < toShip)
            return new Meant(person.At, person.Side, person.Id, false, person.Name, null, null, person.At, 1);
        return ship != null && toShip < 40 ? new Meant(ship.At, ship.Side, 0, !ship.Moves, ship.Name, null, ship, ship.At, 12) : null;
    }

    /// <summary>
    /// Right click: they go there, or attack what is hostile, also when it is an icon.
    /// Everything else needs its button first. Their window says what they do, so nothing is said here.
    /// </summary>
    /// <param name="icon">The place an icon under the mouse stands for.</param>
    /// <param name="queue">Shift: after everything else they were told.</param>
    /// <param name="advance">Alt: they shoot at what they meet on the way.</param>
    private static void Command(Selectable[] listening, bool halt, Selectable? over, Vector3D? icon, Vector3D eye, Vector3D look, bool queue, bool advance)
    {
        Order order;
        _loading = null;
        var who = listening[0];
        bool several = listening.Length > 1;
        var shape = UnitGroups.Of(Chosen())?.Shape ?? Formation.Block;
        // Load and Unload stay on, so more places can be added with Shift. Without Shift it is an ordinary order again.
        var aim = halt || _aimedOnce && !queue && _aim is Aim.Store or Aim.Take ? Aim.None : _aim;
        if (aim is not (Aim.Patrol or Aim.Store or Aim.Take))
            _aim = Aim.None;
        // The box of a building also has empty space in it. There a click means the ground.
        if (aim is Aim.None or Aim.Patrol or Aim.Take or Aim.Dig && !halt && over is ScannedGrid wide && !SideText.Foes(Mine.Side, wide.Side) && PastBlocks(eye, look))
            over = null;
        var meant = halt ? null : MeantBy(over, icon);
        bool ours = meant is { Person: 0 } && !SideText.Foes(Mine.Side, meant.Side);
        void Each(IEnumerable<Selectable> some, Order what)
        {
            foreach (var one in some)
                Tell(one, what);
        }
        Selectable[] Others(Func<Selectable, bool> can) => listening.Where(l => can(l) && (meant?.Entity == null || !ReferenceEquals(l.Entity, meant.Entity))).ToArray();
        switch (aim)
        {
            case Aim.Build:
                if (SiteUnder(eye, look) is { } plan && plan.Hostile == DebugMenu.Renegades)
                {
                    Each(listening.Where(Welds), new Order(OrderKind.Build, plan.At, plan.Id, Queued: queue));
                    if (queue)
                        _aim = aim;
                }
                else
                {
                    _aim = aim; // they can try again
                    BuildTool.Say("Right click the hologram of a building that is to be built.", 4);
                }
                return;
            case Aim.Repair:
                if (meant == null && SiteUnder(eye, look) is { } site && site.Hostile == DebugMenu.Renegades)
                    Each(listening.Where(Welds), new Order(OrderKind.Build, site.At, site.Id, Queued: queue));
                else if (ours && Others(Welds) is { Length: > 0 } menders)
                    Each(menders, new Order(OrderKind.Repair, meant!.At, Queued: queue));
                else
                    BuildTool.Say("Right click a building or craft of yours to repair it.", 3);
                return;
            case Aim.Store or Aim.Take when ours && Others(HasBag) is { Length: > 0 } carriers:
                if (aim == Aim.Take && Hooks.Count.On)
                {
                    _loading = new LoadPlace(meant!.At, meant.Name, listening.Select(IdOf).Order().ToArray(), carriers.All(c => c is ScannedGrid), queue);
                    BuildTool.Say("Click in the window on the right what to load. Shift + click: more than one thing.", 6);
                }
                else
                    Each(carriers, new Order(aim == Aim.Take ? OrderKind.Fetch : OrderKind.Store, meant!.At, aim == Aim.Take ? 1 : 0, Queued: queue));
                _aimedOnce = true;
                return;
            case Aim.Take when meant == null && listening.Where(HasBag).ToArray() is { Length: > 0 } pickers && (RockUnder(eye, look) ?? SpotUnder(eye, look)) is { } heap:
                Each(pickers, new Order(OrderKind.Fetch, heap.At, Queued: queue));
                _aimedOnce = true;
                return;
            case Aim.Store or Aim.Take:
                BuildTool.Say(aim == Aim.Store ? "Right click a building of yours to unload into." : "Right click a building of yours to load from.", 3);
                return;
            case Aim.HaulPatrol:
                if (!ours || !meant!.Building)
                {
                    _aim = aim;
                    BuildTool.Say(_haulFrom == null ? "Right click a building of yours to load from." : "Right click a building of yours to unload into.", 4);
                    return;
                }
                if (_haulFrom is not { } from)
                {
                    (_haulFrom, _aim) = (meant.At, aim);
                    BuildTool.Say($"They load from \"{meant.Name}\". Now right click the building they unload into.", 8);
                    return;
                }
                _haulFrom = null;
                foreach (var one in listening.Where(HasBag))
                {
                    Tell(one, new Order(OrderKind.Fetch, from, 1, Queued: queue, Repeats: true));
                    Tell(one, new Order(OrderKind.Store, meant.At, Queued: true, Repeats: true));
                }
                BuildTool.Say($"They bring goods to \"{meant.Name}\", over and over.", 4);
                return;
            case Aim.Heal:
                if (meant is not { Person: not 0 } || SideText.Foes(Mine.Side, meant.Side) || listening.Where(l => Heals(l) && IdOf(l) != meant.Person).ToArray() is not { Length: > 0 } doctors)
                {
                    _aim = aim; // they can try again
                    BuildTool.Say("Right click somebody of yours on foot. A medic can't heal themselves.", 4);
                    return;
                }
                Each(doctors, new Order(OrderKind.Heal, meant.At, meant.Person, Queued: queue));
                if (queue)
                    _aim = aim;
                return;
            case Aim.Embark:
                if (ours && meant!.Ship is { Moves: true, Seats: > 0 } ride)
                    Board(listening.Where(OnFoot).ToList(), ride, queue);
                else
                    BuildTool.Say("Right click a craft of yours with passenger seats.", 3);
                return;
            case Aim.Grind:
                if (meant is { Person: 0 } && Others(Grinds) is { Length: > 0 } crushers)
                    Each(crushers, new Order(OrderKind.Grind, meant.At, Queued: queue));
                else
                    BuildTool.Say("Right click a building or craft to grind it down.", 3);
                return;
            case Aim.Dig:
                if (meant == null && Hooks.Ore.On && SpotUnder(eye, look) is { } hole && Ores.At(hole.At, (Vector3D)hole.Up) is { } ore)
                {
                    bool wet = new Order(OrderKind.Harvest, hole.At, Ore: ore.Item).DigsWith == Army.Pump;
                    var diggers = listening.Where(l => Digs(l) && (l is not ScannedGrid || Crafts.ShipOf(l.Entity) is { } ship && (wet ? ship.Pumps : ship.Drills))).ToArray();
                    if (diggers.Length == 0)
                    {
                        _aim = aim;
                        BuildTool.Say(wet ? "It needs a pump for water and oil." : "It needs a drill for that.", 4);
                        return;
                    }
                    double apart = diggers.Where(d => d is ScannedGrid).Select(d => Steering.CraftsApart(GridScanner.Bounds(d.Entity)?.HalfExtent.Length() ?? 3)).DefaultIfEmpty(2.5).Max();
                    var places = Steering.Spread(hole.At, (Vector3D)hole.Up, (Vector3D)look, diggers.Length, apart);
                    for (int i = 0; i < diggers.Length; i++)
                    {
                        // Beside each other, as long as there is the same ore below them too.
                        Vector3D place = NaturalGround(places[i], hole.Up) ?? hole.At;
                        if (diggers.Length == 1 || !ReferenceEquals(Ores.At(place, (Vector3D)hole.Up)?.Item, ore.Item))
                            place = hole.At;
                        Tell(diggers[i], new Order(OrderKind.Harvest, place, Ore: ore.Item, Depth: ore.Body.Depth, Queued: queue));
                    }
                }
                else
                {
                    _aim = aim; // they can try again
                    BuildTool.Say("There is no ore here. Right click the ground above an ore deposit.", 4);
                }
                return;
        }
        bool patrol = aim == Aim.Patrol || queue && listening.All(l => OrderOf(l)?.Kind == OrderKind.Patrol);
        if (halt)
        {
            _aim = Aim.None;
            order = new Order(OrderKind.Stop, default);
        }
        else if (!patrol && meant != null && SideText.Foes(Mine.Side, meant.Side))
            order = new Order(OrderKind.Attack, meant.At, meant.Person, Queued: queue);
        else
        {
            // At a building or craft: to the side of it they come from. At an icon: where that is.
            (Vector3D At, Vector3 Up, bool OnGround)? clicked;
            if (meant != null || icon != null)
            {
                Vector3D to = meant?.Middle ?? icon!.Value;
                Vector3 up = UpAt(to);
                Vector3D from = Steering.Along(to, who.Entity.Data.GetWorldTransform().Position, (Vector3D)up);
                if (meant != null && from.Length() > 1)
                    to += Vector3D.Normalize(from) * Math.Min(from.Length(), meant.Wide + (listening.Any(l => l is ScannedGrid) ? 12 : 4));
                var ground = NaturalGround(to, up);
                clicked = (ground ?? to, up, ground != null);
            }
            else
                clicked = RockUnder(eye, look) ?? SpotUnder(eye, look);
            if (clicked is not { } spot)
            {
                BuildTool.Say("Point at the ground.", 2);
                return;
            }
            _aim = Aim.None;
            several = listening.Length > 1;
            order = new Order(patrol ? OrderKind.Patrol : advance ? OrderKind.AttackMove : OrderKind.Move, spot.At, Queued: queue);
            if (several)
            {
                // Each gets a place of their own, seen from where they come from.
                Vector3D middle = Vector3D.Zero;
                foreach (var one in listening)
                    middle += one.Entity.Data.GetWorldTransform().Position / listening.Length;
                int first = IdOf(listening[0]);
                Vector3D way = spot.At - (queue && _sentTo is { } before && before.First == first ? before.At : middle);
                _sentTo = (spot.At, first);
                // People in front, crafts behind them with more room.
                var people = listening.Where(l => l is not ScannedGrid).ToArray();
                var crafts = listening.Where(l => l is ScannedGrid).ToArray();
                double deep = Send(people, spot.At, Steering.PeopleApart);
                if (crafts.Length > 0)
                {
                    double apart = Steering.CraftsApart(crafts.Max(c => GridScanner.Bounds(c.Entity)?.HalfExtent.Length() ?? 3));
                    Send(crafts, people.Length > 0 && way.Length() > 1 ? spot.At - Vector3D.Normalize(way) * (apart + deep) : spot.At, apart);
                }

                // How far back the last of them stands.
                double Send(Selectable[] some, Vector3D at, double apart)
                {
                    var spots = Steering.Places(shape, at, (Vector3D)spot.Up, way, some.Length, apart);
                    for (int i = 0; i < some.Length; i++)
                        Tell(some[i], order with { At = spot.OnGround ? OnRock(spots[i], spot.Up) ?? NaturalGround(spots[i], spot.Up) ?? spots[i] : spots[i] });
                    return way.Length() > 1 ? spots.Select(s => Vector3D.Dot(at - s, Vector3D.Normalize(way))).DefaultIfEmpty(0).Max() : 0;
                }
                return;
            }
        }
        foreach (var one in listening) // people with a grinder, and a craft without turrets, go at it with that
            Tell(one, order is { Kind: OrderKind.Attack, Person: 0 } && (one is Trooper { Person.Kind: Army.Grinder } || one is ScannedGrid && Crafts.ShipOf(one.Entity) is { Grinds: true, Armed: false }) ? order with { Kind = OrderKind.Grind } : order);

    }

    /// <summary>Whether somebody stands inside a box that was dragged over the window.</summary>
    private static bool InBox(CameraComponent camera, Vector2I client, Box frame, Selectable who)
    {
        if (GridScanner.Bounds(who.Entity) is not { } box)
            return false;
        var eye = camera.Entity.Data.GetWorldTransform();
        if (Vector3D.Dot(box.Center - eye.Position, (Vector3D)eye.Orientation.GetForward()) <= 0)
            return false;
        Vector2 at = camera.WorldToScreenPoint(box.Center), least = ToPicture(camera, client, new Vector2((float)frame.X, (float)frame.Y)),
            most = ToPicture(camera, client, new Vector2((float)(frame.X + frame.Width), (float)(frame.Y + frame.Height)));
        return at.X >= least.X && at.X <= most.X && at.Y >= least.Y && at.Y <= most.Y;
    }

    private static void SaveSelected(Session session, Selectable? selected)
    {
        if (selected is ScannedGrid grid)
            Designs.Save(session, grid, text => BuildTool.Say(text));
        else
            BuildTool.Say("Select a grid first.");
    }

    /// <summary>An empty place for the editor: well above the ground, where the sun stands half high, also while it is night here.</summary>
    private static WorldTransform EditorSite(Session session)
    {
        Vector3 up = Camera.Up;
        Vector3D at = Camera.Focus + (Vector3D)up * 3000.0;
        if (PlanetAt(session, Camera.Focus) is { } planet)
        {
            Vector3 sun = -session.Get<ISun>().GetSunNormal();
            Vector3D center = planet.Transform.Position;
            up = Vector3.Normalize(sun + Vector3.CalculatePerpendicularVector(sun) * 0.9f);
            double radius = (Camera.Focus - center).Length();
            at = center + (Vector3D)up * radius;
            at = (TerrainAt(planet, at) ?? at) + (Vector3D)up * 2500.0;
        }
        return new WorldTransform(at, Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector(up), up));
    }

    private static Site? SiteUnder(Vector3D eye, Vector3D look) =>
        Construction.Under(eye, look, SpotUnder(eye, look) is { } spot ? (spot.At - eye).Length() : double.PositiveInfinity);

    /// <summary>Where a design would go: the ground under the mouse, or in space the level of the point being looked at.</summary>
    public static (Vector3D At, Vector3 Up, bool OnGround)? SpotUnder(Vector3D origin, Vector3D direction)
    {
        if (_session is not { } session)
            return null;
        if (PlanetAt(session, Camera.Focus) is { } planet)
        {
            Vector3D center = planet.Transform.Position;
            var hit = SitePlanner.GroundAlong(origin, direction, point =>
                TerrainAt(planet, point) is { } ground ? Vector3D.Dot(point - ground, Vector3D.Normalize(point - center)) : null, 60_000);
            if (hit is not { } at)
                return null;
            var up = (Vector3)Vector3D.Normalize(at - center);
            return (NaturalGround(at, up) ?? at, up, true);
        }
        double along = Vector3D.Dot(direction, (Vector3D)Camera.Up);
        double t = Math.Abs(along) < 0.02 ? -1 : Vector3D.Dot(Camera.Focus - origin, (Vector3D)Camera.Up) / along;
        return (t > 0 && t < 5 * MaxSpaceReach ? origin + direction * t : origin + direction * Camera.Distance, Camera.Up, false);
    }

    private const double MaxSpaceReach = 2000;

    /// <summary>Whether the mouse points past the blocks of whatever is there, at the ground.</summary>
    private static bool PastBlocks(Vector3D eye, Vector3D look)
    {
        if (_session is not { } session)
            return false;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = eye, Direction = (Vector3)(Vector3D.Normalize(look) * 5 * MaxSpaceReach) };
        session.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        foreach (var hit in buffer)
            return Entity.TryGetFromDataEntity(new DEntityContext(session.Scene, hit.Body)) is { } entity && VoxelStorageComponentBase.IsEntityVoxel(entity);
        return false;
    }

    /// <summary>
    /// The ground under the mouse as it really is there, with the rocks on it. Some of the game's loose rocks are things of
    /// their own, others are part of the planet, and its surface (SpotUnder) knows of neither. Null where no physics is loaded.
    /// </summary>
    private static (Vector3D At, Vector3 Up, bool OnGround)? RockUnder(Vector3D origin, Vector3D direction)
    {
        double far = SpotUnder(origin, direction) is { OnGround: true } spot ? (spot.At - origin).Length() + 5 : 5 * MaxSpaceReach;
        return Rock(origin, Vector3D.Normalize(direction) * far) is { } at ? (at, UpAt(at), true) : null;
    }

    /// <summary>The top of the rock or the ground straight above or below a place.</summary>
    private static Vector3D? OnRock(Vector3D at, Vector3 up) => Rock(at + (Vector3D)up * 40, (Vector3D)up * -80);

    /// <summary>Where a line first meets a rock or the ground, whatever people and grids are in the way. Null when it meets nothing.</summary>
    private static Vector3D? Rock(Vector3D from, Vector3D way)
    {
        if (_session is not { } session)
            return null;
        var passed = new List<DEntity>();
        while (passed.Count < 16)
        {
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = from, Direction = (Vector3)way };
            foreach (var one in passed)
                args.IgnoredEntities.Add(one);
            session.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
            args.Dispose();
            DEntity? met = null;
            foreach (var hit in buffer)
            {
                met = hit.Body;
                if (Entity.TryGetFromDataEntity(new DEntityContext(session.Scene, hit.Body)) is { } entity && VoxelStorageComponentBase.IsEntityVoxel(entity))
                    return hit.Position;
                break;
            }
            if (met is not { } before || passed.Contains(before))
                return null;
            passed.Add(before); // somebody or something stands before it
        }
        return null;
    }

    /// <summary>
    /// The ground straight above or below a point, not the grids on it. Where the game has physics loaded
    /// this is the ground as it really is, also after digging.
    /// </summary>
    public static Vector3D? NaturalGround(Vector3D at, Vector3 up)
    {
        if (_session is not { } session || TerrainAt(PlanetAt(session, at), at) is not { } terrain)
            return null;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = terrain + (Vector3D)up * 30.0, Direction = up * -60f };
        session.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        foreach (var hit in buffer)
            return Entity.TryGetFromDataEntity(new DEntityContext(session.Scene, hit.Body)) is { } entity && VoxelStorageComponentBase.IsEntityVoxel(entity)
                ? hit.Position : terrain;
        return terrain;
    }


    private const double Hearing = 400;

    /// <summary>Whether something is close enough to the camera of the command view to be heard.</summary>
    public static bool Hears(Vector3D place) => _camera is not { } camera || (camera.Entity.Data.GetWorldTransform().Position - place).Length() < Hearing;

    private static void LeaveCamera()
    {
        var camera = _camera;
        if (camera == null)
            return;
        _camera = null;
        _cameraSession = null;
        Paths.Clear();
        CommanderMind.Leave();
        _hovered = null;
        _wasEditing = false;
        ViewSignals.Around(null);
        GridIcons.Set(null);
        Ores.Set(null);
        AreaLoader.Request(null);
        Fog.ShowAll();
        CommanderBody.Restore();
        if (camera.Entity.Scene is not { } scene || !scene.IsEntityAlive(camera.Entity.DEntity))
            return;
        camera.SetTransformOverride(null);
        // The stock camera only moves when the player does, so put it back where it was.
        camera.Entity.Data.SetWorldTransform(in _cameraBefore);
        camera.SetNextTransitionNonSmooth();
        Log.Write("Command view off.");
    }

    private static void Draw(UI3DSessionComponent ui, CameraComponent camera, Commander? commander, Selectable? selected, Selectable[] many, Selectable? hovered)
    {
        if (commander != null && CommanderBox(commander, camera) is { } person)
            Outline(person, commander, new ColorSRGB(1f, 1f, 1f, 0.9f));
        foreach (var trooper in Troopers.Seen)
            if (CommanderBox(trooper, camera) is { } soldier)
                Outline(soldier, trooper, trooper.Person.Side == Side.Hostile ? new ColorSRGB(1f, 0.35f, 0.3f, 0.9f) : trooper.Person.Side == Side.Locals ? new ColorSRGB(1f, 0.85f, 0.2f, 0.9f) : new ColorSRGB(0.4f, 0.95f, 0.45f, 0.9f));
        Vector3D eye = camera.Entity.Data.GetWorldTransform().Position;
        int pieces = 0;
        long started = Stopwatch.GetTimestamp();
        _lookups = 0;
        // Where the selected one is going: green to go there, yellow to dig, blue on patrol, red to fight.
        foreach (var one in many.Length > 0 ? many : selected != null ? new[] { selected } : Array.Empty<Selectable>())
        {
            if (OrderOf(one) is not { Kind: not OrderKind.Stop } now || !GridScanner.Alive(one.Entity))
                continue;
            // The whole way: to where it goes now, from there to the next place, and for a patrol back round.
            Vector3D from = GridScanner.Bounds(one.Entity)?.Center ?? one.Entity.Data.GetWorldTransform().Position;
            var route = NextOf(one).Prepend(now).Where(o => o.HasPlace).ToList();
            if (route.Count > 1 && Order.ComesBack(now))
                Line(ui, eye, (one.Entity, -1), route[^1].At, route[0].At, Shade(route[0]), ref pieces);
            int leg = 0;
            foreach (var order in route)
            {
                Line(ui, eye, (one.Entity, leg++), from, order.At, Shade(order), ref pieces);
                from = order.At;
                var mark = new OrientedBoundingBoxD(order.At, new Vector3D(Math.Max(0.8, (order.At - eye).Length() * 0.006)), Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector(Camera.Up), Camera.Up));
                ui.DrawHighlightOutline(mark, Shade(order), 3f, 0.6f);
            }
        }

        // Where new units of the selected building go.
        if (many.Length == 0 && selected is ScannedGrid { Category.IsBuilding: true } home && GridScanner.Bounds(home.Entity) is { } walls && WorldState.RallyAt(home.Entity.Data.GetWorldTransform().Position) is { } rally)
        {
            var blue = new ColorSRGB(0.35f, 0.75f, 1f, 1f);
            Line(ui, eye, (home.Entity, -2), walls.Center, rally, blue, ref pieces);
            double tall = Math.Max(1.5, (rally - eye).Length() * 0.02), thick = tall * 0.12;
            var flag = new OrientedBoundingBoxD(rally + (Vector3D)Camera.Up * tall, new Vector3D(thick, tall, thick), Quaternion.CreateFromForwardUp(Vector3.CalculatePerpendicularVector(Camera.Up), Camera.Up));
            ui.DrawHighlightOutline(flag, blue, 3f, 0.6f);
        }
        if (pieces > 0)
            Timers.Since("route lines", started);
        if (Paths.Count > 0 && Now - _pathsSwept > 2)
        {
            _pathsSwept = Now;
            foreach (var old in Paths.Where(p => Now - p.Value.Used > 2).Select(p => p.Key).ToList())
                Paths.Remove(old);
        }

        foreach (var grid in GridScanner.Grids)
        {
            if (Fog.Hides(grid.Entity) || GridScanner.Bounds(grid.Entity) is not { } box)
                continue;
            Outline(box, grid, !grid.Category.Complete ? new ColorSRGB(0.6f, 0.6f, 0.6f, 0.6f)
                : grid.Category.IsBuilding ? new ColorSRGB(0.3f, 0.7f, 1f, 0.9f) : new ColorSRGB(0.4f, 0.95f, 0.45f, 0.9f));
        }

        void Outline(OrientedBoundingBoxD box, Selectable thing, ColorSRGB color)
        {
            bool isSelected = ReferenceEquals(thing.Entity, selected?.Entity) || Array.Exists(many, m => ReferenceEquals(m.Entity, thing.Entity)), isHovered = ReferenceEquals(thing.Entity, hovered?.Entity);
            ui.DrawHighlightOutline(box, isSelected ? new ColorSRGB(1f, 0.75f, 0.2f, 1f) : color, isSelected ? 4f : isHovered ? 3f : 1.5f, isSelected ? 0.5f : 0.2f);
        }
    }


    private static ColorSRGB Shade(Order order) => order.Kind switch
    {
        OrderKind.Move or OrderKind.Board => new ColorSRGB(0.4f, 0.95f, 0.45f, 1f), OrderKind.Harvest or OrderKind.Build or OrderKind.Repair or OrderKind.Store or OrderKind.Fetch or OrderKind.Heal => new ColorSRGB(1f, 0.85f, 0.3f, 1f),
        OrderKind.Patrol => new ColorSRGB(0.35f, 0.75f, 1f, 1f), _ => new ColorSRGB(1f, 0.35f, 0.3f, 1f),
    };

    private const int MostPieces = 600, MostLookups = 96; // in one frame
    private const double SecondsPerPath = 0.5, SecondsPerStillPath = 3;

    /// <summary>Where a line runs just above the ground.</summary>
    private sealed record GroundPath(Vector3D From, Vector3D To, double At, Vector3D[] Points)
    {
        public double Used { get; set; }
    }

    // World step only.
    private static readonly Dictionary<(Entity Who, int Leg), GroundPath> Paths = new();
    private static double _pathsSwept;
    private static int _lookups;

    private static Vector3D[] OnGround(Session session, Vector3D from, Vector3D to, int count)
    {
        var planet = PlanetAt(session, from);
        var points = new Vector3D[count];
        for (int i = 1; i <= count; i++)
        {
            Vector3D at = from + (to - from) * ((double)i / count);
            if (planet != null && TerrainAt(planet, at) is { } ground)
            {
                Vector3D up = Vector3D.Normalize(at - planet.Transform.Position);
                at += up * Math.Max(0, 0.6 - Vector3D.Dot(at - ground, up));
            }
            points[i - 1] = at;
        }
        return points;
    }

    /// <summary>A line of a route, just above the ground so that hills don't hide it. From up in the air it goes down to the next place.</summary>
    /// <param name="key">Whose line, and which part of their route: where it runs is kept for a moment.</param>
    /// <param name="pieces">Drawn so far in this frame: with a whole army selected the last ones are left out.</param>
    private static void Line(UI3DSessionComponent ui, Vector3D eye, (Entity Who, int Leg) key, Vector3D from, Vector3D to, ColorSRGB color, ref int pieces)
    {
        double length = (to - from).Length();
        if (length < 0.5 || _session is not { } session)
            return;
        int count = Math.Clamp((int)(length / 12), 1, 24);
        if ((pieces += count) > MostPieces)
            return;
        bool known = Paths.TryGetValue(key, out var path) && (path.To - to).Length() < 0.1;
        // Also now and then when nothing moved: the ground far away may not have been loaded the first time.
        if (!known || Now - path!.At > ((path.From - from).Length() > 0.5 ? SecondsPerPath : SecondsPerStillPath))
        {
            // Asking for the height of the ground is the dear part. What doesn't fit into this frame comes in the next ones.
            if (_lookups == 0 || _lookups + count <= MostLookups)
            {
                _lookups += count;
                Paths[key] = path = new GroundPath(from, to, Now, OnGround(session, from, to, count));
            }
            else if (!known)
                return;
        }
        path!.Used = Now;
        Vector3D last = from - eye, along = to - from;
        foreach (var at in path.Points)
        {
            if (Vector3D.Dot(at - from, along) <= 0)
                continue; // they are past it already
            Vector3D next = at - eye, side = Vector3D.Cross(next - last, last + next);
            double wide = side.Length(), far = ((last + next) / 2).Length();
            if (wide > 1e-9)
                ui.DrawLine((Vector3)last, color, (Vector3)next, color, (Vector3)(side * (Math.Max(0.08, far * 0.002) / wide)));
            last = next;
        }
    }

    // ------------------------------------------------------------------ overlay (input step)

    private static void Publish(bool inWorld, bool menuOpen)
    {
        bool visible = inWorld && !menuOpen && !Loading, active = _active;
        double now = Clock.Elapsed.TotalSeconds, passed = Math.Min(now - _publishedAt, 0.1);
        _publishedAt = now;

        // The full list stays until it is hidden. The two one-line reminders go away by themselves:
        // how to open the view (once per world) and how to get the list back.
        bool startHint = visible && !active && _hintsVisible, reminder = visible && active && !_hintsVisible;
        if (startHint)
            _startHintFor += passed;
        _reminderFor = reminder ? _reminderFor + passed : 0;
        double opacity = startHint ? HintFade.Opacity(_startHintFor) : reminder ? HintFade.Opacity(_reminderFor) : 1;
        if (active != _hudHidden)
        {
            _hudHidden = active;
            Overlay.HideHud(active);
        }
        bool editing = active && Editor.IsOpen;
        var edit = editing ? Hooks.Edit.Run(() => Editor.State(now), default) : default;
        var armed = active ? BuildTool.Armed : null;
        // With a design in hand the panel explains that design.
        var selected = active ? _selected : null;
        var panel = editing ? edit.Panel : armed != null
            ? armed.IsTool ? null : new SelectionPanel(armed.Name, armed.Category.Title, armed.AsBuilding ? "Building (stationary)" : "Unit (moving)", armed.Category.Complete, null, DebugMenu.Details ? armed.Category.Reasons : Array.Empty<ReasonLine>(), Stats: BuildTool.MiningStats.Concat(Treasury.Lines(armed)).ToArray())
            : active && _loading is { } source ? new SelectionPanel(source.Name, "Load what?", "Click it. Shift + click: more than one thing", true, null, Array.Empty<ReasonLine>(), Goods: Inspector.LoadsOf(source.At, source.Name), Picks: true)
            : active && _many is { Length: > 0 } many ? PanelOf(many) : PanelOf(selected) is { } about ? about with { Goods = Inspector.GoodsOf(selected!), Followed = selected is ScannedGrid { Category.IsBuilding: true } ? null : ReferenceEquals(Volatile.Read(ref _follow), selected!.Entity) } : null;
        int shapes = 0;
        var groups = active && !editing && Hooks.Soldiers.On ? GroupButtons(out shapes).Select(b => new SideButton(b.Text, b.On)).ToArray() : null;
        var actions = active && !editing && armed == null && panel != null && Hooks.Soldiers.On ? UnitActions().Select(a => new SideButton(a.Text, a.On)).ToArray() : null;
        string? note = BuildTool.Note(now) ?? (armed != null && BuildTool.Mining.Count > 0 ? string.Join("   ", BuildTool.Mining) : null);
        var bar = editing ? edit.Bar : active && visible && Hooks.Build.On ? Hooks.Build.Run(() => BlueprintBar.State(note, now), null) : null;
        string barText = bar == null ? $"{editing}|{Overlay.Size}"
            : $"{Overlay.Size}|{bar.Tab}|{bar.Page}|{bar.Pages}|{bar.Armed}|{note}|{string.Join(";", bar.Tabs)}|{string.Join(";", bar.Items)}|{bar.Note}|{bar.Hint}|{bar.Tip}|{bar.Out}|{bar.Open}";
        if (edit.View is { } view)
            barText += "|" + view.Key();
        IReadOnlyList<TotalTile>? totals = null;
        int overTotal = -1;
        if (active && !editing && Hooks.Count.On)
        {
            totals = Economy.Tiles();
            overTotal = BarLayout.At(TotalsLayout.Of(Overlay.Size.Width, totals.Count), BarPointer.X, BarPointer.Y);
            barText += $"|{overTotal}|" + string.Join("|", totals.Select(t => $"{t.Value} {t.Change}")) + (overTotal < 0 ? "" : string.Join("|", totals[overTotal].Details) + totals[overTotal].Table?.Key);
        }
        ListView? units = null;
        if (active && !editing && Hooks.Soldiers.On)
        {
            var (wide, high) = Overlay.Size;
            var chosen = _many.Length > 0 ? _many.Select(IdOf).ToHashSet() : _selected is { } one ? new HashSet<int> { IdOf(one) } : new HashSet<int>();
            units = List.View(Roster.All(), chosen.Contains, wide, BarLayout.TopOf(high, BlueprintBar.Out), BarPointer, now);
            barText += "|" + units.Key();
        }
        var debug = active && !editing && DebugMenu.Open ? DebugMenu.Rows : null;
        var guide = active && !editing && Tutorial.Open ? Tutorial.Pages : null;
        barText += $"|{guide != null}{Tutorial.Key}|{debug != null}{DebugMenu.Key}{(groups == null ? "" : string.Join(";", groups))}|{(actions == null ? "" : string.Join(";", actions))}{CanOrder}{_aim}{UnitsOfSelected}{BuildTool.Snap}{ConveyorTool.Started}{CableTool.Started}";
        string? text = panel == null ? null
            : $"{panel.Name}|{panel.Title}|{panel.Subtitle}|{panel.Followed}|{panel.Health}|{panel.Warning}|{panel.Story}|{string.Join(";", panel.Stats ?? Array.Empty<string>())}|{string.Join(";", panel.Reasons)}|{(panel.Goods is { } goods ? string.Join("|", goods.Select(g => g.Heading + string.Join(";", g.Lines()))) : "")}";
        var state = (visible, active, _hintsVisible, opacity, text);
        if (_everShown && state.Equals(_shown) && barText == _shownBar)
            return;
        _shownBar = barText;
        _everShown = true;
        _shown = state;
        if (!visible || !active)
            Overlay.ShowDrag(null);
        if (!visible)
        {
            Overlay.Show(null);
            return;
        }

        string toggle = PluginKeys.Label("rts-view", ToggleDefault), hints = PluginKeys.Label("hints", HintsDefault);
        var list = new List<KeyHint>();
        if (editing && _hintsVisible)
        {
            list.AddRange(edit.Hints ?? Array.Empty<KeyHint>());
            list.Add(new(PluginKeys.Label("building-or-unit", KindDefault), "building / unit"));
            list.Add(new(PluginKeys.Label("take-back", UndoDefault), "undo"));
            list.Add(new(hints, "hide these hints"));
            list.Add(new(PluginKeys.Label("editor", EditorDefault), "back to the command view"));
        }
        else if (armed is { Cable: true } && _hintsVisible)
        {
            list.Add(new("Left click", CableTool.Started ? "connect to another power connector, or take that cable away" : "start at a power connector"));
            list.Add(new("Right click", CableTool.Started ? "start somewhere else" : "put it away"));
            list.Add(new(hints, "hide these hints"));
        }
        else if (armed is { Line: not null } && _hintsVisible)
        {
            list.Add(new("Left click", ConveyorTool.Started ? "end it here, or at another connector" : "start at a connector (Shift: keep laying)"));
            list.Add(new("Right click", ConveyorTool.Started ? "start somewhere else" : "put it away"));
            list.Add(new(hints, "hide these hints"));
        }
        else if (armed != null && _hintsVisible)
        {
            list.Add(new("Left click", "place it (Shift: keep placing)"));
            list.Add(new("Z / X", "turn it"));
            list.Add(new("C", "tip it over, if it lies on its side"));
            if (armed.AsBuilding)
                list.Add(new(SnapKey, BuildTool.Snap ? "grid snapping: on" : "grid snapping: off"));
            if (DebugMenu.SwitchKind)
                list.Add(new(PluginKeys.Label("building-or-unit", KindDefault), "place as building / unit"));
            list.Add(new("Right click / Esc", "put it away"));
            list.Add(new(PluginKeys.Label("ores", OresDefault), "ores: full text / icons / hidden"));
            list.Add(new(hints, "hide these hints"));
        }
        else if (active && _hintsVisible)
        {
            list.Add(new(PluginKeys.Label("tutorial", TutorialDefault), "HOW TO PLAY"));
            if (CanOrder)
            {
                list.Add(new("Right click", _selected switch
                {
                    Commander => "go there, attack something hostile, dig up ore",
                    Trooper { Person.Kind: Army.Miner } => "go there, attack something hostile, dig up ore",
                    _ => "go there, attack something hostile",
                }));
                list.Add(new("Alt + right click", "attack move: shoot at hostiles on the way"));
                list.Add(new("Shift + right click", "do that after everything else (a route)"));
                list.Add(new("X", "stop"));
                if (_selected is { } chosen && BuildsAlone(chosen) != null)
                    list.Add(new("Right click on Build", "go to building sites by themselves: on / off"));
            }
            else if (Trains)
                list.Add(new("Right click", "where its new units go (on itself: nowhere)"));
            if (Hooks.Edit.On)
                list.Add(new(PluginKeys.Label("editor", EditorDefault), "EDITOR: design your own units and buildings"));
            list.Add(new("W A S D", "move the view (Shift: faster)"));
            list.Add(new("Space / Ctrl", "up / down, hold to speed up (up to space)"));
            list.Add(new("Q / E", "turn"));
            list.Add(new("Mouse wheel", "zoom (Shift: faster)"));
            list.Add(new("Middle mouse", "drag to look around"));
            list.Add(new("Left click", "select a grid, your commander or a soldier"));
            list.Add(new("Shift / Ctrl + click", "select one more, or not; in the list Shift: all between"));
            list.Add(new("Left drag", "select several units; a button makes a group"));
            list.Add(new("Double click", "go to it, also on signal icons"));
            if (DebugMenu.SwitchKind)
                list.Add(new(PluginKeys.Label("building-or-unit", KindDefault), "selected: switch building / unit"));
            list.Add(new(PluginKeys.Label("center", CenterDefault), "back to your commander"));
            list.Add(new("1 - 9 / Tab", "pick a design / next category"));
            list.Add(new(PluginKeys.Label("ores", OresDefault), "ores: full text / icons / hidden"));
            list.Add(new(PluginKeys.Label("save-design", SaveDefault), "save the selected grid as a design"));
            if (DebugMenu.DeleteGrids)
                list.Add(new(PluginKeys.Label("take-back", UndoDefault), "take back the last one placed"));
            list.Add(new(SnapKey, BuildTool.Snap ? "grid snapping: on" : "grid snapping: off"));
            list.Add(new(DebugKey, "debug menu"));
            if (DebugMenu.DeleteGrids)
                list.Add(new(PluginKeys.Label("delete-grid", DeleteDefault), "remove the selected grid"));
            list.Add(new(hints, "hide these hints"));
            list.Add(new($"{toggle} / Esc", "back to normal view"));
        }
        else if (opacity == 0)
        {
        }
        else if (active)
            list.Add(new(hints, "show key hints"));
        else if (_hintsVisible)
        {
            list.Add(new(toggle, "command view"));
        }

        Overlay.Show(new OverlayState(editing && _hintsVisible ? "EDITOR" : armed != null && _hintsVisible ? "PLACING" : active && _hintsVisible ? "COMMAND VIEW" : null, list, opacity, panel, bar, edit.View, totals, debug, overTotal, groups, units, actions is { Length: > 0 } ? actions : null, shapes, guide, Tutorial.Page));
    }

    /// <summary>Several people at once: how many of what, and what they are doing.</summary>
    private static SelectionPanel PanelOf(Selectable[] many)
    {
        static string Count(IEnumerable<string> what) => string.Join(", ", what.GroupBy(w => w).OrderByDescending(g => g.Count()).Select(g => g.Count() == 1 ? g.Key : $"{g.Count()} x {g.Key}"));
        var own = UnitGroups.Of(many.Select(IdOf).ToArray());
        var health = many.Where(m => m.Health != null).Select(m => m.Health!.Fraction).DefaultIfEmpty(1).Average();
        return new(own == null ? null : $"Group {own.Number}", $"{many.Length} units", SideText.Of(DebugMenu.Renegades ? Side.Hostile : Side.Yours), true, new Health(health, $"{Math.Round(health * 100):0}% on average"), Array.Empty<ReasonLine>(),
            Stats: new[] { Count(many.Select(m => m is Commander ? "Commander" : m.Name)), UnitGroups.Doing(many.Select(m => m is Trooper t ? t.Person.Doing : m is ScannedGrid ? Crafts.ShipOf(m.Entity)?.Doing ?? "" : Army.CommanderDoing)) }.Where(l => l != "").ToArray());
    }

    private static SelectionPanel? PanelOf(Selectable? selected) => selected switch
    {
        ScannedGrid gone when !GridScanner.Alive(gone.Entity) => null, // replaced or destroyed since it was selected
        ScannedGrid g when g.Category.IsBuilding && WorldState.CentreAt(g.Entity.Data.GetWorldTransform().Position) is { } centre => CentrePanel(g, centre),
        ScannedGrid g => new(g.Name, g.Category.Title, (g.Category.IsBuilding ? "Building (stationary)" : "Unit (moving)") + (SideText.Of(g.Side) is { } side ? ", " + side.ToLowerInvariant() : ""), g.Category.Complete, g.Health, Blocks(g.Category.Reasons), Stats: StatsOf(g), Story: g.Category.Complete ? PopulationRules.Story(g.Category.Title) : null),
        Commander c => new(c.Name, "Commander", SideText.Of(Side.Yours), true, c.Health, Array.Empty<ReasonLine>(), Stats: Lines(Army.CommanderDoing, Then(CommanderMind.Next), Research.ShieldText)),
        Trooper t => new(null, t.Name, SideText.Of(t.Person.Side), true, t.Health, Array.Empty<ReasonLine>(), Stats: Lines(t.Person.Doing, Then(t.Person.Next)), Story: PopulationRules.Story(t.Person.Kind ?? "")),
        _ => null,
    };

    private static string[]? Lines(params string?[] lines) => lines.Where(l => !string.IsNullOrEmpty(l)).Select(l => l!).ToArray() is { Length: > 0 } some ? some : null;

    private static string? Then(IReadOnlyList<Order> next) => next.Count == 0 || next[0].Kind == OrderKind.Patrol ? null : $"Then {next.Count} more {(next.Count == 1 ? "order" : "orders")}";

    private static IReadOnlyList<string>? StatsOf(ScannedGrid g)
    {
        var ship = Crafts.ShipOf(g.Entity);
        if (g.Category.IsBuilding || ship is not { Moves: true })
            return Lines((Production.Of(g)?.Lines ?? Array.Empty<string>()).Concat(SteamPower.LinesOf(g)).Concat(Research.LinesOf(g)).Concat(Ores.StationOf(g) ?? Array.Empty<string>()).Append(ship is { Shoots: true } ? ship.Doing : ship is { Dark: true } ? "No electricity: its turrets don't shoot" : null).Append(DarkOf(g)).Concat(PowerOf(g)).ToArray());
        return Lines(ship.Doing, Then(ship.Next), ship.Flies ? (ship.InSpace ? "In space: it flies straight to wherever it is sent" : double.IsInfinity(ship.Height) ? "On its way up to space" : $"Flies {ship.Height:0} m above the ground") : null, ship.Seats > 0 ? $"Passengers: {ship.Riders} of {ship.Seats}" : null);
    }

    private static string? DarkOf(ScannedGrid g) => GridScanner.Alive(g.Entity) && UnitPower.DarkAt(g.Entity.Data.GetWorldTransform().Position) ? "No electricity: it can't make units" : null;
    private static IReadOnlyList<string> PowerOf(ScannedGrid g) => Inspector.PowerOf(g)?.Lines(always: g.Category.IsBuilding) ?? Array.Empty<string>();

    /// <summary>The list of its blocks, which the command view only shows when the debug menu says so.</summary>
    private static IReadOnlyList<ReasonLine> Blocks(IReadOnlyList<ReasonLine> reasons) => DebugMenu.Details ? reasons : Array.Empty<ReasonLine>();

    private static SelectionPanel CentrePanel(ScannedGrid g, Centre centre)
    {
        var lines = centre.Running ? PopulationRules.Lines(centre.Stage, centre.Development, centre.People, centre.Supplied, _rules, CentreLife.Speed).ToArray()
            : new[] { "Unfinished: it does not grow" };
        lines = lines.Concat(PowerOf(g)).ToArray();
        // What it gets says more than the list of what it needs.
        Volatile.Write(ref _shownCentre, new[] { centre.At });
        var reasons = centre.Running ? PopulationRules.Supply(centre.Stage, centre.Supplied, _rules, WorldState.OffAt(centre.At), switches: SideText.Belongs(g.Side, Mine)).Concat(Blocks(g.Category.Reasons).Where(r => r is not { State: LineState.Info, Block: "Takes" })).ToArray() : Blocks(g.Category.Reasons);
        return new(g.Name, g.Category.Title, "Population centre" + (SideText.Of(g.Side) is { } side ? ", " + side.ToLowerInvariant() : ""), g.Category.Complete, g.Health, reasons, CentreBuilder.Why(centre.At), lines, PopulationRules.Story(centre.Stage, GridRules.People(g.Blocks)));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>From window pixels to pixels of the rendered picture.</summary>
    private static Vector2 ToPicture(CameraComponent camera, Vector2I client, Vector2 mouse) =>
        new(mouse.X * camera.Resolution.X / Math.Max(client.X, 1), mouse.Y * camera.Resolution.Y / Math.Max(client.Y, 1));

    /// <summary>The commander as seen this frame, also while they sit in a craft. Null while dead.</summary>
    private static Commander? _person; // as last read; client scene only

    private static Commander? ReadCommander(Session session) => _person = LookAtCommander(session);

    private static Commander? LookAtCommander(Session session)
    {
        var body = session.Get<ClientPlayersSessionComponent>().LocalPlayerController?.GetTopControllable<CharacterControllableComponent>()?.Entity;
        if (body == null || body.TryGet<CharacterLifeComponent>() is not { IsAlive: true } life)
            return null;
        string name = body.TryGet<PlayerCharacterNameProviderComponent>()?.DisplayName.ToString() ?? "";
        return new Commander(body, name, Health.OfCommander(life.Health, life.MaxHealth, Army.Toughness));
    }

    /// <summary>The box of the commander or a soldier, never smaller on screen than is easy to see and click.</summary>
    private static OrientedBoundingBoxD? CommanderBox(Selectable person, CameraComponent camera)
    {
        if (GridScanner.Bounds(person.Entity) is not { } box)
            return null;
        double least = (box.Center - camera.Entity.Data.GetWorldTransform().Position).Length() * 0.008;
        box.HalfExtent = new Vector3D(Math.Max(box.HalfExtent.X, least), Math.Max(box.HalfExtent.Y, least), Math.Max(box.HalfExtent.Z, least));
        return box;
    }

    /// <summary>What is under the mouse. Small things standing on a base win over the base: see GridPicker.</summary>
    private static Selectable? Pick(Session session, CameraComponent camera, Vector2I client, Vector2 mouse, Commander? commander)
    {
        if (client.X <= 0 || client.Y <= 0)
            return null;
        Vector2 screen = ToPicture(camera, client, mouse);
        Vector3D origin = camera.Entity.Data.GetWorldTransform().Position;
        Vector3D direction = camera.ScreenToWorldPoint(in screen) - origin;
        double length = direction.Length();
        if (length < 1e-9)
            return null;
        var ray = new RayD(origin, direction / length);

        Candidates.Clear();
        CandidateTargets.Clear();
        double reach = 0;
        foreach (var grid in GridScanner.Grids.Where(g => !Fog.Hides(g.Entity)))
            Consider(grid, GridScanner.Bounds(grid.Entity));
        if (commander != null)
            Consider(commander, CommanderBox(commander, camera));
        foreach (var trooper in Troopers.Seen)
            Consider(trooper, CommanderBox(trooper, camera));
        if (Candidates.Count == 0)
            return null;

        // What is really there: a block of one of these grids, or ground in front of them.
        double hitDistance = double.PositiveInfinity;
        int hitGrid = -1;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = origin, Direction = (Vector3)(ray.Direction * reach) };
        session.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        foreach (var hit in buffer)
        {
            hitDistance = (hit.Position - origin).Length();
            var entity = Entity.TryGetFromDataEntity(new DEntityContext(session.Scene, hit.Body));
            hitGrid = entity == null ? -1 : CandidateTargets.FindIndex(g => ReferenceEquals(g.Entity, entity));
            break;
        }
        int chosen = GridPicker.Choose(Candidates, hitDistance, hitGrid);
        return chosen < 0 ? null : CandidateTargets[chosen];

        void Consider(Selectable thing, OrientedBoundingBoxD? bounds)
        {
            if (bounds is not { } box || box.Intersects(in ray) is not { } entry)
                return;
            Candidates.Add(new PickCandidate(entry, box.Volume));
            CandidateTargets.Add(thing);
            reach = Math.Max(reach, entry + box.Size.Length());
        }
    }

    private static Vector3D? Ground(Session session, Vector3D at, Vector3 up)
    {
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = at + (Vector3D)up * 250.0, Direction = up * -600f };
        session.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Closest);
        foreach (var hit in buffer)
            return hit.Position;
        return null;
    }

    private static CameraComponent? CameraOf(Session session) =>
        session.Get<ClientPlayersSessionComponent>().LocalPlayerController?.CameraSystem.RenderCameraEntity?.TryGet<CameraComponent>();

    /// <summary>The commander: the player's character, or the ship they are flying.</summary>
    private static Entity? CommanderEntity(Session session) =>
        session.Get<ClientPlayersSessionComponent>().LocalPlayerController?.GetTopObservableEntity();

    /// <summary>Outside the surroundings of every planet.</summary>
    public static bool InSpace(Vector3D at) => _session is { } session && PlanetAt(session, at) == null;

    /// <summary>The planet whose surroundings contain the point, or null in space.</summary>
    private static PlanetTrackerSessionComponent.Planet? PlanetAt(Session session, Vector3D at) =>
        session.TryGet<PlanetTrackerSessionComponent>()?.TryGetClosestPlanet(at) is { } closest
        && closest.Distance < closest.Planet.Component.MaxAltimeterRadius
            ? closest.Planet : null;

    /// <summary>The planet's natural surface straight above or below a point. Works anywhere, loaded or not.</summary>
    private static Vector3D? TerrainAt(PlanetTrackerSessionComponent.Planet? planet, Vector3D at)
    {
        if (planet == null)
            return null;
        var local = (Vector3)WorldTransform.TransformInv(at, planet.Transform);
        return planet.Component.QuerySurfacePosition(local, out Vector3 surface)
            ? WorldTransform.Transform((Vector3D)surface, planet.Transform) : null;
    }

    /// <summary>
    /// Away from the planet's centre. In space the view keeps the "up" it had; when it starts at the
    /// commander (<paramref name="fresh"/>) it takes their gravity, or the way they are turned.
    /// </summary>
    private static Vector3 UpAt(PlanetTrackerSessionComponent.Planet? planet, Vector3D at, Entity commander, bool fresh)
    {
        if (planet != null)
        {
            Vector3D outward = at - planet.Transform.Position;
            if (outward.LengthSquared() > 1)
                return (Vector3)Vector3D.Normalize(outward);
        }
        if (!fresh)
            return Camera.Up;
        return commander.Data.TryGet<GravityEffectData>(out var g) && g.GravitySum.LengthSquared() > 0.01f
            ? Vector3.Normalize(-g.GravitySum)
            : commander.Data.GetWorldTransform().Orientation.GetUp();
    }

    private static IPlatformWindow? Window() => Singleton<VRageCore>.Instance.Engine?.Single<IPlatformWindows>().Window;

    private static float Axis(IInputDevice kb, DigitalInput plus, DigitalInput minus) =>
        (kb.GetDigitalState(plus) ? 1f : 0f) - (kb.GetDigitalState(minus) ? 1f : 0f);

    private static bool Pressed(bool down, ref bool was)
    {
        bool pressed = down && !was;
        was = down;
        return pressed;
    }
}
