using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private readonly List<int> _homeRows = [];
    private readonly Dictionary<string, Bitmap> _trophyArt = [];
    private ScrollViewer? _homeScroll;
    private DispatcherTimer? _homeScrollTimer;
    private double _homeScrollTarget;
    private Control? _homeRail, _homeHero, _homeHeader;
    private Grid? _homeHost, _layoutGrid;
    private Button? _moreButton;
    private TextBlock? _playedWord;
    /// <summary>True while the Game Library tile at the end of the strip is the selected one.</summary>
    private bool _homeOnLibrary;
    private int _homeLevel;

    /// <summary>Focus must not make the scroll viewers jump by themselves: Home scrolls through its own eased animation, and the two fighting looked jittery.</summary>
    private static void NoAutoScroll(Control control) =>
        control.AddHandler(Control.RequestBringIntoViewEvent, (object? _, RequestBringIntoViewEventArgs e) => e.Handled = true);
    private Control? _homeName;
    private bool _heroHeld;
    private DispatcherTimer? _heroTimer, _stripTimer;

    /// <summary>Scrolls the activities row smoothly, one card at a time like the console.</summary>
    private void AnimateStrip(ScrollViewer strip, double target)
    {
        _stripTimer?.Stop();
        _stripTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _stripTimer.Tick += (_, _) =>
        {
            var distance = target - strip.Offset.X;
            if (Math.Abs(distance) < 1) { strip.Offset = new Vector(target, 0); _stripTimer?.Stop(); return; }
            strip.Offset = new Vector(strip.Offset.X + distance * .34, 0);
        };
        _stripTimer.Start();
    }
    private Avalonia.Controls.Shapes.Path? _gearIcon;
    private Grid? _topBar, _footerBar;
    private Border? _shadeSide, _shadeBottom, _shadeDim;

    // Scroll offsets of the three Home levels: game row focused, Play Game focused, cards and activities focused.
    private const double HomeLowerScreenTop = 817;
    private static readonly double[] HomeScrollOffsets = [0, 126, 626];
    private static readonly double[] HomeDim = [.46, .52, .72];

    /// <summary>The console home screen has no gradients over the artwork; it is dimmed evenly, more as the page scrolls.</summary>
    private void ApplyHomeShade(bool home, int level)
    {
        if (_shadeSide is not null) _shadeSide.Opacity = home ? 0 : 1;
        if (_shadeBottom is not null) _shadeBottom.Opacity = home ? 0 : 1;
        if (_shadeDim is not null) _shadeDim.Opacity = home ? HomeDim[level] : 0;
    }

    private static Transitions Fade(int milliseconds = 220) => new() { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(milliseconds) } };

    private void StopHomeScroll()
    {
        _heroTimer?.Stop(); _heroTimer = null; _heroHeld = false; _stripTimer?.Stop(); _stripTimer = null;
        _homeScrollTimer?.Stop(); _homeScrollTimer = null; _homeScroll = null; _homeRail = null; _homeHero = null; _homeHeader = null;
        if (_topBar is not null) { _topBar.Opacity = 1; _topBar.IsHitTestVisible = true; }
    }

    private void RemoveHomeHost()
    {
        if (_homeHost is not null) _scene.Children.Remove(_homeHost);
        if (_trophyHost is not null) _scene.Children.Remove(_trophyHost);
        if (_libraryHost is not null) _scene.Children.Remove(_libraryHost);
        if (_settingsHost is not null) _scene.Children.Remove(_settingsHost);
        _settingsHost = null;
        _listTimer?.Stop(); _listTimer = null; _libraryTimer?.Stop(); _libraryTimer = null;
        _homeHost = null; _trophyHost = null; _libraryHost = null; StopHomeScroll();
    }

    /// <summary>Home has three levels, like the console: 0 game row, 1 Play Game, 2 cards and activities. Each scrolls the page.</summary>
    private void HomeLevel(int level)
    {
        if (_homeScroll is null) return;
        _homeLevel = level;
        if (_playedWord is not null) _playedWord.IsVisible = level >= 1;
        _homeScrollTarget = HomeScrollOffsets[level];
        if (_homeRail is not null) _homeRail.Opacity = level == 0 ? 1 : 0;
        if (_homeHero is not null) _homeHero.Opacity = level == 2 || _heroHeld ? 0 : 1;
        if (_homeHeader is not null) _homeHeader.Opacity = level == 0 ? 0 : 1;
        if (_topBar is not null) { _topBar.Opacity = level == 0 ? 1 : 0; _topBar.IsHitTestVisible = level == 0; }
        ApplyHomeShade(true, level);
        if (_homeScrollTimer is null)
        {
            _homeScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _homeScrollTimer.Tick += (_, _) =>
            {
                if (_homeScroll is null) { _homeScrollTimer?.Stop(); return; }
                var y = _homeScroll.Offset.Y; var distance = _homeScrollTarget - y;
                if (Math.Abs(distance) < 1) { _homeScroll.Offset = new Vector(0, _homeScrollTarget); _homeScrollTimer?.Stop(); return; }
                _homeScroll.Offset = new Vector(0, y + distance * .22);
            };
        }
        _homeScrollTimer.Start();
    }

    private Bitmap? GameIcon(Game game)
    {
        if (game.Icon is not { } path) return null;
        if (_icons.TryGetValue(path, out var bitmap)) return bitmap;
        try { using var stream = File.OpenRead(path); bitmap = Bitmap.DecodeToWidth(stream, 256); _icons[path] = bitmap; return bitmap; }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
    }

    private Button MakePoster(Game game, double size, bool selected, Action action)
    {
        var art = new Grid(); // fills the button, so the poster can be resized smoothly
        art.Children.Add(new Border { Background = Brush("#253143"), Child = Text(game.Name, 14) });
        art.Children.Add(new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) });
        var button = Button("", action, "poster");
        button.Content = new Border { CornerRadius = new(selected ? 10 : 8), ClipToBounds = true, Child = art };
        button.Width = size + 6; button.Height = size + 6; button.VerticalAlignment = VerticalAlignment.Top;
        button.CornerRadius = new(selected ? 13 : 11);
        if (selected) button.Margin = new(8, 0, 8, 0);
        button.Classes.Set("selected", selected);
        return button;
    }

    private static Border Ps5Pill() => new()
    {
        Background = Brush("#F2F3F5"), CornerRadius = new(4), Padding = new(9, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "PS5", FontSize = 14, FontWeight = FontWeight.Bold, FontStyle = FontStyle.Italic, Foreground = Brush("#16181D") },
    };

    /// <summary>A large trophy cup for cards that have no artwork (hidden trophies).</summary>
    private static Control BigCup(string color, double size)
    {
        var tint = Color.Parse(color);
        var shine = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Lighten(tint, .35), 0), new GradientStop(tint, .55), new GradientStop(Lighten(tint, -.25), 1) },
        };
        var canvas = new Canvas { Width = 100, Height = 112 };
        void Add(string data, IBrush? fill = null, IBrush? stroke = null, double thickness = 0)
            => canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Fill = fill, Stroke = stroke, StrokeThickness = thickness, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round });
        // Handles, bowl, stem and a plinth, with a rim and a highlight so it reads as a cup rather than a silhouette.
        Add("M23,16 L11,16 C9,40 19,54 33,58 M77,16 L89,16 C91,40 81,54 67,58", stroke: shine, thickness: 7);
        Add("M21,5 L79,5 L79,27 C79,52 67,69 53,74 L53,88 L65,92 L65,98 L35,98 L35,92 L47,88 L47,74 C33,69 21,52 21,27 Z", fill: shine);
        Add("M30,12 L40,12 C40,36 44,54 52,66 C38,60 30,46 30,12 Z", fill: Brush("#33FFFFFF"));
        Add("M21,5 L79,5 L79,11 L21,11 Z", fill: Brush("#2EFFFFFF"));
        Add("M27,98 L73,98 L73,108 L27,108 Z", fill: new SolidColorBrush(Lighten(tint, -.3)));
        return new Viewbox { Width = size * .9, Height = size, Child = canvas, Opacity = .45 };
    }

    private static Color Lighten(Color color, double amount)
    {
        byte Mix(byte c) => (byte)Math.Clamp(amount >= 0 ? c + (255 - c) * amount : c * (1 + amount), 0, 255);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    /// <summary>A padlock for trophies that are still locked.</summary>
    private static Control Padlock(double height)
    {
        var canvas = new Canvas { Width = 16, Height = 20 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M4.6,8.5 L4.6,5.6 A3.4,3.4 0 0 1 11.4,5.6 L11.4,8.5"), Stroke = Brush("#F5F6FA"), StrokeThickness = 2, StrokeLineCap = PenLineCap.Round });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M3.2,8 L12.8,8 Q14.2,8 14.2,9.4 L14.2,17.6 Q14.2,19 12.8,19 L3.2,19 Q1.8,19 1.8,17.6 L1.8,9.4 Q1.8,8 3.2,8 Z"), Fill = Brush("#F5F6FA") });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M8,11 A1.6,1.6 0 1 1 8,14.2 A1.6,1.6 0 1 1 8,11 Z M7.3,14 L8.7,14 L9.1,16.8 L6.9,16.8 Z"), Fill = Brush("#2B2F3A") });
        return new Viewbox { Width = height * .8, Height = height, Child = canvas };
    }

    private Control TrophyCard(Game game, TrophyEntry trophy, int? percent)
    {
        var grid = new Grid();
        // Locked trophies show their grade's cup, darkened towards the bottom so the text stays readable.
        var cup = BigCup(GradeColors[trophy.Grade], 300); cup.Opacity = .8; cup.HorizontalAlignment = HorizontalAlignment.Center; cup.VerticalAlignment = VerticalAlignment.Top; cup.Margin = new(0, 36, 0, 0);
        grid.Children.Add(cup);
        grid.Children.Add(new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5, .3, RelativeUnit.Relative), EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#00080A0D"), 0), new GradientStop(Color.Parse("#E6080A0D"), 1) },
        } });
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(22, 96, 0, 0) };
        status.Children.Add(Padlock(52));
        if (percent is { } value) { var label = Text(value + "%", 60, "#F5F6FA", FontWeight.SemiBold); label.VerticalAlignment = VerticalAlignment.Center; status.Children.Add(label); }
        grid.Children.Add(status);
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(20, 0, 20, 17), Width = 260 };
        texts.Children.Add(Text(GradeNames[trophy.Grade], 19, "#A9B3C2"));
        foreach (var (text, size, color, weight) in new[] { (trophy.Name, 26.0, "#F5F6FA", FontWeight.SemiBold), (trophy.Description, 20.0, "#A9B3C2", FontWeight.Normal) })
        {
            var line = Text(text, size, color, weight); line.TextWrapping = TextWrapping.NoWrap; line.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(line);
        }
        grid.Children.Add(texts);
        var tint = Color.Parse(GradeColors[trophy.Grade]);
        return new Border
        {
            CornerRadius = new(8), Child = grid,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(.5, .25, RelativeUnit.Relative), EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops { new GradientStop(Color.FromArgb(64, tint.R, tint.G, tint.B), 0), new GradientStop(Color.Parse("#E60E1117"), 1) },
            },
        };
    }

    private void ShowHome()
    {
        // When the game changes, the old title block and name label are kept for a moment and faded out over the new page.
        Control? oldHero = null, oldName = null;
        if (_homeSlideFrom >= 0 && _page == "home")
        {
            oldHero = _homeHero; oldName = _homeName;
            (oldHero?.Parent as Panel)?.Children.Remove(oldHero);
            (oldName?.Parent as Panel)?.Children.Remove(oldName);
        }
        _homeName = null;
        _page = "home"; _actions.Clear(); _tiles.Clear(); _homeRows.Clear(); RemoveHomeHost();
        for (var i = 0; i < _tabs.Count; i++) _tabs[i].Classes.Set("active", i == 0);
        _backdrop.Opacity = 1;
        var slideFrom = _homeSlideFrom; _homeSlideFrom = -1;
        var game = _homeOnLibrary ? null : Selected;
        var current = _homeOnLibrary ? _games.Count : _selected;
        const double small = 85, large = 137, gap = 6, border = 3, margin = 142;

        void Place(Button button, int row)
        {
            _actions.Add(button); _homeRows.Add(row);
            NoAutoScroll(button);
            button.GotFocus += (_, _) => HomeLevel(row == 0 ? 1 : 2);
        }

        // Game row: the selected poster stays at a fixed position and the row moves around it.
        var rail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new(margin - border - 8 - (slideFrom >= 0 ? slideFrom : current) * (small + 2 * border + gap), 105 - border, 0, 0) };
        var railTarget = new Thickness(margin - border - 8 - current * (small + 2 * border + gap), 105 - border, 0, 0);
        if (slideFrom >= 0) rail.Transitions = new() { new ThicknessTransition { Property = Layoutable.MarginProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        for (var i = 0; i < _games.Count; i++)
        {
            var index = i;
            // When the choice changes, the posters start as they were (old one large) and grow or shrink to the new sizes while the row slides.
            var start = slideFrom >= 0 ? slideFrom : current;
            var poster = MakePoster(_games[i], i == start ? large : small, i == start, () => SelectGame(index));
            if (slideFrom >= 0)
                poster.Transitions = new()
                {
                    new DoubleTransition { Property = Layoutable.WidthProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                    new DoubleTransition { Property = Layoutable.HeightProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                    new ThicknessTransition { Property = Layoutable.MarginProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                };
            NoAutoScroll(poster);
            _tiles.Add(poster); rail.Children.Add(poster);
            poster.GotFocus += (_, _) => { HomeLevel(0); if (_homeOnLibrary || _selected != index) SelectGame(index, false); };
        }
        // The last tile on the strip opens the Game Library, like the console's. Adding games lives inside the Library.
        // Like a game, it grows when selected and shows its own name; the game details fade away while it is.
        var add = Button("", () => OpenPage("library"), "poster");
        var addStart = (slideFrom >= 0 ? slideFrom : current) == _games.Count;
        add.Width = (addStart ? large : small) + 2 * border; add.Height = add.Width; add.VerticalAlignment = VerticalAlignment.Top;
        add.Background = Brush("#2B2E36"); add.CornerRadius = new(addStart ? 13 : 11); if (addStart) add.Margin = new(8, 0, 8, 0);
        add.Classes.Set("selected", addStart);
        add.HorizontalContentAlignment = HorizontalAlignment.Center; add.VerticalContentAlignment = VerticalAlignment.Center;
        add.Content = new Viewbox { Margin = new(24), Child = LibraryTileIcon() };
        if (slideFrom >= 0)
            add.Transitions = new()
            {
                new DoubleTransition { Property = Layoutable.WidthProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                new DoubleTransition { Property = Layoutable.HeightProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                new ThicknessTransition { Property = Layoutable.MarginProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
            };
        NoAutoScroll(add);
        rail.Children.Add(add); _tiles.Add(add);
        add.GotFocus += (_, _) =>
        {
            HomeLevel(0);
            if (_homeOnLibrary || _games.Count == 0) return;
            _homeSlideFrom = _selected; _homeOnLibrary = true;
            Dispatcher.UIThread.Post(() => ShowHome());
        };

        var screenA = new Grid { Height = HomeLowerScreenTop };
        var railLayer = new Grid { Transitions = Fade() }; var heroLayer = new Grid { Transitions = Fade(260), Opacity = slideFrom >= 0 ? 0 : 1 };
        screenA.Children.Add(railLayer); screenA.Children.Add(heroLayer);
        void FadeAway(Control? ghost, Panel into)
        {
            if (ghost is null) return;
            ghost.IsHitTestVisible = false; ghost.Focusable = false; ghost.Transitions = Fade(200);
            into.Children.Add(ghost);
            Dispatcher.UIThread.Post(() => ghost.Opacity = 0, DispatcherPriority.Background);
            var remove = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            remove.Tick += (_, _) => { remove.Stop(); into.Children.Remove(ghost); };
            remove.Start();
        }
        FadeAway(oldHero, screenA); FadeAway(oldName, railLayer);
        railLayer.Children.Add(rail);
        if (game is not null)
        {
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(297, 204, 0, 0) };
            name.Children.Add(Ps5Pill()); name.Children.Add(Text(game.Name, 25, "#F1F3F6", FontWeight.Light));
            name.Transitions = Fade(260); name.Opacity = slideFrom >= 0 ? 0 : 1; _homeName = name;
            railLayer.Children.Add(name);
        }
        else if (_homeOnLibrary)
        {
            var libraryName = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(297, 204, 0, 0) };
            libraryName.Children.Add(Text("Game Library", 25, "#F1F3F6", FontWeight.Light));
            libraryName.Transitions = Fade(260); libraryName.Opacity = slideFrom >= 0 ? 0 : 1; _homeName = libraryName;
            railLayer.Children.Add(libraryName);
        }

        // Hero: title, details, Play Game and the menu button.
        var hero = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(margin, 430, 0, 0), MaxWidth = 900, IsVisible = !_homeOnLibrary };
        var title = Text(game?.Name ?? "Your games. Your console.", 52, weight: FontWeight.Light); title.VerticalAlignment = VerticalAlignment.Bottom;
        hero.Children.Add(new Border { Height = 125, Child = title });
        var played = game is null ? default : PlayTime.Read(game.TitleId);
        var details = game is null ? "Add your game folders to get started."
            : $"{game.TitleId}   ·   Version {game.Version}" + (played.Last is { } last ? $"\nLast played {PlayTime.FormatLast(last)}" : "");
        var meta = Text(details, 24, "#D6DBE4", FontWeight.Light); meta.LineHeight = 35; meta.Margin = new(0, 27, 0, 0); hero.Children.Add(meta);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new(0, 52, 0, 0) };
        var play = Button(_gameProcess is null ? "Play Game" : "Game running", Launch, "play");
        play.Width = 277; play.Height = 60; play.IsEnabled = game is not null && _gameProcess is null && !_launching;
        var more = Button("···", ShowGameMenu, "round"); more.Classes.Add("more"); more.Width = 60; more.Height = 60; more.VerticalAlignment = VerticalAlignment.Center; more.IsEnabled = game is not null;
        _moreButton = more; buttons.Children.Add(play); buttons.Children.Add(more); Place(play, 0); Place(more, 0);
        hero.Children.Add(buttons);
        heroLayer.Children.Add(hero);
        if (game is not null && played.Last is not null)
        {
            var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            chipRow.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M8,4.5 L8,8.5 L11,10.5"), Stroke = Brush("#F5F6FA"), StrokeThickness = 1.4, Width = 19, Height = 19, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center });
            // Like the console, the word "Played" only appears once the page is scrolled down.
            var playedWord = Text("Played", 20, "#F5F6FA"); playedWord.IsVisible = _homeLevel >= 1; _playedWord = playedWord;
            chipRow.Children.Add(playedWord);
            chipRow.Children.Add(Text(PlayTime.FormatShort(played.Total), 20, "#F5F6FA", FontWeight.Bold));
            var chip = Button("", () => { }, "chip");
            chip.Content = chipRow; chip.HorizontalAlignment = HorizontalAlignment.Right; chip.VerticalAlignment = VerticalAlignment.Top; chip.Margin = new(0, 718 - 3, margin - 3, 0);
        if (slideFrom >= 0) Dispatcher.UIThread.Post(() => { rail.Margin = railTarget; heroLayer.Opacity = 1; }, DispatcherPriority.Background);
            heroLayer.Children.Add(chip); Place(chip, 0);
        if (slideFrom >= 0) Dispatcher.UIThread.Post(() => { rail.Margin = railTarget; heroLayer.Opacity = 1; }, DispatcherPriority.Background);
            // The console explains the playtime when the chip is selected.
            var bubbleText = Text("This is your total time spent playing the game.", 22, "#3B3E45"); bubbleText.TextWrapping = TextWrapping.Wrap;
            var tip = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, margin - 3, 817 - 718 + 8), Opacity = 0, IsHitTestVisible = false, Transitions = Fade() };
            tip.Children.Add(new Border { Background = Brush("#F7F8FA"), CornerRadius = new(8), Padding = new(24, 16), Width = 420, Child = bubbleText });
            tip.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,0 L18,0 L9,10 Z"), Fill = Brush("#F7F8FA"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 0, 60, 0) });
            heroLayer.Children.Add(tip);
            chip.GotFocus += (_, _) => tip.Opacity = 1;
            chip.LostFocus += (_, _) => tip.Opacity = 0;
        }

        // Cards and trophies on the screen below.
        var screenB = new StackPanel { Margin = new(margin, 0, margin, 0), MinHeight = 1540 - HomeLowerScreenTop, VerticalAlignment = VerticalAlignment.Top };
        if (game is not null)
        {
            var trophySummary = TrophyStore.Has(game) ? TrophyStore.Load(game, TrophyUserId(game), icons: false) : null;
            var values = KytyBridge.Load(game.TitleId, game.Path);
            var cards = new List<(Control Content, Action Open)>();
            if (trophySummary is not null)
            {
                var summary = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                var counts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22 };
                for (var grade = 1; grade <= 4; grade++)
                {
                    var one = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    var cup = Cup(GradeColors[grade]); cup.Width = 22; cup.Height = 22;
                    one.Children.Add(cup); one.Children.Add(Text(trophySummary.EarnedOf(grade).ToString(), 18, "#D5DAE3", FontWeight.SemiBold));
                    counts.Children.Add(one);
                }
                summary.Children.Add(counts);
                summary.Children.Add(Text("Trophies", 21, weight: FontWeight.SemiBold));
                var progress = new Grid { ColumnDefinitions = new("*,Auto") };
                progress.Children.Add(Text($"{trophySummary.Earned}/{trophySummary.Total}", 18, "#C9CED8"));
                var percent = Text($"{trophySummary.Percentage}%", 18, "#D5DAE3", FontWeight.SemiBold); Grid.SetColumn(percent, 1); progress.Children.Add(percent);
                summary.Children.Add(progress);
                summary.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = trophySummary.Percentage, Height = 3, MinHeight = 3, ShowProgressText = false, Classes = { "plain" } });
                cards.Add((summary, () => ShowTrophies(game)));
            }
            var frameGeneration = FrameGenerationSummary(values);
            cards.Add((CardText("Upscaling", ChoiceLabel("upscaler", values["upscaler"]) + "  ·  " + ChoiceLabel("upscale_preset", values["upscale_preset"])), () => ShowSettings(game, "Upscaling")));
            cards.Add((CardText("Frame generation", frameGeneration.Detail), () => ShowSettings(game, frameGeneration.Group)));
            cards.Add((CardText("Screen & video", values["resolution"] + "  ·  " + values["vblank"] + " Hz"), () => ShowSettings(game, "Display")));
            var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22 };
            foreach (var (content, open) in cards)
            {
                var card = Button("", open, "card"); card.Content = content;
                quick.Children.Add(card); Place(card, 1);
            }
            screenB.Children.Add(quick);

            // Activities lists trophies that are in progress first (most progress first), then other locked ones. Hidden trophies are never shown here.
            var locked = trophySummary?.Trophies.Where(t => !trophySummary.Unlocked.Contains(t.Id) && !t.Hidden)
                .OrderByDescending(t => trophySummary.Percent(t) ?? -1).ThenBy(t => t.Id).Take(14).ToList() ?? [];
            if (locked.Count > 0)
            {
                var heading = Text("Activities", 21, "#E3E7EE", FontWeight.Light); heading.Margin = new(0, 48, 0, 0);
                screenB.Children.Add(heading);
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 26, Margin = new(margin, 0, margin, 0) };
                var stripScroll = new ScrollViewer { Content = strip, Height = 392, Margin = new(-margin, 16, -margin, 0), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
                var position = 0;
                foreach (var trophy in locked)
                {
                    var index = position++;
                    var card = Button("", () => ShowTrophyInfo(), "trophyCard");
                    card.Content = TrophyCard(game, trophy, trophySummary!.Percent(trophy)); card.Tag = (trophySummary!, trophy, game);
                    card.Margin = new(0, 4, 0, 4);
                    // The focused card stays at the left margin and the row moves, with the previous card peeking at the edge.
                    card.GotFocus += (_, _) => AnimateStrip(stripScroll, index * 326);
                    strip.Children.Add(card); Place(card, 2);
                }
                screenB.Children.Add(stripScroll);
            }
        }

        var scroll = new ScrollViewer { Content = new StackPanel { Children = { screenA, screenB } }, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        // Heading shown while the lower screen is in view.
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(41, 41, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0, IsHitTestVisible = false };
        if (game is not null)
        {
            header.Children.Add(new Image { Source = GameIcon(game), Stretch = Stretch.UniformToFill, Width = 64, Height = 64, Clip = new RectangleGeometry(new Rect(0, 0, 64, 64), 8, 8) });
            var pill = Ps5Pill(); pill.Margin = new(38, 0, 12, 0); header.Children.Add(pill);
            header.Children.Add(Text(game.Name, 26, "#F1F3F6", FontWeight.Light));
        }

        // Home fills the whole scene; the top bar and footer sit above it.
        var host = new Grid { ClipToBounds = true, Width = 1600, Height = 900 };
        // While the Library tile is selected the artwork gives way to a dark page, like the console's.
        var shade = new Border
        {
            IsHitTestVisible = false, Transitions = Fade(320),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#171A21"), 0), new GradientStop(Color.Parse("#07080B"), .55) },
            },
        };
        var shadeTarget = _homeOnLibrary ? 1.0 : 0.0;
        shade.Opacity = slideFrom >= 0 ? (slideFrom == _games.Count ? 1.0 : 0.0) : shadeTarget;
        if (shade.Opacity != shadeTarget) Dispatcher.UIThread.Post(() => shade.Opacity = shadeTarget, DispatcherPriority.Background);
        host.Children.Add(shade); host.Children.Add(scroll); host.Children.Add(header);
        _homeScroll = scroll; _homeRail = railLayer; _homeHero = heroLayer; _homeHeader = header;
        // The page lives in the scene itself, below the top bar and footer, so it can use the whole screen.
        var at = _layoutGrid is null ? -1 : _scene.Children.IndexOf(_layoutGrid);
        if (at >= 0) _scene.Children.Insert(at, host); else _scene.Children.Add(host);
        _homeHost = host;
        if (slideFrom >= 0)
        {
            // The row slides at once; the title, details and buttons wait until the choice has settled, then fade in.
            _heroHeld = true;
            Dispatcher.UIThread.Post(() =>
            {
                rail.Margin = railTarget;
                for (var i = 0; i < _tiles.Count && i < _games.Count; i++)
                {
                    var chosen = i == current; var poster = _tiles[i]; var size = (chosen ? large : small) + 6;
                    poster.Width = size; poster.Height = size; poster.Margin = chosen ? new Thickness(8, 0, 8, 0) : default;
                    poster.CornerRadius = new CornerRadius(chosen ? 13 : 11);
                    if (poster.Content is Border inner) inner.CornerRadius = new CornerRadius(chosen ? 10 : 8);
                    poster.Classes.Set("selected", chosen);
                }
                var addSize = (_homeOnLibrary ? large : small) + 2 * border;
                add.Width = addSize; add.Height = addSize; add.Margin = _homeOnLibrary ? new Thickness(8, 0, 8, 0) : default;
                add.CornerRadius = new CornerRadius(_homeOnLibrary ? 13 : 11); add.Classes.Set("selected", _homeOnLibrary);
            }, DispatcherPriority.Background);
            _heroTimer?.Stop();
            _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            var label = _homeName;
            _heroTimer.Tick += (_, _) => { _heroTimer?.Stop(); _heroHeld = false; if (label is not null) label.Opacity = 1; if (_homeLevel != 2) heroLayer.Opacity = 1; };
            _heroTimer.Start();
        }
        _body.Content = null;
        ApplyHomeShade(true, 0);
        if (_games.Count > 0) Focus(_tiles[Math.Min(current, _tiles.Count - 1)]); else Focus(add);
        UpdateHints();
    }
}
