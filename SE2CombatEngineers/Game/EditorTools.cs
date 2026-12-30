using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using Task = System.Threading.Tasks.Task;

namespace SE2CombatEngineers.Game;

/// <summary>The editor's sidebar with its tools (select, paint, edit, mirror) and the questions it asks. Everything here is under Gate.</summary>
internal static partial class Editor
{
    private enum Tool { Build, Select, Paint, Edit, Mirror, Inventory }

    private const double RollSeconds = 0.18;

    private static Tool _tool;
    private static bool _sideOpen;
    private static double _side, _sideAt; // how far out it is, and when that was worked out
    private static int _settingsPage;

    // Select.
    private static HashSet<Guid> _picked = new(); // replaced as a whole, never changed
    private static EditPart? _clip;
    private static bool _pasting;
    private static Quaternion _pasteTurn = Quaternion.Identity;
    private static Vector3I _pasteBy;   // moved by the arrows, in cells
    private static Guid _clipGrid;      // the grid it was copied from

    // Paint.
    private static ColorHSV _paint = new(0.575f, 0.8f, 0.45f, 1f);
    private static ColorHSV[] _palette = Array.Empty<ColorHSV>();

    // Edit.
    private static Guid? _edited;

    // The slider being dragged: its name and how far along the mouse is.
    private static (string Name, double Fraction)? _drag;

    /// <summary>A line of the sidebar and what a click on a part of it does.</summary>
    private readonly record struct Line(SideRow Row, Action<int>? Press = null, Slider? Slider = null);

    /// <param name="Live">Also changes while it is dragged, not only when it is let go.</param>
    private sealed record Slider(string Name, float Min, float Max, float Step, float Value, Action<float> Set, bool Live)
    {
        public float At(double fraction) => Math.Clamp(MathF.Round((Min + (float)fraction * (Max - Min)) / Step) * Step, Min, Max);
    }

    private sealed record Question(string Text, TextLine? Name, IReadOnlyList<(string Label, Action? Do)> Buttons);

    private static Question? _ask;

    // ------------------------------------------------------------------ the tools

    private static void TakeTool(Tool tool, bool keepPage = false)
    {
        _tool = _tool == tool ? Tool.Build : tool; // a second click puts it away
        _chosen = null;
        bool wasLoading = _loading;
        _pasting = _loading = false;
        _drag = null;
        if (wasLoading && !keepPage)
            _page = 0;
        _settingsPage = 0;
        if (_tool != Tool.Edit)
            _edited = null;
        if (_tool is Tool.Build or Tool.Edit) // painting can use the selection
            _picked = new();
    }

    private static Piece[] Picked(EditorSheet sheet) => _picked.Count == 0 ? Array.Empty<Piece>() : sheet.Pieces.Where(p => _picked.Contains(EditorSheet.IdOf(p))).ToArray();

    private static void Copy(bool cut)
    {
        if (_sheet is not { } sheet)
            return;
        var picked = Picked(sheet);
        if (picked.Length == 0)
        {
            Say("Nothing is selected.", 2);
            return;
        }
        _clip = sheet.Part(_picked, out int leftOut);
        _clipGrid = EditorSheet.GridOf(picked[0]);
        int count = _clip.Pieces.Count;
        if (cut)
            Remove(_clip.Pieces.Select(EditorSheet.IdOf).ToHashSet(), mirrored: false);
        _picked = cut ? new() : _picked;
        Say($"{Blocks(count)} {(cut ? "cut" : "copied")}. Press Paste (V): {(count == 1 ? "it comes" : "they come")} back where {(count == 1 ? "it was" : "they were")}, with arrows to move {(count == 1 ? "it" : "them")}."
            + (leftOut > 0 ? $" {Blocks(leftOut)} on other moving parts stayed out." : ""), leftOut > 0 ? 7 : 4);
    }

    private static void Delete()
    {
        if (_sheet is not { } sheet || Picked(sheet) is not { Length: > 0 })
            return;
        Remove(_picked);
        _picked = new();
    }

    /// <summary>Takes blocks away, and with a piston, rotor or hinge what hangs on it.</summary>
    private static void Remove(IReadOnlySet<Guid> blocks, bool mirrored = true)
    {
        Change(_sheet!.Without(mirrored ? WithImages(_sheet, blocks) : blocks, out int along));
        if (along > 1) // one is just the head
            Say($"{Blocks(along)} that hung on it went too. Undo brings them back.", 6);
    }

    private static void Paste()
    {
        if (_clip == null)
        {
            Say("Copy or cut something first.", 2);
            return;
        }
        _pasting = !_pasting;
        _pasteTurn = Quaternion.Identity;
        _pasteBy = Vector3I.Zero;
        _chosen = null;
    }

    private static string Blocks(int count) => count == 1 ? "1 block" : $"{count} blocks";

    /// <summary>Paints these blocks. A stroke over several is one step for undo.</summary>
    private static void Paint(EditorSheet sheet, Func<Piece, bool> which, bool sameStroke)
    {
        if (_mirror.On)
        {
            var all = WithImages(sheet, sheet.Pieces.Where(which).Select(EditorSheet.IdOf).ToHashSet());
            which = p => all.Contains(EditorSheet.IdOf(p));
        }
        var color = _paint;
        var changed = sheet.With(p => which(p) && ColorOf(p) != color, b => b.OB<CubeBlockComponent, CubeBlockObjectBuilder>().Color = color);
        if (changed.Pieces.SequenceEqual(sheet.Pieces, ReferenceEqualityComparer.Instance))
            return;
        if (sameStroke)
            _sheet = changed;
        else
            Change(changed);
    }

    private static ColorHSV? ColorOf(Piece piece) => EditorSheet.BuilderOf(piece).OB<CubeBlockComponent, CubeBlockObjectBuilder>().Color;

    /// <summary>World step.</summary>
    private static void ReadPalette()
    {
        if (_palette.Length == 0 && Singleton<DefinitionManager>.Instance.TryGetConfiguration<PaintToolConfiguration>(out var paint))
            lock (Gate) _palette = paint.DefaultColors.Take(17).ToArray();
    }

    // ------------------------------------------------------------------ the sidebar

    private static double Rolled(double now)
    {
        double step = (now - _sideAt) / RollSeconds;
        _sideAt = now;
        return _side = Math.Clamp(_side + (_sideOpen ? step : -step), 0, 1);
    }

    private static double SideBottom => BarLayout.TopOf(Overlay.Size.Height, _slide.Out) - 8;

    private static SideLayout SideAt(IReadOnlyList<Line> lines) => SideLayout.Of(SideTop, SideBottom, _side, lines.Select(l => l.Row).ToArray());

    private const double SideTop = 20, HintsRoom = 310; // room for the key hints above the settings of a block

    private static List<Line> Side()
    {
        var lines = new List<Line>
        {
            One("Select", Tool.Select),
            One("Paint", Tool.Paint),
            One("Edit", Tool.Edit),
            new(new SideRow(Buttons: new SideButton[] { new(_mirror.On ? "Mirror (on)" : "Mirror", _tool == Tool.Mirror) }), _ => TakeTool(Tool.Mirror)),
            One("Inventory", Tool.Inventory),
        };
        if (_sheet is not { } sheet)
            return lines;
        switch (_tool)
        {
            case Tool.Build:
                lines.Add(new(new SideRow("Pick a tool, or a block below.")));
                break;
            case Tool.Select:
                int picked = Picked(sheet).Length;
                bool any = picked > 0;
                lines.Add(new(new SideRow(any ? $"{Blocks(picked)} selected" : "Nothing selected", Heading: true)));
                if (any)
                    lines.Add(new(new SideRow(Buttons: new SideButton[] { new("Copy"), new("Cut"), new("Delete") }), i =>
                    {
                        if (i == 2) Delete();
                        else Copy(cut: i == 1);
                    }));
                if (_clip != null)
                    lines.Add(new(new SideRow(Buttons: new SideButton[] { new(_pasting ? "Stop pasting" : $"Paste {Blocks(_clip.Pieces.Count)}", _pasting) }), _ => Paste()));
                lines.Add(new(new SideRow(Buttons: new SideButton[] { new("Select all", Enabled: sheet.Pieces.Count > 0), new("Select none", Enabled: any) }), i =>
                    _picked = i == 0 ? sheet.Pieces.Select(EditorSheet.IdOf).ToHashSet() : new()));
                lines.Add(new(new SideRow(_pasting ? "Click where it should go." : "Click a block or drag a frame.")));
                lines.Add(new(new SideRow(_pasting ? "J L, I K, U O turn it." : "Shift adds to the selection.")));
                break;
            case Tool.Paint:
                lines.Add(new(new SideRow("Colour", Heading: true)));
                Colors(lines, _paint, c => _paint = c);
                Part("Hue", 1 / 72f, _paint.H, v => FormattableString.Invariant($"{v * 360:0}°"), v => _paint = new ColorHSV(v, _paint.S, _paint.V, 1));
                Part("Strength", 0.01f, _paint.S, v => FormattableString.Invariant($"{v * 100:0} %"), v => _paint = new ColorHSV(_paint.H, v, _paint.V, 1));
                Part("Brightness", 0.01f, _paint.V, v => FormattableString.Invariant($"{v * 100:0} %"), v => _paint = new ColorHSV(_paint.H, _paint.S, v, 1));
                lines.Add(new(new SideRow(Buttons: new SideButton[] { new("Selected", Enabled: Picked(sheet).Length > 0), new("Everything", Enabled: sheet.Pieces.Count > 0) }), i =>
                {
                    var which = _picked;
                    Paint(sheet, p => i == 1 || which.Contains(EditorSheet.IdOf(p)), false);
                }));
                break;
            case Tool.Edit:
                if (_edited is { } id && sheet.Pieces.FirstOrDefault(p => EditorSheet.IdOf(p) == id) is { } piece)
                    Settings(lines, sheet, piece);
                else
                    lines.Add(new(new SideRow("Click a block to change its settings.")));
                break;
            case Tool.Mirror:
                MirrorLines(lines, sheet);
                break;
            case Tool.Inventory:
                if (_goods == null || !ReferenceEquals(_goodsOf, sheet))
                    (_goods, _goodsOf) = (GoodsIn(sheet), sheet);
                foreach (var list in _goods)
                {
                    lines.Add(new(new SideRow(list.Heading, Heading: true)));
                    foreach (var (name, amount) in list.Lines())
                        lines.Add(new(new SideRow(amount == "" ? name : $"{amount}   {name}")));
                }
                break;
        }
        return lines;

        static Line One(string name, Tool tool) => new(new SideRow(Buttons: new SideButton[] { new(name, _tool == tool) }), _ => TakeTool(tool));

        void Part(string name, float step, float value, Func<float, string> show, Action<float> set) =>
            lines.Add(SliderLine(new Slider(name, 0, 1, step, value, set, Live: true), show));
    }

    private static IReadOnlyList<Goods>? _goods;
    private static EditorSheet? _goodsOf; // what it was read from

    /// <summary>What the containers of the design are saved with, which is there again when it is built.</summary>
    private static IReadOnlyList<Goods> GoodsIn(EditorSheet sheet)
    {
        List<Good> items = new(), liquids = new();
        double held = 0, room = 0, heldWet = 0, roomWet = 0;
        foreach (var piece in sheet.Pieces)
        {
            var block = EditorSheet.BuilderOf(piece);
            string name = (string)((EditBlock)piece.Source).Cube.UIData.Name ?? "";
            bool container = GridRules.IsContainer(name), wet = name == GridRules.LiquidContainer;
            if (container)
                (wet ? ref roomWet : ref room) += block.Definition.DefsOfType<InventoryDefinition>().Sum(d => (double)d.MaxMass);
            for (int i = 0; i < block.ObjectBuilders.Count; i++)
                if (block.ObjectBuilders[i] is InventoryObjectBuilder { Items: { } stacks })
                    foreach (var stack in stacks)
                        if (stack.Definition is { } item)
                        {
                            (BlockCopies.Liquids.Contains(item.Guid) ? liquids : items).Add(new Good(BlockCatalog.Text(item.DisplayName), (double)stack.Amount));
                            (wet ? ref heldWet : ref held) += container ? (double)stack.Amount * (double)item.MassPerUnit : 0;
                        }
        }
        return Goods.Apart(Goods.Of(items, held, room, "Cargo"), Goods.Of(liquids, heldWet, roomWet, "Liquids"));
    }

    /// <summary>The game's own paint colours, and at the end the one in use if it is none of them.</summary>
    private static void Colors(List<Line> lines, ColorHSV now, Action<ColorHSV> choose)
    {
        int chosen = Array.FindIndex(_palette, c => Math.Abs(c.H - now.H) + Math.Abs(c.S - now.S) + Math.Abs(c.V - now.V) < 0.005f);
        var all = chosen >= 0 ? _palette : _palette.Append(now).ToArray();
        lines.Add(new(new SideRow(Colors: all.Select(c => c.ToSRGB()).Select(c => new Swatch(c.R, c.G, c.B)).ToArray(), Chosen: chosen >= 0 ? chosen : all.Length - 1), i => choose(all[i])));
    }

    private static Line SliderLine(Slider slider, Func<float, string> show)
    {
        float value = _drag is { } d && d.Name == slider.Name ? slider.At(d.Fraction) : slider.Value;
        return new Line(new SideRow(slider.Name, Value: show(value), Fraction: (value - slider.Min) / (slider.Max - slider.Min)), null, slider);
    }

    private static void Settings(List<Line> lines, EditorSheet sheet, Piece piece)
    {
        var block = EditorSheet.BuilderOf(piece);
        Guid id = EditorSheet.IdOf(piece);
        string kind = BlockCatalog.Text(((EditBlock)piece.Source).Cube.UIData.Name);
        lines.Add(new(new SideRow(kind, Heading: true)));
        if (BlockSettings.CanName(block))
        {
            string name = BlockSettings.NameOf(block) is { Length: > 0 } own ? own : "Give it a name";
            lines.Add(new(new SideRow(Buttons: new SideButton[] { new(name) }), _ => _ask = new Question("Name of this block", TextLine.Of(BlockSettings.NameOf(block) ?? ""), new (string, Action?)[]
            {
                ("Rename", () => Set(b => BlockSettings.Rename(b, _typed))),
                ("Cancel", null),
            })));
        }
        if (Joints.IsTopped(block) && Joints.HeldBy(block) == null)
            lines.Add(new(new SideRow(Buttons: new SideButton[] { new("Put its head on") }), _ => { if (_sheet is { } now) Change(now.WithTop(id)); }));
        var all = BlockSettings.Of(block);
        if (all.Count == 0)
        {
            lines.Add(new(new SideRow("Nothing to set on this block.")));
            return;
        }

        // As many as there is room for, the rest on further pages.
        double room = Math.Max(SideBottom - HintsRoom, 420) - 2 * SideLayout.Padding - lines.Sum(l => l.Row.Height + SideLayout.Gap) - SideRow.ButtonHeight - SideLayout.Gap;
        var pages = new List<List<Line>> { new() };
        double used = 0;
        foreach (var setting in all)
        {
            var part = new List<Line>();
            switch (setting)
            {
                case NumberSetting n:
                    part.Add(SliderLine(new Slider(n.Name, n.Min, n.Max, n.Step, n.Value, v => Set(b => n.Set(b, v)), Live: false), n.Show));
                    break;
                case SwitchSetting s:
                    part.Add(new(new SideRow(s.Name, On: s.Value), _ => Set(b => s.Set(b, !s.Value))));
                    break;
                case ChoiceSetting c:
                    part.Add(new(new SideRow(c.Name)));
                    for (int first = 0; first < c.Options.Count; first += 3)
                    {
                        int from = first;
                        part.Add(new(new SideRow(Buttons: c.Options.Skip(from).Take(3).Select((o, i) => new SideButton(o, from + i == c.Value)).ToArray()), i => Set(b => c.Set(b, from + i))));
                    }
                    break;
                case InfoSetting info:
                    part.Add(new(new SideRow(info.Name, Value: info.Value)));
                    break;
                case ColorSetting c:
                    part.Add(new(new SideRow(c.Name)));
                    Colors(part, c.Value, v => Set(b => c.Set(b, v)));
                    break;
            }
            double needs = part.Sum(l => l.Row.Height + SideLayout.Gap);
            if (used + needs > room && pages[^1].Count > 0)
            {
                pages.Add(new());
                used = 0;
            }
            pages[^1].AddRange(part);
            used += needs;
        }
        _settingsPage = Math.Clamp(_settingsPage, 0, pages.Count - 1);
        lines.AddRange(pages[_settingsPage]);
        if (pages.Count > 1)
            lines.Add(new(new SideRow(Buttons: new SideButton[] { new("Less", Enabled: _settingsPage > 0), new($"{_settingsPage + 1} of {pages.Count}", Enabled: false), new("More", Enabled: _settingsPage < pages.Count - 1) }),
                i => _settingsPage += i - 1));

        void Set(Action<EntityObjectBuilder> change)
        {
            if (_sheet is not { } now)
                return;
            if (now.Set(id, change) is { } changed)
                Change(changed);
            else
                Say("It can't move: what hangs on it is also held somewhere else.", 5);
        }
    }

    /// <summary>A press of the mouse at a place of the sidebar.</summary>
    private static void PressSide(double x, double y, bool shift)
    {
        var lines = Side();
        var layout = SideAt(lines);
        if (layout.Handle.Contains(x, y))
        {
            _sideOpen = !_sideOpen;
            if (!_sideOpen && _tool != Tool.Build)
                TakeTool(_tool); // rolled in means done with it
            return;
        }
        if (layout.At(x, y) is not { } hit)
            return;
        var line = lines[hit.Row];
        if (line.Slider is { } slider)
        {
            if (hit.Part == 1)
            {
                _drag = (slider.Name, hit.Fraction);
                if (slider.Live)
                    slider.Set(slider.At(hit.Fraction));
                return;
            }
            float value = Math.Clamp(slider.Value + (hit.Part == 0 ? -1 : 1) * slider.Step * (shift ? 10 : 1), slider.Min, slider.Max);
            if (value != slider.Value)
                slider.Set(value);
            return;
        }
        if (line.Row.Buttons is { } buttons && !buttons[hit.Part].Enabled)
            return;
        line.Press?.Invoke(hit.Part);
    }

    /// <summary>Follows the slider being dragged, until the button is let go.</summary>
    private static void DragSide(double x, bool held)
    {
        if (_drag is not { } drag)
            return;
        var lines = Side();
        int row = lines.FindIndex(l => l.Slider?.Name == drag.Name);
        if (row < 0)
        {
            _drag = null;
            return;
        }
        var slider = lines[row].Slider!;
        double fraction = SideLayout.Along(SideAt(lines).Parts[row][1], x);
        _drag = held ? (drag.Name, fraction) : null;
        if (slider.Live || !held && slider.At(fraction) != slider.Value)
            slider.Set(slider.At(fraction));
    }

    // ------------------------------------------------------------------ questions

    private static string _typed = ""; // what was in the field when a button was pressed

    private static void Answer(int button)
    {
        if (_ask is not { } ask || button < 0 || button >= ask.Buttons.Count)
            return;
        _typed = ask.Name?.Text.Trim() ?? "";
        _ask = null;
        ask.Buttons[button].Do?.Invoke();
    }

    private static AskLayout AskAt(Question ask) => AskLayout.Of(Overlay.Size.Width, Overlay.Size.Height, ask.Name != null, ask.Buttons.Count);

    // ------------------------------------------------------------------ the targeted category

    private static string? _aim, _aimWeight; // one of GridRules.Targets and TargetWeights
    private static int _menu = -1;           // the one that is rolled down
    private static (Classification Category, EditorSheet Of, string Aim, string? Weight)? _aimed;

    private static TargetState Target()
    {
        var menus = GridRules.Targets.Select(m => new EditorButton(_aim != null && m.Targets.Contains(_aim) ? _aim : m.Menu, _aim != null && m.Targets.Contains(_aim))).ToList();
        bool weighs = _aim != null && !GridRules.IsCentre(_aim);
        if (weighs)
            menus.Add(new(_aimWeight == null ? "Any weight" : $"Weight: {_aimWeight}", _aimWeight != null));
        else if (_menu >= menus.Count)
            _menu = -1;
        if (_menu < 0)
            return new TargetState(menus, -1, Array.Empty<string>(), -1);
        if (_menu == GridRules.Targets.Count)
            return new TargetState(menus, _menu, GridRules.TargetWeights.Prepend("Any weight").ToArray(), _aimWeight == null ? 0 : 1 + GridRules.TargetWeights.ToList().IndexOf(_aimWeight));
        var targets = GridRules.Targets[_menu].Targets.ToList();
        int chosen = _aim == null ? -1 : targets.IndexOf(_aim);
        return new TargetState(menus, _menu, targets.Prepend("Off").ToArray(), _aim == null ? 0 : chosen < 0 ? -1 : chosen + 1);
    }

    private static TargetLayout TargetAt(TargetState target) => TargetLayout.Of(Overlay.Size.Width, target.Menus.Count, target.Open, target.Options.Count);

    private static void PressTarget(double x, double y)
    {
        var target = Target();
        var layout = TargetAt(target);
        if (BarLayout.At(layout.Options, x, y) is >= 0 and var option)
        {
            if (_menu == GridRules.Targets.Count)
                _aimWeight = option == 0 ? null : GridRules.TargetWeights[option - 1];
            else
                _aim = option == 0 ? null : GridRules.Targets[_menu].Targets[option - 1];
            _menu = -1;
        }
        else
            _menu = BarLayout.At(layout.Menus, x, y) is var menu && menu == _menu ? -1 : menu;
    }

    /// <summary>The design held against the target, or null without one.</summary>
    private static Classification? Aimed()
    {
        if (_aim == null || _sheet is not { } sheet || _rules is not { } rules || !ReferenceEquals(_countedOf?.Pieces, sheet.Pieces))
            return _aim == null ? null : _aimed?.Category;
        string? weight = GridRules.IsCentre(_aim) ? null : _aimWeight;
        if (_aimed is { } was && ReferenceEquals(was.Of.Pieces, sheet.Pieces) && was.Aim == _aim && was.Weight == weight)
            return was.Category;
        var category = GridRules.Aim(_blocks, _mass, rules, _aim, weight, _links, _thrust);
        _aimed = (category, sheet, _aim, weight);
        return category;
    }

    // ------------------------------------------------------------------ saving

    private static bool Saveable()
    {
        if (_busy || _sheet is not { } sheet)
            return false;
        if (sheet.Pieces.Count > 0)
            return true;
        Say("There is nothing to save yet.");
        return false;
    }

    private static void Save()
    {
        if (!Saveable())
            return;
        var sheet = _sheet!;
        if (sheet.Name == EditorSheet.NoName)
        {
            AskSaveAs(toBar: false);
            return;
        }
        // The one it came from, or another one that already has this name.
        string? over = sheet.SavedAs, called = sheet.SavedName;
        if (over == null && Designs.Saved.FirstOrDefault(d => d.Name == sheet.Name) is { } same)
            (over, called) = (same.Key, same.Name);
        if (over == null)
        {
            Write(null, toBar: false);
            return;
        }
        string text = called == sheet.Name || called == null ? $"Overwrite the original \"{sheet.Name}\"?" : $"Overwrite the original \"{called}\" with \"{sheet.Name}\"?";
        _ask = new Question(text, null, new (string, Action?)[] { ("Overwrite", () => Write(over, toBar: false)), ("Save as new", () => AskSaveAs(toBar: false)), ("Cancel", null) });
    }

    private static void AskSaveAs(bool toBar)
    {
        if (!Saveable())
            return;
        string name = _sheet!.Name == EditorSheet.NoName ? "" : _sheet.Name;
        if (name.Length > 0 && (_sheet.SavedName == name || Taken(name)))
        {
            // "Drill 2" becomes "Drill 3", not "Drill 2 2".
            int number = 2, space = name.LastIndexOf(' ');
            if (space > 0 && int.TryParse(name[(space + 1)..], out int had) && had is > 1 and < 1000)
                (name, number) = (name[..space], had + 1);
            while (Taken($"{name} {number}"))
                number++;
            name = $"{name} {number}";
        }
        _ask = new Question(toBar ? "Save it as a design for the hotbar. Name:" : "Save as a new design. Name:", TextLine.Of(name), new (string, Action?)[]
        {
            ("Save", () =>
            {
                if (_typed.Length == 0)
                {
                    Say("It needs a name.");
                    AskSaveAs(toBar);
                    return;
                }
                string wanted = _typed;
                if (Designs.Saved.FirstOrDefault(d => d.Name == wanted) is { } same)
                    _ask = new Question($"There already is a design \"{wanted}\". Overwrite it?", null, new (string, Action?)[]
                        { ("Overwrite", () => Write(same.Key, toBar, wanted)), ("Other name", () => AskSaveAs(toBar)), ("Cancel", null) });
                else
                    Write(null, toBar, wanted);
            }),
            ("Cancel", null),
        });

        static bool Taken(string name) => Designs.Saved.Any(d => d.Name == name);
    }

    private static void Write(string? over, bool toBar, string? name = null)
    {
        if (!Saveable())
            return;
        int loose = ReferenceEquals(_looseOf, _sheet) ? _loose.Count : 0;
        if (name != null)
            _sheet = _sheet! with { Name = name };
        _busy = true; // nothing of the editor itself is drawn meanwhile, so it isn't in the picture
        _chosen = null;
        _pasting = false;
        _ = SaveAsync(_sheet!, over, loose, toBar);
    }

    /// <summary>The player's own design the sheet came from, if it is on the hotbar.</summary>
    private static bool OnHotbar => _sheet?.SavedAs is { } key && Designs.OnBar(key);

    private static void ToHotbar()
    {
        if (_busy || _sheet is not { } sheet)
            return;
        if (sheet.SavedAs is not { } key)
        {
            AskSaveAs(toBar: true);
            return;
        }
        bool on = !Designs.OnBar(key);
        Designs.PutOnBar(key, sheet.Building, on);
        Say(on ? $"\"{sheet.SavedName}\" is on the hotbar, {WhereOnBar()}." : $"\"{sheet.SavedName}\" is off the hotbar. It is still saved.", 6);
    }

    private static void AskRemove(Design design)
    {
        if (_busy)
            return;
        bool on = Designs.OnBar(design.Key);
        _ask = new Question($"\"{design.Name}\": delete it for good?", null, new (string, Action?)[]
        {
            (on ? "Only off the hotbar" : "Put on the hotbar", () =>
            {
                Designs.PutOnBar(design.Key, design.AsBuilding, !on);
                Say(on ? $"\"{design.Name}\" is off the hotbar. It is still saved." : $"\"{design.Name}\" is on the hotbar.", 6);
            }),
            ("Delete", () =>
            {
                _busy = true;
                _ = DeleteAsync(design);
            }),
            ("Cancel", null),
        });
    }

    private static async Task DeleteAsync(Design design)
    {
        try
        {
            string? problem = Sessions.Client is { } client ? await Designs.Delete(client, design.Key) : "No world is loaded.";
            lock (Gate)
                if (problem == null && _sheet?.SavedAs == design.Key)
                    _sheet = _sheet with { SavedAs = null, SavedName = null }; // what is on the table stays, as a new design
            Say(problem ?? $"\"{design.Name}\" is deleted.", 6);
        }
        catch (Exception ex)
        {
            Say("Deleting failed, see the log.");
            Log.Write($"Editor: deleting \"{design.Name}\" failed: {ex}");
        }
        finally { lock (Gate) _busy = false; }
    }

    private static string WhereOnBar()
    {
        string group = _category is { } category ? DesignGroups.Of(category) : DesignGroups.Unfinished;
        return DesignGroups.MakersOf(group) is { } makers ? $"under {group} when one of your {makers.ToLowerInvariant()} is selected" : $"under {group}";
    }
}
