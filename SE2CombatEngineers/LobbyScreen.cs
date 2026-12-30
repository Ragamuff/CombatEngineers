using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SE2CombatEngineers;

/// <summary>The screen before a new world: four places for each side, difficulty, and the story. UI thread only.</summary>
public sealed class LobbyScreen
{
    private static LobbyScreen? _open;

    private static readonly (string Picture, string Text)[] Story =
    {
        ("story1", "Miro Sokol flew the blue ship, Ivan Sokol flew the red one. They had carried freight between Verdure and Kemik for years, and never had an accident."),
        ("story2", "Then both took the same short cut, at the same time, from opposite ends. Miro was looking for the coffee. Ivan was looking for a better song."),
        ("story3", "The blue ship fell on Verdure. Miro climbed out of the wreck, looked up, and shook a fist at Kemik."),
        ("story4", "The red ship fell on Kemik. Ivan climbed out of the wreck, looked up, and shook a fist at Verdure."),
        ("story2", "Both ships had an onboard computer with an AI that knew everything: how to melt steel, how to build a tank, even where the coffee was. Neither computer survived the crash."),
        ("story4", "Nobody ever wrote anything down, because one could always ask the computer. That is why Miro and Ivan now have to research everything again, starting with how a wheel works."),
        ("story5", "Each of them says the other one should have braked. So now it is war, and the locals would like to have what is left of the ship."),
    };

    private readonly OverlayLayer _layer;
    private readonly Border _root = new();
    private readonly LobbySeats _seats;
    private readonly Func<string, Bitmap?> _picture;
    private readonly Action<Setup> _start;
    private readonly IReadOnlyList<Chapter> _guide;
    private int _page = -1;    // of the story, -1: the places
    private int _chapter = -1; // of the tutorial, likewise

    private LobbyScreen(OverlayLayer layer, Setup last, Func<string, Bitmap?> picture, IReadOnlyList<Chapter> guide, Action<Setup> start)
    {
        (_layer, _seats, _picture, _guide, _start) = (layer, new LobbySeats(last), picture, guide, start);
        _root.Background = Fill(250, 9, 12, 18);
        _layer.Children.Add(_root);
        _layer.SizeChanged += Resized;
        Resize();
        Draw();
    }

    /// <summary>False when there is no window to show it in.</summary>
    /// <param name="picture">Reads one of the plugin's pictures, <paramref name="guide"/>: the tutorial.</param>
    public static bool Show(Setup last, Func<string, Bitmap?> picture, IReadOnlyList<Chapter> guide, Action<Setup> start)
    {
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window == null || OverlayLayer.GetOverlayLayer(window) is not { } layer)
            return false;
        _open?.Close();
        _open = new LobbyScreen(layer, last, picture, guide, start);
        return true;
    }

    private void Close()
    {
        _layer.SizeChanged -= Resized;
        _layer.Children.Remove(_root);
        _open = null;
    }

    private void Resized(object? sender, SizeChangedEventArgs e) => Resize();

    private void Resize() => (_root.Width, _root.Height) = (_layer.Bounds.Width, _layer.Bounds.Height);

    private void Draw() => _root.Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(24), Child = _chapter >= 0 ? Guide() : _page < 0 ? Places() : Page() };

    // ------------------------------------------------------------------ the places

    private Control Places()
    {
        var all = Column(18);
        all.Width = 1100;
        all.Children.Add(Words("COMBAT ENGINEERS: FACTORY", 30, FontWeight.Bold, Brushes.White, center: true));
        all.Children.Add(Words("ALPHA - work in progress. Expect bugs and unfinished things. Updates can break saved worlds, so back up what you care about.", 15, FontWeight.SemiBold, Yellow, center: true));
        var sides = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,*") };
        sides.Children.Add(SideOf(false));
        var red = SideOf(true);
        Grid.SetColumn(red, 2);
        sides.Children.Add(red);
        all.Children.Add(sides);
        all.Children.Add(Words("Click an empty place to put a computer there, click it again to send it away. \"Sit here\" takes the place yourself. The first computer on the other side is its commander, every further one makes its attacks half as big again. A computer on your side sends you soldiers from time to time.", 14, FontWeight.Normal, Grey));

        var locals = Column(8);
        locals.Children.Add(Words("Locals (yellow), near your start, hostile to everybody", 15, FontWeight.SemiBold, Yellow));
        locals.Children.Add(Row(Button("Yes", () => _seats.Locals = true, _seats.Locals), Button("No", () => _seats.Locals = false, !_seats.Locals)));
        var level = Column(8);
        level.Children.Add(Words("Difficulty", 15, FontWeight.SemiBold, Brushes.White));
        level.Children.Add(Row(Setup.Levels.Select((l, i) => Button(l.Name, () => _seats.Level = i, _seats.Level == i)).ToArray()));
        level.Children.Add(Words(Setup.Levels[_seats.Level].About, 14, FontWeight.Normal, Grey));
        var options = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,*") };
        options.Children.Add(level);
        Grid.SetColumn(locals, 2);
        options.Children.Add(locals);
        all.Children.Add(options);

        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        bottom.Children.Add(Row(Button("Back", null, act: Close), Button("Story", () => _page = 0), Button("How to play", () => _chapter = _guide.Count > 0 ? 0 : -1)));
        var go = Button("START", null, true, () =>
        {
            var setup = _seats.Result;
            Close();
            _start(setup);
        });
        go.MinWidth = 220;
        Grid.SetColumn(go, 2);
        bottom.Children.Add(go);
        all.Children.Add(bottom);
        return all;
    }

    private Border SideOf(bool red)
    {
        var ink = red ? Red : Blue;
        var list = Column(8);
        list.Children.Add(Words(red ? "RED - Ivan Sokol" : "BLUE - Miro Sokol", 20, FontWeight.Bold, ink));
        list.Children.Add(Words(red ? "Starts on Kemik" : "Starts on Verdure", 14, FontWeight.Normal, Grey));
        for (int i = 0; i < LobbySeats.PerSide; i++)
        {
            int place = i;
            var seat = _seats[red, place];
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
            var who = Button(seat switch { Seat.Player => "You", Seat.Computer => "Computer", _ => "Empty" }, () => _seats.Turn(red, place), seat == Seat.Player);
            if (seat != Seat.Closed)
                who.BorderBrush = ink;
            line.Children.Add(who);
            if (seat != Seat.Player)
            {
                var sit = Button("Sit here", () => _seats.Sit(red, place));
                Grid.SetColumn(sit, 2);
                line.Children.Add(sit);
            }
            list.Children.Add(line);
        }
        return new Border { Background = Fill(255, 20, 25, 35), BorderBrush = ink, BorderThickness = new Thickness(0, 3, 0, 0), Padding = new Thickness(18), Child = list };
    }

    // ------------------------------------------------------------------ the story

    private Control Page()
    {
        var (name, text) = Story[_page];
        var all = Column(16);
        all.Width = 1100;
        if (_picture(name) is { } picture)
            all.Children.Add(new Image { Source = picture, Width = 1100, Height = 1100 * 9 / 16.0, Stretch = Stretch.Uniform });
        all.Children.Add(Words(text, 19, FontWeight.Normal, Brushes.White, center: true));
        var buttons = new List<Control> { Button("Close the story", () => _page = -1) };
        if (_page > 0)
            buttons.Add(Button("Back", () => _page--));
        if (_page < Story.Length - 1)
            buttons.Add(Button("Next", () => _page++, true));
        var row = Row(buttons.ToArray());
        row.HorizontalAlignment = HorizontalAlignment.Center;
        all.Children.Add(row);
        return all;
    }

    // ------------------------------------------------------------------ the tutorial

    private Control Guide()
    {
        var all = Column(16);
        all.Width = 1100;
        all.Children.Add(Words("HOW TO PLAY", 30, FontWeight.Bold, Brushes.White, center: true));
        var chapters = Column(8);
        for (int i = 0; i < _guide.Count; i++)
        {
            int chapter = i;
            chapters.Children.Add(Button(_guide[i].Title, () => _chapter = chapter, _chapter == i));
        }
        var both = new Grid { ColumnDefinitions = new ColumnDefinitions("220,24,*"), MinHeight = 520 };
        both.Children.Add(chapters);
        var page = new Border { Background = Fill(255, 20, 25, 35), Padding = new Thickness(22), Child = Overlay.PageOf(_guide[_chapter], 812) };
        Grid.SetColumn(page, 2);
        both.Children.Add(page);
        all.Children.Add(both);
        var buttons = new List<Control> { Button("Back to the lobby", () => _chapter = -1) };
        if (_chapter > 0)
            buttons.Add(Button("Back", () => _chapter--));
        if (_chapter < _guide.Count - 1)
            buttons.Add(Button("Next", () => _chapter++, true));
        var row = Row(buttons.ToArray());
        row.HorizontalAlignment = HorizontalAlignment.Center;
        all.Children.Add(row);
        return all;
    }

    // ------------------------------------------------------------------ parts

    /// <summary>The game has its own look for real buttons, so these are plain frames.</summary>
    /// <param name="change">Then everything is drawn again. <paramref name="act"/>: does something else.</param>
    private Border Button(string text, Action? change, bool on = false, Action? act = null)
    {
        var plain = on ? Fill(255, 45, 105, 65) : Fill(255, 36, 44, 58);
        var button = new Border
        {
            Background = plain, BorderBrush = Fill(255, 75, 88, 108), BorderThickness = new Thickness(1), Padding = new Thickness(16, 9), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = Words(text, 16, on ? FontWeight.SemiBold : FontWeight.Normal, Brushes.White, center: true),
        };
        button.PointerEntered += (_, _) => button.Background = on ? Fill(255, 58, 130, 80) : Fill(255, 54, 65, 84);
        button.PointerExited += (_, _) => button.Background = plain;
        button.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (act != null)
            {
                act();
                return;
            }
            change!();
            Draw();
        };
        return button;
    }

    private static StackPanel Column(double gap) => new() { Spacing = gap };

    private static StackPanel Row(params Control[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(parts);
        return row;
    }

    private static TextBlock Words(string text, double size, FontWeight weight, IBrush ink, bool center = false) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = ink, TextWrapping = TextWrapping.Wrap,
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
    };

    private static IBrush Fill(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    // Made on the UI thread each time, never kept in static fields.
    private static IBrush Blue => Fill(255, 90, 180, 255);
    private static IBrush Red => Fill(255, 255, 95, 80);
    private static IBrush Yellow => Fill(255, 255, 215, 60);
    private static IBrush Grey => Fill(255, 165, 175, 190);
}
