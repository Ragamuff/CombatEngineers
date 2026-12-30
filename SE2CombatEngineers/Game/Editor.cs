using Keen.VRage.Core.Game.Data;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The design editor, opened from the command view. The design only exists here: it is drawn in an empty
/// place high above the ground, on a floor of lines, and nothing is built until it is placed from the bar.
/// Input step: ReadInput and State. World step: World. After the client tick: AfterTick.
/// </summary>
internal static partial class Editor
{
    private const double Cell = 0.25;
    private const int FloorReach = 120, MostUndo = 100, MostLooseShown = 60, MostMarked = 100; // floor: cells from the middle to the edge
    private static readonly (string Text, double Width)[] Buttons =
        { ("New", 58), ("Load", 58), ("Save", 58), ("Save as", 80), ("Add to hotbar", 122), ("", 84), ("Undo", 58), ("Back", 58) };
    private static readonly double[] ButtonWidths = Buttons.Select(b => b.Width).ToArray();
    private const int ButtonNew = 0, ButtonLoad = 1, ButtonSave = 2, ButtonSaveAs = 3, ButtonHotbar = 4, ButtonKind = 5, ButtonUndo = 6, ButtonBack = 7;

    private static readonly object Gate = new(); // guards everything below, unless noted

    private static bool _open;
    private static EditorSheet? _sheet;
    private static readonly List<EditorSheet> Before = new();
    private static string? _note;
    private static double _noteUntil;
    private static bool _busy;

    // The bar: blocks, or designs while loading.
    private static bool _loading;
    private static readonly BarSlide _slide = new();
    private static (double X, double Y) _pointer;
    private static int _tab, _page, _loadTab;
    private static BlockChoice? _chosen;
    private static readonly Dictionary<string, int> SizeOf = new(); // per kind of block, the size last used
    private static Quaternion _turn = Quaternion.Identity;
    private static int _step; // cells a block moves by: 0 lines up with other blocks
    private static bool _lamp; // stays as it was when the editor is opened again

    private const string LampDefault = "Keyboard::N";
    private static readonly DigitalInput LampKey = PluginKeys.Get("editor-lamp", LampDefault);

    // What the player did since the last world step.
    private static Vector3 _move;
    private static float _zoom, _dragYaw, _dragPitch;
    private static bool _fast, _click, _remove, _copy, _overUi = true;
    private static Vector2 _mouse;
    private static Vector2I _window;
    private static (Vector2 From, Vector2 To, bool Add)? _framed; // a selection frame that was finished
    private static (Vector2 At, double X, double Y)? _pressed;    // where the left button went down to select, in pixels and in the overlay
    private static Box? _frame;                                   // the frame being drawn, in the overlay
    private static bool _add, _stroke, _painted;                  // Shift; left button held over the design; something painted since it went down
    private static (Vector3 Axis, int Steps)? _rotate; // axis as seen on screen: right, up, towards the viewer

    // Worked out from the sheet.
    private static Classification? _category;
    private static float _mass;
    private static IReadOnlyList<BlockTally> _blocks = Array.Empty<BlockTally>();
    private static Links _links;
    private static string? _digs; // how deep, for a mining or pumping station
    private const int WorkshopTab = 3;
    private static Thrust? _thrust; // under Gate
    private static (Vector3D At, Vector3D Out, double Width)[] _liquidMarks = Array.Empty<(Vector3D, Vector3D, double)>(); // under Gate
    private const int MostMarks = 1000;
    private static EditorSheet? _countedOf; // what these were worked out from
    private static IReadOnlyList<int> _loose = Array.Empty<int>();
    private static EditorSheet? _looseOf;
    private static RuleSettings? _rules;

    // Input step only.
    private static readonly Dictionary<DigitalInput, bool> Was = new();
    private static Vector2 _lastMouse;
    private static readonly (DigitalInput Key, char Char)[] Letters = Typeable();

    // World step only.
    private static WorldTransform? _site;
    private static Vector3D _target;
    private static float _yaw, _pitch, _distance;
    private static EditorSheet? _drawn;
    private static (BlockChoice Choice, int Size, Quaternion Turn)? _handOf;
    private static EditPart? _hand; // what is about to be placed, turned, standing around cell 0
    private static BoundingBoxI _handBox;
    private static EntityBundle? _handBundle;
    private static (EditPart Clip, Quaternion Turn)? _groupOf;
    private static (Vector3I By, Guid Grid, IReadOnlyList<Piece> Pieces, EditPart Hand, bool Fits)? _handFits;
    private static Guid _over; // the grid under the mouse, empty for the main one
    private static (Guid Id, Place At, int[] Index, Piece[] Pieces)[] _grids = Array.Empty<(Guid, Place, int[], Piece[])>();
    private static (IReadOnlyList<Piece> Pieces, IReadOnlyList<EditGrid> Attached)? _gridsOf;

    private static readonly Ghost Model = new(solid: true, loadGround: false), Hand = new(solid: false, loadGround: false);

    public static bool Typing { get { lock (Gate) return _ask?.Name != null; } }

    public static bool IsOpen => Hooks.Edit.On && Volatile.Read(ref _open);

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Continues with what was on the table last time, or with a given design.</summary>
    public static void Open(Design? design)
    {
        lock (Gate)
        {
            _open = true;
            _menu = -1;
            _loading = _busy = _click = _remove = _copy = false;
            _chosen = null;
            _rotate = null;
            _note = null;
            _overUi = true;
            _ask = null;
            _pasting = _stroke = false;
            _pressed = null;
            _framed = null;
            _frame = null;
            _drag = null;
        }
        Was.Clear();
        if (design != null)
            Load(design);
    }

    public static void Close()
    {
        lock (Gate)
        {
            _open = _loading = _pasting = false;
            _chosen = null;
            _ask = null;
        }
        Model.Hide();
        Hand.Hide();
    }

    /// <summary>A new world: entities and definitions of the old one must not be used any more.</summary>
    public static void Forget()
    {
        Close();
        Lamp.Off();
        BlockCatalog.Forget();
        lock (Gate)
        {
            _sheet = _looseOf = _countedOf = null;
            _category = null;
            _aimed = null;
            _loose = Array.Empty<int>();
            Before.Clear();
            _clip = null;
            _picked = new();
            _edited = null;
            _palette = Array.Empty<ColorHSV>();
        }
    }

    /// <summary>Esc: one step back at a time.</summary>
    public static void Back()
    {
        lock (Gate)
        {
            if (_ask != null)
            {
                _ask = null;
                return;
            }
            if (_menu >= 0)
            {
                _menu = -1;
                return;
            }
            if (_pasting)
            {
                _pasting = false;
                return;
            }
            if (_loading)
            {
                _loading = false;
                _page = 0;
                return;
            }
            if (_chosen != null)
            {
                _chosen = null;
                return;
            }
            if (_picked.Count > 0 || _edited != null)
            {
                _picked = new();
                _edited = null;
                return;
            }
            if (_tool != Tool.Build)
            {
                TakeTool(_tool);
                return;
            }
        }
        Close();
    }

    private static void Say(string text, double seconds = 4)
    {
        lock (Gate)
        {
            _note = text;
            _noteUntil = RtsView.Now + seconds;
        }
    }

    /// <summary>Under Gate. Every change of the design goes through here.</summary>
    private static void Change(EditorSheet sheet)
    {
        if (_sheet != null)
        {
            Before.Add(_sheet);
            if (Before.Count > MostUndo)
                Before.RemoveAt(0);
        }
        _sheet = sheet;
    }

    // ------------------------------------------------------------------ the bar

    private readonly record struct Choice(BarItem Item, object What);

    /// <summary>Under Gate.</summary>
    private static (List<string> Tabs, int Tab, List<Choice> Shown, int Page, int Pages, BarLayout Layout)? Bar()
    {
        var (width, height) = Overlay.Size;
        if (width < 100 || height < 100 || Sessions.Client is null)
            return null;
        List<string> tabs;
        List<Choice> items;
        int tab;
        if (_loading)
        {
            tabs = new() { "Saved designs", "Game blueprints", "Vanilla", "Workshop" };
            tab = _loadTab = Math.Clamp(_loadTab, 0, tabs.Count - 1);
            var designs = tab == 0 ? Designs.Saved : tab == 1 ? Designs.Others : tab == WorkshopTab ? Designs.Subscribed : Designs.OfSide.Where(d => !d.Own);
            items = designs.Select(d => new Choice(new BarItem(d.Name, d.Category.Title, d.Icon), d)).ToList();
        }
        else
        {
            if (BlockCatalog.Known is not { Count: > 0 } blocks)
                return null;
            tabs = blocks.Select(b => b.Tab).ToList();
            tab = _tab = Math.Clamp(_tab, 0, tabs.Count - 1);
            items = blocks[tab].Blocks.Select(b =>
            {
                int size = SizeIndex(b);
                string metres = FormattableString.Invariant($"{b.Sizes[size].Cube.DisplaySize:0.##} m");
                return new Choice(new BarItem(b.Name, b.Sizes.Count > 1 ? $"{metres}  ({size + 1} of {b.Sizes.Count})" : metres, b.Icon), b);
            }).ToList();
        }
        int perPage = BarLayout.PageSize(width), pages = BarLayout.Pages(items.Count, perPage);
        _page = Math.Clamp(_page, 0, pages - 1);
        var shown = items.Skip(_page * perPage).Take(perPage).ToList();
        return (tabs, tab, shown, _page, pages, BarLayout.Of(width, height, tabs.Count, shown.Count, pages, _slide.Out));
    }

    /// <summary>The design under the mouse with its whole name and category, while loading.</summary>
    private static BarTip? Hovered(BarLayout layout, List<Choice> shown)
    {
        if (_ask != null || _drag != null || BarLayout.At(layout.Tiles, _pointer.X, _pointer.Y) is not (>= 0 and var tile))
            return null;
        if (shown[tile].What is not Design design)
            return new BarTip(tile, shown[tile].Item.Name, shown[tile].Item.Title, BlockCopies.All.FirstOrDefault(b => b.Name == shown[tile].Item.Name) is { } ours ? BlockCopies.DescriptionOf(ours) : null);
        return design.Blocks.Count == 0 ? new BarTip(tile, design.Name, "Not read yet: click it to open it", (string?)null) : BlueprintBar.TipOf(design, tile, null);
    }

    /// <summary>Under Gate.</summary>
    private static int SizeIndex(BlockChoice block) => Math.Clamp(SizeOf.GetValueOrDefault(block.Name, block.Sizes.Count - 1), 0, block.Sizes.Count - 1);

    private static void Choose(object what)
    {
        if (what is Design design)
        {
            Load(design);
            return;
        }
        lock (Gate)
        {
            if (_tool != Tool.Build)
                TakeTool(_tool, keepPage: true); // building again
            _pasting = false;
            _chosen = ReferenceEquals(_chosen, what) ? null : (BlockChoice)what;
        }
    }

    private static void OpenTab(int tab)
    {
        lock (Gate)
        {
            if (_loading)
            {
                _loadTab = tab;
                if (tab == WorkshopTab)
                    Designs.Reread(); // something may have been subscribed to meanwhile
            }
            else
                _tab = tab;
            _page = 0;
        }
    }

    private static void Press(int button)
    {
        if (button == ButtonBack)
        {
            Close();
            return;
        }
        lock (Gate)
        {
            switch (button)
            {
                case ButtonSave:
                    Save();
                    break;
                case ButtonSaveAs:
                    AskSaveAs(toBar: false);
                    break;
                case ButtonHotbar:
                    ToHotbar();
                    break;
                case ButtonNew:
                    Change(EditorSheet.Empty());
                    _loading = false;
                    break;
                case ButtonLoad:
                    _loading = !_loading;
                    _pasting = false;
                    _chosen = null;
                    _page = 0;
                    break;
                case ButtonKind:
                    SwitchKind();
                    break;
                case ButtonUndo:
                    Undo();
                    break;
            }
        }
    }

    /// <summary>Under Gate.</summary>
    private static void SwitchKind()
    {
        if (_sheet is { } sheet)
            Change(sheet with { Building = !sheet.Building });
    }

    /// <summary>Under Gate.</summary>
    private static void Undo()
    {
        if (Before.Count == 0)
        {
            Say("Nothing to undo.");
            return;
        }
        var last = Before[^1];
        // Within one design, saving and naming are not taken back.
        _sheet = _sheet is { } now && ReferenceEquals(now.Frame, last.Frame) ? last with { SavedAs = now.SavedAs, SavedName = now.SavedName, Name = now.Name } : last;
        Before.RemoveAt(Before.Count - 1);
    }

    // ------------------------------------------------------------------ loading and saving

    private static void Load(Design design)
    {
        string name = design.Name;
        lock (Gate)
        {
            if (_busy)
                return;
            _busy = true;
        }
        Say($"Loading \"{name}\"...", 60);
        _ = Task.Run(async () =>
        {
            try
            {
                var bundle = await design.Load();
                if (bundle == null)
                {
                    Say($"\"{name}\" can't be loaded.");
                    return;
                }
                // A blueprint that isn't a saved design yet decides itself what it is.
                bool subscribed = design.Key.StartsWith(Designs.WorkshopKey, StringComparison.Ordinal), other = !subscribed && Designs.Others.Any(d => d.Key == design.Key);
                var sheet = EditorSheet.From(bundle, name, other || subscribed ? null : design.AsBuilding, design.Own || other ? design.Key : null);
                lock (Gate)
                {
                    // The list stays open, on its page, until Load is pressed again: one can look through designs one after another.
                    Change(sheet);
                }
                Say(sheet.Attached.Count switch { 0 => $"Loaded \"{name}\".", 1 => $"Loaded \"{name}\" with the part on its joint.", var n => $"Loaded \"{name}\" with {n} parts on joints." });
            }
            catch (Exception ex)
            {
                Say($"\"{name}\" can't be loaded.");
                Log.Write($"Editor: loading \"{name}\" failed: {ex}");
            }
            finally { lock (Gate) _busy = false; }
        });
    }

    private static async Task SaveAsync(EditorSheet sheet, string? over, int loose, bool toBar)
    {
        try
        {
            Say($"Saving \"{sheet.Name}\"...", 60);
            double under = sheet.Around() is { } around ? Math.Max(0, sheet.Ground.Y - around.Min.Y) * Cell : 0;
            if (Sessions.Client is not { } client || await Designs.SaveBundle(client, sheet.Name, sheet.ToBundle().CloneBundle(), sheet.Building, over, toBar, under) is not { } key)
            {
                Say("The design could not be saved.");
                return;
            }
            string where;
            lock (Gate)
            {
                if (_sheet != null && ReferenceEquals(_sheet.Frame, sheet.Frame))
                    _sheet = _sheet with { SavedAs = key, SavedName = sheet.Name };
                where = Designs.OnBar(key) ? $"It is on the hotbar, {WhereOnBar()}." : "Press \"Add to hotbar\" to use it in the command view.";
            }
            Say($"Saved \"{sheet.Name}\". " + (loose > 0 ? $"{loose} loose blocks may fall off. " : "") + (under > 0.01 ? FormattableString.Invariant($"{under:0.##} m of it is below the floor and goes into the ground. ") : "") + where, 6);
        }
        catch (Exception ex)
        {
            Say("Saving failed, see the log.");
            Log.Write($"Editor: saving failed: {ex}");
        }
        finally { lock (Gate) _busy = false; }
    }

    // ------------------------------------------------------------------ input step

    /// <param name="at">The mouse in window pixels, <paramref name="ui"/> in the overlay's own units.</param>
    public static void ReadInput(IInputDevice kb, IInputDevice mouse, Vector2 at, (double X, double Y) ui, Vector2I window, bool focused, DigitalInput kindKey, DigitalInput undoKey)
    {
        bool rightClick = Pressed(mouse, MouseInputs.Right), rightDown = mouse.GetDigitalState(MouseInputs.Right);
        // A right click without dragging puts away what is held, as in the command view. Dragging looks around.
        if (rightClick)
            _rightFrom = at;
        else if (!rightDown && _rightFrom is { } from)
        {
            _rightFrom = null;
            if (focused && (at - from).Length() < 6)
                lock (Gate)
                    if (_ask == null && (_chosen != null || _pasting))
                    {
                        _chosen = null;
                        _pasting = false;
                    }
        }
        bool leftClick = Pressed(mouse, MouseInputs.Left), held = focused && mouse.GetDigitalState(MouseInputs.Left), shift = kb.GetDigitalState(KeyboardInputs.Shift);
        Vector2 moved = at - _lastMouse;
        _lastMouse = at;

        int button = -1, tab = -1, tile = -1, arrow = 0;
        bool overUi, overSide, overTarget, overHandle = false, asking;
        Choice? pointed = null;
        lock (Gate)
        {
            _pointer = ui;
            asking = _ask != null;
            overTarget = TargetAt(Target()).Covers(ui.X, ui.Y);
            overSide = SideAt(Side()).Covers(ui.X, ui.Y);
            var top = EditorLayout.Of(Overlay.Size.Width, ButtonWidths);
            var bar = Bar();
            button = BarLayout.At(top.Buttons, ui.X, ui.Y);
            overUi = asking || overSide || _drag != null || top.Panel.Contains(ui.X, ui.Y) || overTarget || bar is { } b && b.Layout.Covers(ui.X, ui.Y);
            if (bar is { } shown && !overTarget)
            {
                overHandle = shown.Layout.Handle.Contains(ui.X, ui.Y);
                tab = BarLayout.At(shown.Layout.Tabs, ui.X, ui.Y);
                tile = BarLayout.At(shown.Layout.Tiles, ui.X, ui.Y);
                arrow = shown.Layout.ArrowAt(ui.X, ui.Y);
                if (tile >= 0)
                    pointed = shown.Shown[tile];
            }
            _overUi = overUi;
            _mouse = at;
            _window = window;
            _move = Vector3.Zero;
            if (!held)
                _stroke = false;
            _add = shift;
            DragSide(ui.X, held);
            // A selection is finished where the button is let go: a frame, or a click if the mouse hardly moved.
            _frame = null;
            if (_pressed is { } from)
            {
                bool frame = Math.Abs(ui.X - from.X) + Math.Abs(ui.Y - from.Y) > 8;
                if (held && frame)
                    _frame = new Box(Math.Min(ui.X, from.X), Math.Min(ui.Y, from.Y), Math.Abs(ui.X - from.X), Math.Abs(ui.Y - from.Y));
                if (!held)
                {
                    if (frame)
                        _framed = (from.At, at, shift);
                    else
                        _click = true;
                    _pressed = null;
                }
            }
        }
        if (!focused)
            return;

        float wheel = mouse.GetAnalogState(MouseInputs.VerticalWheel);
        bool dragging = mouse.GetDigitalState(MouseInputs.Middle) || mouse.GetDigitalState(MouseInputs.Right);
        if (asking)
        {
            lock (Gate)
            {
                if (_ask is { } ask)
                {
                    if (leftClick && ask.Name is { } field && AskAt(ask).Field.Contains(ui.X, ui.Y))
                        _ask = ask with { Name = field.Clicked(ui.X, Overlay.FieldEdges) };
                    else if (leftClick)
                        Answer(BarLayout.At(AskAt(ask).Buttons, ui.X, ui.Y));
                    else if (Pressed(kb, KeyboardInputs.Enter))
                        Answer(0);
                    else if (ask.Name is { } name)
                        _ask = ask with { Name = TypeInto(kb, name) };
                }
            }
            return;
        }
        if (rightClick && pointed is { What: Design { Own: true } own })
        {
            lock (Gate) AskRemove(own); // only saved designs: the game's blueprints and the defaults stay
            return;
        }
        if (leftClick && overTarget)
        {
            lock (Gate) PressTarget(ui.X, ui.Y);
            return;
        }
        if (leftClick)
            lock (Gate) _menu = -1;
        if (leftClick && overSide)
        {
            lock (Gate) PressSide(ui.X, ui.Y, shift);
        }
        else if (leftClick && overUi)
        {
            if (overHandle)
                lock (Gate) _slide.Switch();
            else if (button >= 0)
                Press(button);
            else if (tab >= 0)
                OpenTab(tab);
            else if (arrow != 0)
                lock (Gate) _page += arrow; // likewise kept in range
            else if (pointed is { } p)
                Choose(p.What);
        }
        lock (Gate)
        {
            if (wheel != 0 && overSide)
                _settingsPage += wheel > 0 ? -1 : 1; // likewise
            else if (wheel != 0 && overUi)
                _page += wheel > 0 ? -1 : 1; // Bar keeps it in range
            else
                _zoom += wheel;
            if (dragging)
            {
                _dragYaw += moved.X * 0.006f;
                _dragPitch += moved.Y * 0.006f;
            }
            if (leftClick && !overUi)
            {
                _stroke = true;
                _painted = false;
                if (_tool == Tool.Select && !_pasting)
                    _pressed = (at, ui.X, ui.Y);
                else
                    _click = true;
            }
        }
        Keys(kb, kindKey, undoKey);
    }

    private static void Keys(IInputDevice kb, DigitalInput kindKey, DigitalInput undoKey)
    {
        bool shift = kb.GetDigitalState(KeyboardInputs.Shift);
        bool tab = Pressed(kb, KeyboardInputs.Tab);
        lock (Gate)
        {
            _move = new Vector3(Axis(KeyboardInputs.D, KeyboardInputs.A), Axis(KeyboardInputs.Space, KeyboardInputs.Control), Axis(KeyboardInputs.W, KeyboardInputs.S));
            _fast = shift;
            bool x = Pressed(kb, KeyboardInputs.X), delete = Pressed(kb, KeyboardInputs.Delete), c = Pressed(kb, KeyboardInputs.C), v = Pressed(kb, KeyboardInputs.V);
            if (_tool == Tool.Select)
            {
                // Also with Ctrl, as everywhere else.
                if (c || x)
                    Copy(cut: x);
                else if (delete)
                    Delete();
                else if (v)
                    Paste();
                v = false;
            }
            else
                _remove |= x | delete;
            _copy |= Pressed(kb, KeyboardInputs.F);
            if (Pressed(kb, KeyboardInputs.G))
            {
                _step = _step == 0 ? PasteMove.Coarse : _step == PasteMove.Coarse ? PasteMove.Fine : 0;
                Say(_step == 0 ? "Lining up with other blocks." : FormattableString.Invariant($"Steps of {_step * Cell:0.##} m."), 2);
            }
            if (v && _chosen is { } block)
                SizeOf[block.Name] = (SizeIndex(block) + (shift ? block.Sizes.Count - 1 : 1)) % block.Sizes.Count;
            if (Pressed(kb, LampKey))
            {
                _lamp = !_lamp;
                Say(_lamp ? "Lamp at the camera on." : "Lamp off.", 2);
            }
            if (Pressed(kb, kindKey))
                SwitchKind();
            if (Pressed(kb, undoKey))
                Undo();
            // The same keys as in Stormworks: J L turn, I K tip, U O roll.
            Turn(KeyboardInputs.L, new Vector3(0, 1, 0), 1);
            Turn(KeyboardInputs.J, new Vector3(0, 1, 0), -1);
            Turn(KeyboardInputs.I, new Vector3(1, 0, 0), -1);
            Turn(KeyboardInputs.K, new Vector3(1, 0, 0), 1);
            Turn(KeyboardInputs.U, new Vector3(0, 0, 1), 1);
            Turn(KeyboardInputs.O, new Vector3(0, 0, 1), -1);
        }
        int number = -1;
        for (int i = 0; i < RtsView.Numbers.Length; i++)
            if (Pressed(kb, RtsView.Numbers[i]))
                number = i;
        if (number < 0 && !tab)
            return;
        object? chosen = null;
        int next = -1;
        lock (Gate)
            if (Bar() is { } bar)
            {
                if (number >= 0 && number < bar.Shown.Count)
                    chosen = bar.Shown[number].What;
                next = (bar.Tab + (shift ? bar.Tabs.Count - 1 : 1)) % bar.Tabs.Count;
            }
        if (chosen != null)
            Choose(chosen);
        else if (tab && next >= 0)
            OpenTab(next);

        float Axis(DigitalInput plus, DigitalInput minus) => (kb.GetDigitalState(plus) ? 1f : 0f) - (kb.GetDigitalState(minus) ? 1f : 0f);

        void Turn(DigitalInput key, Vector3 axis, int steps)
        {
            if (Pressed(kb, key))
                _rotate = (axis, steps);
        }
    }

    /// <summary>The line with what was typed just now. The keys are read directly, so accents are not available.</summary>
    public static TextLine TypeInto(IInputDevice kb, TextLine line)
    {
        bool shift = kb.GetDigitalState(KeyboardInputs.Shift);
        foreach (var (key, letter) in Letters)
            if (Pressed(kb, key))
                line = line.Typed(shift ? char.ToUpperInvariant(letter) : letter);
        if (Again(KeyboardInputs.Back)) line = line.Back();
        if (Again(KeyboardInputs.Delete)) line = line.Delete();
        if (Again(KeyboardInputs.Left)) line = line.Moved(-1);
        if (Again(KeyboardInputs.Right)) line = line.Moved(1);
        if (Pressed(kb, KeyboardInputs.Home)) line = line.Moved(-TextLine.Most);
        if (Pressed(kb, KeyboardInputs.End)) line = line.Moved(TextLine.Most);
        return line;

        // Held down it goes on by itself after a moment.
        bool Again(DigitalInput key)
        {
            double now = RtsView.Now;
            if (Pressed(kb, key))
            {
                _repeat = (key, now + 0.4);
                return true;
            }
            if (_repeat is not { } held || !held.Key.Equals(key) || !kb.GetDigitalState(key) || now < held.At)
                return false;
            _repeat = (key, now + 0.05);
            return true;
        }
    }

    private static (DigitalInput Key, double At)? _repeat;

    private static (DigitalInput, char)[] Typeable()
    {
        var keys = new List<(DigitalInput, char)> { (KeyboardInputs.Space, ' ') };
        for (char c = 'A'; c <= 'Z'; c++)
            if (KeyboardInputs.TryGetInputFromName($"Keyboard::{c}") is InputId id)
                keys.Add((new DigitalInput(id), char.ToLowerInvariant(c)));
        for (char c = '0'; c <= '9'; c++)
            if (KeyboardInputs.TryGetInputFromName($"Keyboard::D{c}") is InputId id)
                keys.Add((new DigitalInput(id), c));
        return keys.ToArray();
    }

    private static Vector2? _rightFrom; // input step: where the right button went down

    private static bool Pressed(IInputDevice device, DigitalInput key)
    {
        bool down = device.GetDigitalState(key), was = Was.TryGetValue(key, out bool w) ? w : true; // held since before: not a press
        Was[key] = down;
        return down && !was;
    }

    // ------------------------------------------------------------------ what the overlay shows (input step)

    public static (IReadOnlyList<KeyHint> Hints, SelectionPanel? Panel, BarState? Bar, EditorView View) State(double now)
    {
        lock (Gate)
        {
            double side = Rolled(now), slide = _slide.Update(now);
            string? note = now < _noteUntil ? _note : null;
            BarState? shown = null;
            if (Bar() is { } bar)
                shown = new BarState(bar.Tabs, bar.Tab, bar.Shown.Select(s => s.Item).ToArray(),
                    _chosen == null ? -1 : bar.Shown.FindIndex(s => ReferenceEquals(s.What, _chosen)), bar.Page, bar.Pages,
                    note, _loading ? bar.Shown.Count == 0 ? _loadTab == WorkshopTab ? "No subscribed blueprints here yet. Subscribe to some in the workshop, Steam may take a moment to download them" : "Nothing here yet" : _loadTab == 0 ? "Click a design to edit it, right click to take it off the hotbar or delete it" : "Click a design to edit it" : "Pick a block, then click where it should go", Hovered(bar.Layout, bar.Shown)) { Out = slide, Open = _slide.Open };
            SelectionPanel? panel = null;
            if (_sheet is { } sheet && _category is { } category)
            {
                string weight = FormattableString.Invariant($"{(sheet.Building ? "Building (stationary)" : "Unit (moving)")}, {sheet.Pieces.Count} blocks, {_mass / 1000:0.#} t");
                int loose = _loose.Count;
                var aimed = Aimed();
                var aimedOrNot = aimed ?? category;
                string title = aimed == null ? category.Title : aimed.Complete ? $"{aimed.Title}: complete" : aimed.Title;
                // Aimed at something that stands still, it has to be switched to a building too, and the other way round.
                string? kind = _aim == null || GridRules.IsUnit(_aim) != sheet.Building ? null : sheet.Building ? "Switch it from Building to Unit at the top" : "Switch it from Unit to Building at the top";
                panel = new SelectionPanel(sheet.Name, title, _aim == null ? weight : $"Target: {Aim()}. {weight}", (aimed ?? category).Complete && kind == null, null, (aimed ?? category).Reasons,
                    kind != null ? kind : loose == 0 ? null : loose == 1 ? "1 loose block (red): not attached to the rest" : $"{loose} loose blocks (red): not attached to the rest", Stats: _digs != null ? new[] { _digs } : aimedOrNot.IsBuilding && GridRules.ByHand(aimedOrNot) ? new[] { OreMap.Reach(new[] { DrillHead.ByHand(Vector3D.Zero, _rules ?? RtsView.Rules) }, 0, 0) } : null);
            }
            string Aim() => _aimWeight != null && !GridRules.IsCentre(_aim!) ? $"{_aimWeight} {_aim!.ToLowerInvariant()}" : _aim!.ToLowerInvariant();
            var top = new EditorTop(_sheet?.Name ?? EditorSheet.NoName,
                Buttons.Select((b, i) => new EditorButton(i == ButtonKind ? _sheet?.Building == false ? "Unit" : "Building" : i == ButtonHotbar && OnHotbar ? "On hotbar" : b.Text,
                    i == ButtonLoad && _loading || i == ButtonHotbar && OnHotbar)).ToArray(), ButtonWidths, Target());
            var hints = Typing ? TypingHints : _pasting ? PasteHints : _tool switch { Tool.Select => SelectHints, Tool.Paint => PaintHints, Tool.Edit => EditHints, Tool.Mirror => MirrorHints, _ => HintList };
            var lines = Side();
            return (hints, panel, shown, new EditorView(top, new SideState(SideAt(lines), lines.Select(l => l.Row).ToArray(), side, _sideOpen),
                _ask is { } ask ? new AskState(AskAt(ask), ask.Text, ask.Name, ask.Buttons.Select(b => b.Label).ToArray()) : null, _frame));
        }
    }

    private static readonly KeyHint LampHint = new(PluginKeys.Label("editor-lamp", LampDefault), "lamp at the camera on / off");
    private static readonly KeyHint[] TypingHints = { new("Type", "the name"), new("Left / Right, click", "go to a place in it"), new("Enter", "done") };

    private static readonly KeyHint[] MoveHints =
    {
        new("W A S D, Space / Ctrl", "move around (Shift: faster)"),
        new("Right mouse", "click: put the block away, drag: look around"),
        new("Mouse wheel", "zoom"),
        LampHint,
    };

    private static readonly KeyHint[] SelectHints = new KeyHint[]
    {
        new("Left click", "select a block"),
        new("Left mouse", "drag a frame around several"),
        new("Shift", "add to the selection"),
        new("C / X / V", "copy / cut / paste"),
        new("Delete", "remove the selected blocks"),
    }.Concat(MoveHints).ToArray();

    private static readonly KeyHint[] PasteHints = new KeyHint[]
    {
        new("Click an arrow", "move it that way"),
        new("Left click elsewhere", "put it there"),
        new("J L, I K, U O", "turn, tip and roll it"),
        new("G", "arrows move it 2.5 m / 0.25 m at a time"),
        new("Esc", "stop pasting"),
    }.Concat(MoveHints).ToArray();

    private static readonly KeyHint[] PaintHints = new KeyHint[]
    {
        new("Left click", "paint a block"),
        new("Left mouse", "drag to paint several"),
        new("F", "take the colour under the mouse"),
    }.Concat(MoveHints).ToArray();

    private static readonly KeyHint[] EditHints = new KeyHint[]
    {
        new("Left click", "show the settings of a block"),
        new("- and +", "small steps (Shift: bigger)"),
    }.Concat(MoveHints).ToArray();

    private static readonly KeyHint[] MirrorHints = new KeyHint[]
    {
        new("Left click", "put the planes through the middle of a block"),
        new("- and +", "move a plane"),
        new("1 - 9 / Tab", "pick a block: it is put on both sides"),
    }.Concat(MoveHints).ToArray();

    private static readonly KeyHint[] HintList =
    {
        new("Arrow on the left", "tools: select, paint, edit, mirror"),
        new("Below the floor", "underground"),
        new("1 - 9 / Tab", "pick a block / next category"),
        new("Left click", "put it there"),
        new("J L, I K, U O", "turn, tip and roll it"),
        new("V", "next size (Shift: smaller)"),
        new("G", "line up with blocks / 2.5 m / 0.25 m steps"),
        new("X / Delete", "remove the block under the mouse"),
        new("F", "take the same block as under the mouse"),
        new("W A S D, Space / Ctrl", "move around (Shift: faster)"),
        new("Right mouse", "click: put the block away, drag: look around"),
        new("Mouse wheel", "zoom, or next page over the bar"),
        LampHint,
    };

    // ------------------------------------------------------------------ world step

    /// <summary>Client scene. <paramref name="findSite"/> gives a well lit empty place for the design to float in.</summary>
    public static void World(UI3DSessionComponent ui, Session session, CameraComponent camera, float dt, RuleSettings rules, Func<WorldTransform> findSite)
    {
        BlockCatalog.Get(session);
        ReadPalette();
        EditorSheet sheet;
        Vector3 move;
        float zoom, dragYaw, dragPitch;
        bool fast, click, remove, copy, overUi;
        int steps;
        Vector2 mouse;
        Vector2I window;
        (Vector3 Axis, int Steps)? rotate;
        BlockChoice? chosen;
        int size;
        Tool tool;
        bool add, stroke, busy;
        HashSet<Guid> picked;
        Guid? edited;
        (Vector2 From, Vector2 To, bool Add)? framed;
        EditPart? pasting;
        Mirror mirror;
        lock (Gate)
        {
            sheet = _sheet ??= EditorSheet.Empty();
            (move, zoom, dragYaw, dragPitch, fast, click, remove, copy) = (_move, _zoom, _dragYaw, _dragPitch, _fast, _click, _remove, _copy);
            (overUi, steps, mouse, window, rotate, chosen) = (_overUi, _step, _mouse, _window, _rotate, _chosen);
            size = chosen == null ? 0 : SizeIndex(chosen);
            _zoom = _dragYaw = _dragPitch = 0;
            _click = _remove = _copy = false;
            _rotate = null;
            (tool, add, stroke, busy, picked, edited, framed) = (_tool, _add, _stroke, _busy, _picked, _edited, _framed);
            pasting = _pasting ? _clip : null;
            // The planes belong to the design they were set in, also when another one was opened from outside.
            if (!ReferenceEquals(_mirrorOf, sheet.Frame))
                (_mirror, _mirrorOf) = (default, sheet.Frame);
            mirror = _mirror;
            _framed = null;
        }

        if (_site is not { } site)
        {
            _site = site = findSite();
            _drawn = null;
        }
        Redraw(sheet, site, rules);

        if (_gridsOf is not { } known || !ReferenceEquals(known.Pieces, sheet.Pieces) || !ReferenceEquals(known.Attached, sheet.Attached))
        {
            _gridsOf = (sheet.Pieces, sheet.Attached);
            _grids = ByGrid(sheet);
        }

        // Camera: around a point of the design, in its own directions.
        _yaw -= dragYaw;
        _pitch = Math.Clamp(_pitch - dragPitch, -1.5f, 1.5f);
        _distance = Math.Clamp(_distance * MathF.Pow(0.87f, zoom), 1.5f, 400f);
        var level = new Vector3(-MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        var right = new Vector3(-level.Z, 0, level.X);
        _target += (Vector3D)((right * move.X + new Vector3(0, move.Y, 0) + level * move.Z) * ((2f + _distance * 0.7f) * (fast ? 3f : 1f) * dt));
        Vector3 look = level * MathF.Cos(_pitch) + new Vector3(0, MathF.Sin(_pitch), 0);
        Vector3 up = new Vector3(0, MathF.Cos(_pitch), 0) - level * MathF.Sin(_pitch);
        Vector3D eye = _target - (Vector3D)(look * _distance);
        Vector3D position = WorldTransform.Transform(eye, site);
        var stands = new WorldTransform(position, site.Orientation * Quaternion.CreateFromForwardUp(look, up));
        camera.SetTransformOverride(stands);
        bool lamp;
        lock (Gate) lamp = _lamp;
        Lamp.Update(session, lamp && !busy, stands); // not on a picture of the design

        if (rotate is { } r && (chosen != null || pasting != null))
        {
            // As seen on screen, about the nearest side of the grid under the mouse.
            Vector3 axis = Nearest((Vector3)sheet.PlaceOf(_over).Inverse.Direction((Vector3D)(r.Axis.X != 0 ? right : r.Axis.Y != 0 ? new Vector3(0, 1, 0) : level)));
            var quarter = Quaternion.CreateFromAxisAngle(axis, r.Steps * MathF.PI / 2);
            lock (Gate)
            {
                if (pasting != null)
                    _pasteTurn = Quaternion.Normalize(quarter * _pasteTurn);
                else
                    _turn = Quaternion.Normalize(quarter * _turn);
            }
        }

        DrawFloor(ui, site, ui.CameraTransform);
        if (busy)
        {
            Hand.Hide(); // a picture may be taken right now
            return;
        }
        int[] loose;
        lock (Gate) loose = ReferenceEquals(_looseOf, sheet) ? _loose.Take(MostLooseShown).ToArray() : Array.Empty<int>();
        foreach (int i in loose)
            Outline(sheet.Pieces[i].Bounds, new ColorSRGB(1f, 0.35f, 0.3f, 1f), 2f, sheet.PlaceOf(EditorSheet.GridOf(sheet.Pieces[i])));
        Marks();
        LiquidMarks();
        DrawPlanes(ui, site, sheet, mirror);

        // The camera only moves with the next picture. What the mouse points at is seen from where it still is.
        Vector3D stillAt = camera.Entity.Data.GetWorldTransform().Position;
        Vector3D seen = WorldTransform.TransformInv(stillAt, site) - Local(Vector3I.Zero, sheet.Ground); // from the main grid, metres
        if (framed is { } f && window.X > 0 && window.Y > 0)
        {
            var corners = new[] { Towards(f.From), Towards(new Vector2(f.To.X, f.From.Y)), Towards(f.To), Towards(new Vector2(f.From.X, f.To.Y)) };
            if (corners.All(c => c != null))
                Pick(_grids.SelectMany(g =>
                {
                    Place into = g.At.Inverse;
                    return EditorBoard.InFrame(g.Pieces, Cells(into.Point(seen)), corners.Select(c => into.Direction(c!.Value)).ToArray()).Select(i => EditorSheet.IdOf(g.Pieces[i]));
                }).ToArray(), f.Add);
        }

        if (overUi || window.X <= 0 || window.Y <= 0)
        {
            Hand.Hide();
            return;
        }
        if (Towards(mouse) is not { } ray)
            return;

        // Every grid is looked at in its own cells, so building on a turned hinge is like building on the main grid.
        BoardHit? hit = null;
        Piece? under = null;
        var over = (Id: Guid.Empty, At: Place.Same, Pieces: Array.Empty<Piece>());
        foreach (var g in _grids)
        {
            if (g.Id == Guid.Empty && hit == null)
                over = (g.Id, g.At, g.Pieces);
            Place into = g.At.Inverse;
            if (EditorBoard.Ray(g.Pieces, Cells(into.Point(seen)), into.Direction(ray)) is { } found && found.Distance < (hit?.Distance ?? double.PositiveInfinity))
            {
                hit = found;
                under = g.Pieces[found.Index];
                over = (g.Id, g.At, g.Pieces);
            }
        }
        var ground = new Vector3D(sheet.Ground.X, sheet.Ground.Y, sheet.Ground.Z);
        Underground();
        if ((chosen != null || pasting != null) && EditorBoard.Floor(Cells(seen) - ground, ray, FloorReach) is { } floor && floor.Distance < (hit?.Distance ?? double.PositiveInfinity))
        {
            hit = floor with { Cell = floor.Cell + sheet.Ground };
            under = null;
            over = (Guid.Empty, Place.Same, _grids.Length > 0 && _grids[0].Id == Guid.Empty ? _grids[0].Pieces : Array.Empty<Piece>());
        }
        if (hit != null)
            _over = over.Id;

        if (pasting != null)
        {
            Quaternion turned;
            lock (Gate) turned = _pasteTurn;
            if (_groupOf is not { } of || !ReferenceEquals(of.Clip, pasting) || of.Turn != turned)
            {
                Hold(EditorSheet.Copies(pasting, turned, Vector3I.Zero, null));
                _groupOf = (pasting, turned);
                _handOf = null;
            }
            PasteHere(pasting, turned);
            return;
        }
        if (tool == Tool.Paint && under != null && (copy || stroke))
        {
            lock (Gate)
            {
                if (copy)
                    _paint = ColorOf(under) ?? _paint;
                else if (ReferenceEquals(_sheet, sheet))
                {
                    Paint(sheet, p => ReferenceEquals(p, under), _painted);
                    _painted |= !ReferenceEquals(_sheet, sheet);
                }
            }
            return;
        }
        if (copy && under != null)
        {
            Copy(under);
            return;
        }
        if (remove && under != null)
        {
            lock (Gate)
                if (ReferenceEquals(_sheet, sheet))
                    Remove(new HashSet<Guid> { EditorSheet.IdOf(under) });
            return;
        }
        if (chosen == null)
        {
            Hand.Hide();
            if (click && tool == Tool.Select)
                Pick(under == null ? Array.Empty<Guid>() : new[] { EditorSheet.IdOf(under) }, add, toggle: true);
            if (click && tool == Tool.Mirror && under != null)
                lock (Gate)
                    if (over.Id != Guid.Empty)
                        Say("The mirror only works on the main grid, not on what hangs on moving parts.", 3);
                    else
                        _mirror = (_mirror.On ? _mirror : _mirror.With(0, 0)).Through(under.Bounds);
            if (click && tool == Tool.Edit)
                lock (Gate)
                {
                    _edited = under == null ? null : EditorSheet.IdOf(under);
                    _settingsPage = 0;
                }
            if (under != null)
                Outline(under.Bounds, new ColorSRGB(1f, 0.75f, 0.2f, 1f), 2.5f, over.At);
            return;
        }

        Quaternion turn;
        lock (Gate) turn = _turn;
        if (_hand == null || _handOf is not { } was || !ReferenceEquals(was.Choice, chosen) || was.Size != size || was.Turn != turn)
        {
            Hold(EditorSheet.NewPart(chosen.Sizes[size].Block, chosen.Sizes[size].Cube, turn));
            _handOf = (chosen, size, turn);
            _groupOf = null;
        }
        PlaceAt(by => EditorSheet.Copies(_hand!, Quaternion.Identity, by, null), pick: false);

        // Into cells. A cell's middle is at its number times the cell size, so its corner is half a cell lower.
        static Vector3D Cells(Vector3D metres) => metres / Cell + new Vector3D(0.5);

        void Hold(EditPart part)
        {
            _hand = part;
            _handBox = EditorBoard.Around(part.Own);
            _handBundle = EditorSheet.Only(part);
        }

        // Where a pixel points, from the eye, in the directions of the design.
        Vector3D? Towards(Vector2 at)
        {
            var pixel = new Vector2(at.X * camera.Resolution.X / window.X, at.Y * camera.Resolution.Y / window.Y);
            Vector3D direction = camera.ScreenToWorldPoint(in pixel) - stillAt;
            return direction.LengthSquared() < 1e-12 ? null : (Vector3D)(Quaternion.Inverse(site.Orientation) * (Vector3)Vector3D.Normalize(direction));
        }

        void Pick(IEnumerable<Guid> ids, bool more, bool toggle = false)
        {
            lock (Gate)
            {
                var all = more ? new HashSet<Guid>(_picked) : new HashSet<Guid>();
                foreach (var id in ids)
                    if (!all.Add(id) && toggle)
                        all.Remove(id);
                _picked = all;
            }
        }

        // What is below the floor goes into the ground when the design is placed: framed in brown.
        void Underground()
        {
            if (_grids.Length == 0 || _grids[0].Id != Guid.Empty)
                return;
            var below = _grids[0].Pieces.Where(p => p.Bounds.Min.Y < sheet.Ground.Y).ToArray();
            if (below.Length == 0)
                return;
            var box = EditorBoard.Around(below);
            box = new BoundingBoxI(box.Min, new Vector3I(box.Max.X, Math.Min(box.Max.Y, sheet.Ground.Y - 1), box.Max.Z));
            Outline(box, new ColorSRGB(0.75f, 0.45f, 0.2f, 1f), 3f, Place.Same);
        }

        // The openings for blue conveyors.
        void LiquidMarks()
        {
            (Vector3D At, Vector3D Out, double Width)[] marks;
            lock (Gate) marks = _liquidMarks;
            var blue = new ColorSRGB(0.25f, 0.55f, 1f, 1f);
            Vector3D camera = ui.CameraTransform;
            foreach (var (at, outward, width) in marks)
            {
                Vector3D side = Vector3D.Normalize(Math.Abs(outward.Y) > 0.9 ? Vector3D.Cross(outward, new Vector3D(1, 0, 0)) : Vector3D.Cross(outward, new Vector3D(0, 1, 0)));
                Vector3D other = Vector3D.Cross(outward, side), centre = at + outward * 0.02;
                double half = width * 0.4;
                var corners = new[] { centre + (side + other) * half, centre + (side - other) * half, centre - (side + other) * half, centre - (side - other) * half };
                for (int i = 0; i < 4; i++)
                    ui.DrawLine((Vector3)(OnSite(new Place(corners[i], Quaternion.Identity), sheet, site).Position - camera), blue,
                        (Vector3)(OnSite(new Place(corners[(i + 1) % 4], Quaternion.Identity), sheet, site).Position - camera), blue, 4f, UI3DSessionComponent.DepthBehavior.InFront);
            }
        }

        // The selected blocks, or the one whose settings are open.
        void Marks()
        {
            if (picked.Count == 0 && edited == null)
                return;
            var blue = new ColorSRGB(0.35f, 0.8f, 1f, 1f);
            var marked = sheet.Pieces.Where(p => picked.Contains(EditorSheet.IdOf(p)) || EditorSheet.IdOf(p) == edited).ToArray();
            if (marked.Length is > 0 and <= MostMarked)
                foreach (var p in marked)
                    Outline(p.Bounds, blue, 2f, sheet.PlaceOf(EditorSheet.GridOf(p)));
            if (marked.Length > 1)
                foreach (var g in marked.GroupBy(EditorSheet.GridOf))
                    Outline(EditorBoard.Around(g.ToArray()), blue, 2.5f, sheet.PlaceOf(g.Key));
        }

        // What was copied stays where it was, turned about its own middle; arrows around it move it, a click elsewhere puts it there.
        void PasteHere(EditPart clip, Quaternion turned)
        {
            Vector3I shift;
            Guid from;
            lock (Gate) (shift, from) = (_pasteBy, _clipGrid);
            var into = _grids.FirstOrDefault(g => g.Id == from);
            if (into.Pieces == null)
                into = _grids.FirstOrDefault(g => g.Id == Guid.Empty);
            if (into.Pieces == null)
                into = (Guid.Empty, Place.Same, Array.Empty<int>(), Array.Empty<Piece>());
            Vector3I by = PasteMove.Keep(EditorBoard.Around(clip.Own), _handBox) + shift;
            var box = Piece.Shift(_handBox, by);
            if (_handFits is not { } last || last.By != by || last.Grid != into.Id || !ReferenceEquals(last.Pieces, sheet.Pieces) || !ReferenceEquals(last.Hand, _hand))
                _handFits = last = (by, into.Id, sheet.Pieces, _hand!, EditorBoard.Fits(into.Pieces, _hand!.Own.Select(p => p.Moved(by)).ToArray(), box));
            Hand.Show(_handBundle!, ToWorld(into.At * new Place(new Vector3D(by.X, by.Y, by.Z) * Cell, Quaternion.Identity)));
            Outline(box, last.Fits ? new ColorSRGB(0.4f, 0.95f, 0.45f, 1f) : new ColorSRGB(1f, 0.35f, 0.3f, 1f), 2.5f, into.At);
            if (into.Id == Guid.Empty)
                Images(by);

            // The arrow nearest the mouse is the one a click takes.
            var arrows = PasteMove.Arrows(box, Cell);
            int pointed = -1;
            double nearest = double.PositiveInfinity;
            for (int i = 0; i < arrows.Length; i++)
            {
                Vector3D a = into.At.Point(arrows[i].From), b = into.At.Point(arrows[i].To);
                double away = PasteMove.RayToSegment(seen, ray, a, b);
                if (away < Math.Max(0.12, 0.025 * (a - seen).Length()) && away < nearest)
                    (pointed, nearest) = (i, away);
            }
            Vector3D camera = ui.CameraTransform;
            for (int i = 0; i < arrows.Length; i++)
            {
                var (dir, start, end) = arrows[i];
                var color = i == pointed ? new ColorSRGB(1f, 1f, 1f, 1f) : dir.Y != 0 ? new ColorSRGB(0.35f, 0.8f, 1f, 1f) : new ColorSRGB(1f, 0.75f, 0.2f, 1f);
                float thick = i == pointed ? 4f : 2.5f;
                Vector3D along = end - start, side = Vector3D.Normalize(Math.Abs(dir.Y) > 0 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0)) * along.Length() * 0.3;
                Arrow(start, end, color, thick);
                Arrow(end, end - along * 0.35 + side, color, thick);
                Arrow(end, end - along * 0.35 - side, color, thick);
            }
            if (!click)
                return;
            if (pointed >= 0)
            {
                int step = steps == PasteMove.Fine ? PasteMove.Fine : PasteMove.Coarse;
                lock (Gate) _pasteBy += arrows[pointed].Dir * step;
                return;
            }
            if (!last.Fits)
            {
                Say("There is already a block in the way. Move it with the arrows.", 3);
                return;
            }
            var placed = EditorSheet.Copies(clip, turned, by, sheet);
            lock (Gate)
                if (ReferenceEquals(_sheet, sheet))
                {
                    Change(Placed(sheet, placed, into.Id));
                    _picked = placed.Pieces.Select(EditorSheet.IdOf).ToHashSet();
                    _pasting = false;
                }

            void Arrow(Vector3D a, Vector3D b, ColorSRGB color, float thickness) =>
                ui.DrawLine((Vector3)(OnSite(into.At * new Place(a, Quaternion.Identity), sheet, site).Position - camera), color,
                    (Vector3)(OnSite(into.At * new Place(b, Quaternion.Identity), sheet, site).Position - camera), color, thickness, UI3DSessionComponent.DepthBehavior.InFront);
        }

        // Shows what is held where the mouse points, and puts it there on a click.
        void PlaceAt(Func<Vector3I, EditPart> part, bool pick)
        {
            if (hit is not { } at)
            {
                Hand.Hide();
                return;
            }
            Vector3I by = EditorBoard.Snap(_handBox, at, under?.Bounds, steps, over.Id == Guid.Empty ? sheet.Ground : Vector3I.Zero);
            var box = Piece.Shift(_handBox, by);
            if (_handFits is not { } last || last.By != by || last.Grid != over.Id || !ReferenceEquals(last.Pieces, sheet.Pieces) || !ReferenceEquals(last.Hand, _hand))
                _handFits = last = (by, over.Id, sheet.Pieces, _hand!, EditorBoard.Fits(over.Pieces, _hand!.Own.Select(p => p.Moved(by)).ToArray(), box));
            Hand.Show(_handBundle!, ToWorld(over.At * new Place(new Vector3D(by.X, by.Y, by.Z) * Cell, Quaternion.Identity)));
            Outline(box, last.Fits ? new ColorSRGB(0.4f, 0.95f, 0.45f, 1f) : new ColorSRGB(1f, 0.35f, 0.3f, 1f), 2.5f, over.At);
            if (over.Id == Guid.Empty)
                Images(by);
            if (!click)
                return;
            if (!last.Fits)
            {
                Say("There is already a block in the way.", 2);
                return;
            }
            var placed = part(by);
            lock (Gate)
                if (ReferenceEquals(_sheet, sheet))
                {
                    Change(Placed(sheet, placed, over.Id));
                    if (pick)
                        _picked = placed.Pieces.Select(EditorSheet.IdOf).ToHashSet();
                }
        }

        void Images(Vector3I by)
        {
            foreach (var (box, fits) in ImagesOf(_hand!, by, sheet, mirror))
                Outline(box, fits ? new ColorSRGB(0.4f, 0.95f, 0.45f, 0.7f) : new ColorSRGB(1f, 0.35f, 0.3f, 0.7f), 2f, Place.Same);
        }

        WorldTransform ToWorld(Place at) => OnSite(at, sheet, site);

        void Outline(BoundingBoxI cells, ColorSRGB color, float thickness, Place grid)
        {
            var half = new Vector3D(Cell / 2);
            var box = new BoundingBoxD(new Vector3D(cells.Min.X, cells.Min.Y, cells.Min.Z) * Cell - half, new Vector3D(cells.Max.X, cells.Max.Y, cells.Max.Z) * Cell + half);
            ui.DrawHighlightOutline(WorldTransform.TransformOriented(in box, ToWorld(grid)), color, thickness, 0.3f);
        }
    }

    /// <summary>The blocks of each grid, the main one first. Index: their number in the sheet.</summary>
    private static (Guid Id, Place At, int[] Index, Piece[] Pieces)[] ByGrid(EditorSheet sheet) => Enumerable.Range(0, sheet.Pieces.Count)
        .GroupBy(i => EditorSheet.GridOf(sheet.Pieces[i])).OrderBy(g => g.Key != Guid.Empty)
        .Select(g => (g.Key, sheet.PlaceOf(g.Key), g.ToArray(), g.Select(i => sheet.Pieces[i]).ToArray())).ToArray();

    /// <summary>In the world, for something seen from the main grid.</summary>
    private static WorldTransform OnSite(Place at, EditorSheet sheet, WorldTransform site) =>
        new(WorldTransform.Transform(Local(Vector3I.Zero, sheet.Ground) + at.At, site), Quaternion.Normalize(site.Orientation * at.Turn));

    /// <summary>Middle of a cell in the editor's own metres: the floor is at height 0, the ground cell stands on its middle.</summary>
    private static Vector3D Local(Vector3I cell, Vector3I ground) =>
        new((cell.X - ground.X) * Cell, (cell.Y - ground.Y) * Cell + Cell / 2, (cell.Z - ground.Z) * Cell);

    private static Vector3 Nearest(Vector3 v)
    {
        float x = MathF.Abs(v.X), y = MathF.Abs(v.Y), z = MathF.Abs(v.Z);
        return x >= y && x >= z ? new Vector3(MathF.Sign(v.X), 0, 0) : y >= z ? new Vector3(0, MathF.Sign(v.Y), 0) : new Vector3(0, 0, MathF.Sign(v.Z));
    }

    /// <summary>Takes the kind, size and direction of a block that is already there.</summary>
    private static void Copy(Piece piece)
    {
        var cube = ((EditBlock)piece.Source).Cube;
        foreach (var (_, blocks) in BlockCatalog.Known ?? Array.Empty<(string, IReadOnlyList<BlockChoice>)>())
            foreach (var block in blocks)
                for (int s = 0; s < block.Sizes.Count; s++)
                    if (ReferenceEquals(block.Sizes[s].Cube, cube))
                    {
                        lock (Gate)
                        {
                            if (_tool != Tool.Build)
                                TakeTool(_tool, keepPage: true);
                            _chosen = block;
                            SizeOf[block.Name] = s;
                            _turn = EditorSheet.TurnOf(piece);
                        }
                        return;
                    }
        Say("This block is not in the list.", 2);
    }

    private static void Redraw(EditorSheet sheet, WorldTransform site, RuleSettings rules)
    {
        if (ReferenceEquals(sheet, _drawn) && ReferenceEquals(rules, _rules))
            return;
        var last = _drawn;
        _drawn = sheet;
        _rules = rules;
        // Another design on the table, not just another block: look at all of it.
        if (last == null || !ReferenceEquals(last.Frame, sheet.Frame))
        {
            var box = sheet.Around();
            Vector3I extent = box is { } b ? b.Max - b.Min + Vector3I.One : new Vector3I(40, 10, 40);
            _target = new Vector3D(0, extent.Y * Cell / 2, 0);
            _distance = Math.Clamp((float)(Math.Sqrt((double)extent.X * extent.X + extent.Y * extent.Y + extent.Z * extent.Z) * Cell) * 1.1f, 6f, 400f);
            _yaw = 0.7f;
            _pitch = -0.45f;
        }
        if (last == null || !ReferenceEquals(last.Pieces, sheet.Pieces) || !ReferenceEquals(last.Attached, sheet.Attached) || !ReferenceEquals(last.Frame, sheet.Frame))
        {
            if (sheet.Pieces.Count == 0)
                Model.Hide();
            else
                Model.Show(sheet.ToBundle(), OnSite(Place.Same, sheet, site));
            _ = Task.Run(() =>
            {
                try
                {
                    var loose = ByGrid(sheet).SelectMany(g => EditorBoard.Loose(g.Pieces).Select(i => g.Index[i])).ToArray();
                    lock (Gate)
                        if (_sheet != null && ReferenceEquals(_sheet.Pieces, sheet.Pieces))
                            (_loose, _looseOf) = (loose, _sheet);
                }
                catch (Exception ex) { Log.Write($"Editor: looking for loose blocks failed: {ex.Message}"); }
            });
        }
        else
            lock (Gate)
                if (ReferenceEquals(_looseOf, last))
                    _looseOf = sheet; // only the name or kind changed
        var (blocks, mass) = Designs.Count(sheet.Cubes());
        // Only the blocks of the main grid are joined by pipes that can be followed here.
        var pipes = new Pipes();
        var thrusts = new Thrusts();
        var marks = new List<Opening>();
        int number = 0;
        foreach (var piece in sheet.Pieces)
            if (EditorSheet.GridOf(piece) == Guid.Empty)
            {
                var stands = EditorSheet.BuilderOf(piece).OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
                var at = new Place((Vector3D)stands.Position, stands.Orientation);
                pipes.Add((string)((EditBlock)piece.Source).Cube.UIData.Name ?? "", EditorSheet.BuilderOf(piece).Definition, at);
                thrusts.Add((string)((EditBlock)piece.Source).Cube.UIData.Name ?? "", EditorSheet.BuilderOf(piece).Definition, at);
                // Liquid openings are framed blue, the model shows them yellow like all others.
                var openings = Pipes.OpeningsOf(EditorSheet.BuilderOf(piece).Definition);
                foreach (var o in openings)
                    marks.Add(new Opening(number, at.Point(o.At), at.Direction(o.Out), o.Width));
                number++;
            }
        var links = pipes.Find();
        var drills = sheet.Pieces.Select(p => Ores.DrillOf(EditorSheet.BuilderOf(p))).OfType<DrillHead>().ToList();
        var pistons = sheet.Pieces.Select(p => Ores.PistonReach(EditorSheet.BuilderOf(p).Definition)).Where(r => r > 0).ToList();
        var free = PipeNet.FreeLiquid(marks).Take(MostMarks).Select(o => (o.At, o.Out, o.Width)).ToArray();
        string? digs = sheet.Building && drills.Count > 0 ? OreMap.Reach(drills, pistons.Sum(), pistons.Count, rules.AutoMiningMetres) : null;
        lock (Gate)
        {
            (_mass, _blocks, _links, _countedOf, _thrust) = (mass, blocks, links, sheet, thrusts.Find());
            _liquidMarks = free;
            _aimed = null;
            _digs = digs;
            _category = GridRules.Classify(blocks, mass, sheet.Building, rules, links: links, thrust: _thrust, design: true);
        }
    }

    /// <summary>A line every 2.5 m, and an arrow to the front.</summary>
    private static void DrawFloor(UI3DSessionComponent ui, WorldTransform site, Vector3D eye)
    {
        const int Lines = 10;
        const double Step = 2.5, Half = Cell / 2;
        var grey = new ColorSRGB(0.6f, 0.75f, 0.9f, 0.35f);
        for (int i = -Lines; i <= Lines; i++)
        {
            double at = i * Step - Half, far = Lines * Step;
            Line(new Vector3D(at, 0, -far - Half), new Vector3D(at, 0, far - Half), grey, i == 0 ? 2f : 1f);
            Line(new Vector3D(-far - Half, 0, at), new Vector3D(far - Half, 0, at), grey, i == 0 ? 2f : 1f);
        }
        var amber = new ColorSRGB(1f, 0.75f, 0.2f, 1f);
        double front = -Lines * Step - Half;
        Line(new Vector3D(0, 0, front), new Vector3D(0, 0, front - 4), amber, 3f);
        Line(new Vector3D(0, 0, front - 4), new Vector3D(-1, 0, front - 2.8), amber, 3f);
        Line(new Vector3D(0, 0, front - 4), new Vector3D(1, 0, front - 2.8), amber, 3f);

        void Line(Vector3D a, Vector3D b, ColorSRGB color, float thickness) =>
            ui.DrawLine((Vector3)(WorldTransform.Transform(a, site) - eye), color, (Vector3)(WorldTransform.Transform(b, site) - eye), color, thickness, UI3DSessionComponent.DepthBehavior.InFront);
    }

    // ------------------------------------------------------------------ after the client tick

    public static void AfterTick(Scene scene)
    {
        if (Sessions.Client is not { } client || !ReferenceEquals(scene, client.Scene))
            return;
        if (!Volatile.Read(ref _open))
        {
            _site = null; // next time near the place the view looks at then
            Lamp.Off();
            Model.Remove(client);
            Hand.Remove(client);
            return;
        }
        Show(Model);
        Show(Hand);

        void Show(Ghost ghost)
        {
            try { ghost.Apply(client); }
            catch (Exception ex)
            {
                Log.Write($"Editor: can't draw {(ghost == Model ? "the design" : "the block")}: {ex}");
                Say("This can't be shown, see the log.");
                ghost.Hide();
                ghost.Remove(client);
                if (ghost == Hand)
                    lock (Gate)
                    {
                        _chosen = null;
                        _pasting = false;
                    }
            }
        }
    }
}
