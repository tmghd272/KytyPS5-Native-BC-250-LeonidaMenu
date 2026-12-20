using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;

namespace KytyPS5;

/// <summary>The Game Library page: a five-column grid with search, sorting, the Options menu on a game and the Information page.</summary>
internal sealed partial class ConsoleWindow
{
    private Grid? _libraryHost, _libraryInfoRow, _libraryBar;
    private ScrollViewer? _libraryScroll;
    private WrapPanel? _libraryPanel;
    private Border? _libraryKeyboard;
    private TextBlock? _libraryStorage, _librarySortLabel, _libraryQueryText;
    private Button? _librarySearchButton, _librarySortButton, _libraryAddButton, _libraryInstalled, _libraryCancel;
    private readonly List<Button> _libraryTiles = [];
    private readonly List<List<Button>> _libraryKeys = [];
    private readonly List<(Button Key, char Character)> _libraryLetters = [];
    private string _libraryQuery = "";
    private bool _librarySearching, _libraryDescending, _libraryShift;
    private Avalonia.Threading.DispatcherTimer? _libraryTimer;

    private const int LibraryColumns = 5;
    private const string SearchGlyph = "M10,3 A7,7 0 1 0 10,17 A7,7 0 1 0 10,3 M15,15 L21,21";
    private const string SortGlyph = "M3,5 L15,5 M3,11 L12,11 M3,17 L9,17 M19,6 L19,19 M15.5,15.5 L19,19 L22.5,15.5";
    private const string AddGlyph = "M12,4 L12,20 M4,12 L20,12";

    private static Avalonia.Controls.Shapes.Path LibraryIcon(string data, double size = 26) => new()
    {
        Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = 2.4, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        Width = size, Height = size, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The Game Library icon used on the Home strip: a grid of squares with a small gamepad.</summary>
    private static Control LibraryTileIcon()
    {
        var canvas = new Canvas { Width = 46, Height = 42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void Square(double x, double y)
        {
            var square = new Border { Width = 12, Height = 12, CornerRadius = new(2), Background = Brush("#F2F4F8") };
            Canvas.SetLeft(square, x); Canvas.SetTop(square, y); canvas.Children.Add(square);
        }
        Square(2, 0); Square(16, 0); Square(30, 0); Square(2, 14);
        var pad = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2,6 Q2,1 7,1 L23,1 Q28,1 28,6 L27,13 Q26,17 22,14 L8,14 Q4,17 3,13 Z"), Fill = Brush("#F2F4F8"), Width = 30, Height = 18, Stretch = Stretch.Fill,
        };
        Canvas.SetLeft(pad, 15); Canvas.SetTop(pad, 22); canvas.Children.Add(pad);
        return canvas;
    }

    private static Transitions Slide(int milliseconds = 260) => new()
    {
        new ThicknessTransition { Property = Layoutable.MarginProperty, Duration = TimeSpan.FromMilliseconds(milliseconds), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
        new DoubleTransition { Property = Layoutable.HeightProperty, Duration = TimeSpan.FromMilliseconds(milliseconds), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
    };

    private void ShowLibrary()
    {
        RemoveHomeHost();
        _page = "library"; _actions.Clear(); _tiles.Clear(); _libraryTiles.Clear(); _libraryKeys.Clear(); _libraryLetters.Clear();
        _libraryQuery = ""; _librarySearching = false; _libraryShift = false; _backdrop.Opacity = .2;
        var host = new Grid { Width = 1600, Height = 900 };
        host.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#171A21"), 0), new GradientStop(Color.Parse("#07080B"), .55) },
            },
        });

        // Header: the library glyph, the title and the "Installed" filter chip.
        var glyph = new Grid { Width = 32, Height = 32, RowDefinitions = new("*,*"), ColumnDefinitions = new("*,*"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 4; i++)
        {
            var square = new Border { Background = Brush("#EEF0F4"), CornerRadius = new(2), Margin = new(1.5) };
            Grid.SetRow(square, i / 2); Grid.SetColumn(square, i % 2); glyph.Children.Add(square);
        }
        host.Children.Add(new Border { Width = 67, Height = 67, CornerRadius = new(9), Background = Brush("#17191E"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(40, 40, 0, 0), Child = glyph });
        var title = Text("Game Library", 26, weight: FontWeight.Light); title.HorizontalAlignment = HorizontalAlignment.Left; title.VerticalAlignment = VerticalAlignment.Top; title.Margin = new(142, 56, 0, 0);
        host.Children.Add(title);
        // The chip's text sits at the same x as the title; its focus box grows outward around it, like the console's.
        var installed = Button("Installed", () => { }, "libChip");
        installed.Height = 68; installed.HorizontalAlignment = HorizontalAlignment.Left; installed.VerticalAlignment = VerticalAlignment.Top; installed.Margin = new(118, 102, 0, 0);
        NoAutoScroll(installed); host.Children.Add(installed); _libraryInstalled = installed;

        // The search bar replaces the side search button while a search is active.
        var bar = new Grid { ColumnDefinitions = new("*,16,237"), Height = 58, VerticalAlignment = VerticalAlignment.Top, Margin = new(142, 214, 142, 0), IsVisible = false };
        var queryText = Text("Search for games", 21, "#9AA0AD"); queryText.VerticalAlignment = VerticalAlignment.Center;
        var field = new Border { Background = Brush("#1B1D23"), CornerRadius = new(6), Padding = new(16, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { LibraryIcon(SearchGlyph, 22), queryText } } };
        var cancel = Button("Cancel", CancelLibrarySearch, "chip");
        cancel.Width = 237; cancel.Height = 58; cancel.FontSize = 21; cancel.HorizontalContentAlignment = HorizontalAlignment.Center; cancel.VerticalContentAlignment = VerticalAlignment.Center; NoAutoScroll(cancel);
        Grid.SetColumn(cancel, 2); bar.Children.Add(field); bar.Children.Add(cancel);
        host.Children.Add(bar); _libraryBar = bar; _libraryQueryText = queryText; _libraryCancel = cancel;

        // Side buttons: search, sort and (for this launcher) adding games.
        Button Side(string data, double top, Action action)
        {
            var side = Button("", action, "round");
            side.Content = LibraryIcon(data, 28); side.Background = Brush("#1B1D22"); side.Width = 60; side.Height = 60;
            side.HorizontalAlignment = HorizontalAlignment.Left; side.VerticalAlignment = VerticalAlignment.Top; side.Margin = new(43, top, 0, 0);
            side.Transitions = Slide(); NoAutoScroll(side); host.Children.Add(side); return side;
        }
        _librarySearchButton = Side(SearchGlyph, 262, OpenLibrarySearch);
        _librarySortButton = Side(SortGlyph, 347, () => ShowLibrarySortMenu());
        _libraryAddButton = Side(AddGlyph, 432, () => BrowseFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AddFolder));

        // Storage and sort labels.
        var info = new Grid { ColumnDefinitions = new("*,Auto"), Height = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new(142, 218, 142, 0), Transitions = Slide(), IsHitTestVisible = false };
        _libraryStorage = Text("", 17, "#9AA0AD"); _librarySortLabel = Text("", 17, "#9AA0AD");
        Grid.SetColumn(_librarySortLabel, 1); info.Children.Add(_libraryStorage); info.Children.Add(_librarySortLabel);
        // Adding games is not on the console, so its button stays quiet until it is selected.
        var addButton = _libraryAddButton!; addButton.Opacity = .5; addButton.GotFocus += (_, _) => addButton.Opacity = 1; addButton.LostFocus += (_, _) => addButton.Opacity = .5;
        host.Children.Add(info); _libraryInfoRow = info;

        // The tile grid.
        var panel = new WrapPanel { Width = LibraryColumns * 267 + 10 };
        var scroll = new ScrollViewer
        {
            Content = panel, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 1340, Height = 650, Margin = new(142, 250, 0, 0), Transitions = Slide(),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            Padding = new(6, 6, 0, 100),
        };
        host.Children.Add(scroll); _libraryScroll = scroll; _libraryPanel = panel;
        BuildLibraryKeyboard(host);

        var position = _layoutGrid is null ? -1 : _scene.Children.IndexOf(_layoutGrid);
        host.Opacity = 0; host.Transitions = Fade(260);
        panel.RenderTransform = TransformOperations.Parse("translateY(26px)");
        panel.Transitions = new() { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        if (position >= 0) _scene.Children.Insert(position, host); else _scene.Children.Add(host);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { host.Opacity = 1; panel.RenderTransform = TransformOperations.Parse("translateY(0px)"); }, Avalonia.Threading.DispatcherPriority.Background);
        _libraryHost = host; _body.Content = null;
        PopulateLibrary(); ApplyLibraryLayout(); UpdateHints();
        Focus(_libraryTiles.FirstOrDefault(tile => tile.Tag is int index && index == _selected) ?? _libraryTiles.FirstOrDefault() ?? _libraryAddButton);
    }

    /// <summary>Rebuilds the visible tiles from the search text and the sort order.</summary>
    private void PopulateLibrary()
    {
        if (_libraryPanel is null) return;
        var query = _libraryQuery.Trim();
        var order = Enumerable.Range(0, _games.Count).Where(i => query.Length == 0 || _games[i].Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => _games[i].Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (_libraryDescending) order.Reverse();
        _libraryPanel.Children.Clear(); _libraryTiles.Clear();
        foreach (var i in order) { var tile = LibraryTile(_games[i], i); _libraryTiles.Add(tile); _libraryPanel.Children.Add(tile); }
        if (_libraryStorage is not null) _libraryStorage.Text = $"Console storage: {order.Count}";
        if (_librarySortLabel is not null) _librarySortLabel.Text = $"Sort by: Name ({(_libraryDescending ? "Z - A" : "A - Z")})";
        if (_libraryScroll is not null) _libraryScroll.Offset = default;
    }

    private Button LibraryTile(Game game, int index)
    {
        var art = new Grid();
        art.Children.Add(new Border { Background = Brush("#253143"), Child = Text(game.Name, 16) });
        art.Children.Add(new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) });
        var name = Text(game.Name, 15); name.TextTrimming = TextTrimming.CharacterEllipsis; name.VerticalAlignment = VerticalAlignment.Center;
        var label = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, Padding = new(10, 26, 10, 9), Opacity = 0, Transitions = Fade(160), IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#00000000"), 0), new GradientStop(Color.Parse("#D0000000"), 1) },
            },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ps5Pill(), name } },
        };
        art.Children.Add(label);
        var button = Button("", () => { _selected = index; Launch(); }, "poster");
        button.Content = new Border { CornerRadius = new(6), ClipToBounds = true, Child = art };
        button.Width = 248; button.Height = 248; button.Margin = new(0, 0, 19, 19); button.CornerRadius = new(9); button.Tag = index;
        button.GotFocus += (_, _) =>
        {
            label.Opacity = 1; _selected = index; _homeOnLibrary = false; _preferences.LastGame = game.Path;
            if (!_librarySearching) ScrollToLibraryTile(button);
        };
        button.LostFocus += (_, _) => label.Opacity = 0;
        NoAutoScroll(button);
        return button;
    }

    /// <summary>Eases the grid so the focused tile stays in view, instead of jumping.</summary>
    private void ScrollToLibraryTile(Button tile)
    {
        if (_libraryScroll is not { Content: Control content } scroll) return;
        var top = tile.TranslatePoint(new Point(0, 0), content)?.Y;
        if (top is null) return;
        var offset = scroll.Offset.Y; var view = scroll.Viewport.Height; var height = tile.Bounds.Height;
        var target = offset;
        if (top.Value - 12 < offset) target = Math.Max(0, top.Value - 12);
        else if (top.Value + height + 22 > offset + view) target = top.Value + height + 22 - view;
        if (Math.Abs(target - offset) < 1) return;
        _libraryTimer?.Stop();
        _libraryTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _libraryTimer.Tick += (_, _) =>
        {
            var distance = target - scroll.Offset.Y;
            if (Math.Abs(distance) < 1) { scroll.Offset = new Vector(0, target); _libraryTimer?.Stop(); return; }
            scroll.Offset = new Vector(0, scroll.Offset.Y + distance * .3);
        };
        _libraryTimer.Start();
    }

    /// <summary>Moves the labels and the grid for the three states: browsing, typing a search, and browsing search results.</summary>
    private void ApplyLibraryLayout()
    {
        if (_libraryScroll is null || _libraryInfoRow is null || _libraryBar is null || _libraryKeyboard is null) return;
        var active = _librarySearching || _libraryQuery.Length > 0;
        var infoY = _librarySearching ? 676.0 : active ? 318.0 : 218.0;
        var gridY = _librarySearching ? 712.0 : active ? 352.0 : 250.0;
        _libraryInfoRow.Margin = new(142, infoY, 142, 0);
        _libraryScroll.Margin = new(142, gridY, 0, 0); _libraryScroll.Height = Math.Max(120, 900 - gridY);
        _libraryBar.IsVisible = active; _libraryKeyboard.IsVisible = _librarySearching;
        if (_libraryQueryText is not null) { _libraryQueryText.Text = _libraryQuery.Length > 0 ? _libraryQuery : "Search for games"; _libraryQueryText.Foreground = Brush(_libraryQuery.Length > 0 ? "#F5F6FA" : "#9AA0AD"); }
        if (_librarySearchButton is { } search) { search.IsVisible = !active; search.Margin = new(43, 262, 0, 0); }
        if (_librarySortButton is { } sort) { sort.IsVisible = !_librarySearching; sort.Margin = new(43, active ? 362 : 347, 0, 0); }
        if (_libraryAddButton is { } add) { add.IsVisible = !active; add.Margin = new(43, 432, 0, 0); }
    }

    private void BuildLibraryKeyboard(Grid host)
    {
        var keys = new StackPanel { Spacing = 5 };
        string[] rows = ["1234567890@", "qwertyuiop#", "asdfghjkl'/", "zxcvbnm,._?!"];
        _libraryKeys.Add([_libraryCancel!]);
        Button PadKey(string text, Action action, double width)
        {
            var key = Button(text, action, "key");
            key.Width = width; key.Height = 52; key.MinHeight = 0; key.Padding = new(0); key.FontSize = 22; key.HorizontalContentAlignment = HorizontalAlignment.Center; key.VerticalContentAlignment = VerticalAlignment.Center;
            return key;
        }
        foreach (var characters in rows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 }; var buttons = new List<Button>();
            foreach (var character in characters)
            {
                var key = PadKey(character.ToString(), () => TypeLibrary(character), 60);
                line.Children.Add(key); buttons.Add(key); _libraryLetters.Add((key, character));
            }
            keys.Children.Add(line); _libraryKeys.Add(buttons);
        }
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var tools = new List<Button>
        {
            PadKey("⇧", () => SetLibraryShift(!_libraryShift), 80), PadKey("Space", () => TypeLibrary(' '), 260), PadKey("⌫", DeleteLibrary, 80), PadKey("Done", CloseLibraryKeyboard, 150),
        };
        foreach (var tool in tools) bottom.Children.Add(tool);
        keys.Children.Add(bottom); _libraryKeys.Add(tools);
        _libraryKeyboard = new Border
        {
            Background = Brush("#F0121418"), CornerRadius = new(4), Padding = new(12), Width = 728, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new(142, 279, 0, 0), Child = keys, IsVisible = false,
        };
        host.Children.Add(_libraryKeyboard);
    }

    private void SetLibraryShift(bool on)
    {
        _libraryShift = on;
        foreach (var (key, character) in _libraryLetters) key.Content = (on && char.IsLetter(character) ? char.ToUpperInvariant(character) : character).ToString();
    }

    private void TypeLibrary(char character)
    {
        _libraryQuery += _libraryShift && char.IsLetter(character) ? char.ToUpperInvariant(character) : character;
        SetLibraryShift(false); PopulateLibrary(); ApplyLibraryLayout();
    }

    private void DeleteLibrary()
    {
        if (_libraryQuery.Length == 0) return;
        _libraryQuery = _libraryQuery[..^1]; PopulateLibrary(); ApplyLibraryLayout();
    }

    private void OpenLibrarySearch()
    {
        _librarySearching = true; ApplyLibraryLayout();
        Focus(_libraryKeys.ElementAtOrDefault(2)?.FirstOrDefault());
    }

    private void CloseLibraryKeyboard()
    {
        _librarySearching = false; ApplyLibraryLayout();
        Focus(_libraryTiles.FirstOrDefault() ?? _libraryCancel);
    }

    private void CancelLibrarySearch()
    {
        _libraryQuery = ""; _librarySearching = false; SetLibraryShift(false); PopulateLibrary(); ApplyLibraryLayout();
        Focus(_librarySearchButton);
    }

    /// <summary>Directional navigation for the Library page, including the search keyboard.</summary>
    private void NavigateLibrary(PadAction action)
    {
        var focus = FocusManager?.GetFocusedElement() as Button;
        if (_librarySearching)
        {
            if (action == PadAction.Back) { CancelLibrarySearch(); return; }
            if (action == PadAction.Previous) { DeleteLibrary(); return; }
            var y = _libraryKeys.FindIndex(row => focus is not null && row.Contains(focus));
            if (y < 0) { Focus(_libraryKeys.ElementAtOrDefault(2)?.FirstOrDefault()); return; }
            var x = _libraryKeys[y].IndexOf(focus!);
            if (action == PadAction.Accept) { focus!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); return; }
            if (action is PadAction.Left or PadAction.Right) Focus(_libraryKeys[y][Math.Clamp(x + (action == PadAction.Right ? 1 : -1), 0, _libraryKeys[y].Count - 1)]);
            else if (action is PadAction.Up or PadAction.Down)
            {
                var next = Math.Clamp(y + (action == PadAction.Down ? 1 : -1), 0, _libraryKeys.Count - 1);
                Focus(_libraryKeys[next][Math.Min(x, _libraryKeys[next].Count - 1)]);
            }
            return;
        }
        if (action == PadAction.Back) { OpenPage("home"); return; }
        if (action == PadAction.Accept) { focus?.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); return; }
        if (action == PadAction.Options) { if (focus is { Tag: int } tile) ShowLibraryMenu(tile); return; }
        if (action == PadAction.Settings) { if (focus?.Tag is int gameIndex) ShowSettings(_games[gameIndex]); return; }
        var active = _libraryQuery.Length > 0;
        var index = focus is null ? -1 : _libraryTiles.IndexOf(focus);
        if (index >= 0)
        {
            var row = index / LibraryColumns; var column = index % LibraryColumns; var count = _libraryTiles.Count;
            switch (action)
            {
                case PadAction.Left: Focus(column > 0 ? _libraryTiles[index - 1] : active ? _librarySortButton : row == 0 ? _librarySearchButton : _librarySortButton); break;
                case PadAction.Right: if (index + 1 < count && column < LibraryColumns - 1) Focus(_libraryTiles[index + 1]); break;
                case PadAction.Up: Focus(row > 0 ? _libraryTiles[index - LibraryColumns] : active ? _libraryCancel : _libraryInstalled); break;
                case PadAction.Down:
                    var next = index + LibraryColumns;
                    if (next >= count && row < (count - 1) / LibraryColumns) next = count - 1;
                    if (next < count) Focus(_libraryTiles[next]);
                    break;
            }
            return;
        }
        var first = _libraryTiles.FirstOrDefault();
        if (focus == _libraryInstalled) { if (action == PadAction.Down) Focus(first ?? _librarySearchButton); else if (action == PadAction.Up) OpenPage("home"); }
        else if (focus == _libraryCancel) { if (action == PadAction.Down) Focus(first); }
        else if (focus == _librarySearchButton) { if (action == PadAction.Up) Focus(_libraryInstalled); else if (action == PadAction.Down) Focus(_librarySortButton); else if (action == PadAction.Right) Focus(first); }
        else if (focus == _librarySortButton)
        {
            if (action == PadAction.Up) Focus(active ? _libraryCancel : _librarySearchButton);
            else if (action == PadAction.Down) { if (!active) Focus(_libraryAddButton); }
            else if (action == PadAction.Right) Focus(first);
        }
        else if (focus == _libraryAddButton) { if (action == PadAction.Up) Focus(_librarySortButton); else if (action == PadAction.Right) Focus(first); }
    }

    /// <summary>Opens a small menu card beside a control, like the console's Options menu.</summary>
    private void ShowLibraryPopup(Control anchor, (string Label, Action Action)[] items, double width = 330)
    {
        if (_modal is not null) return;
        _audio.Sounds.Request(UiSound.Open);
        _returnFocus = FocusManager?.GetFocusedElement() as Control ?? anchor; _modalRows.Clear(); _editor = null; _modalKey = null;
        var stack = new StackPanel { Spacing = 2 };
        foreach (var (label, action) in items)
        {
            var item = Button(label, action, "menuItem");
            item.MinHeight = 52; item.FontSize = 21; _modalRows.Add([item]); stack.Children.Add(item);
        }
        var origin = anchor.TranslatePoint(new Point(0, 0), _scene) ?? new Point(400, 300);
        var height = items.Length * 54 + 8;
        var x = origin.X + anchor.Bounds.Width + 10;
        if (x + width > 1560) x = origin.X - width - 10;
        var y = Math.Max(20, Math.Min(origin.Y, 880 - height));
        _modal = new Border
        {
            Background = Brush("#F21D1F25"), CornerRadius = new(8), Padding = new(3), Width = width, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new(x, y, 0, 0), Child = stack, RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative),
        };
        _modal.RenderTransform = TransformOperations.Parse("scale(.95)");
        _modal.Opacity = 0;
        _modal.Transitions = new() { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(170), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints();
        var shown = _modal;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { shown.Opacity = 1; shown.RenderTransform = TransformOperations.Parse("scale(1)"); }, Avalonia.Threading.DispatcherPriority.Background);
        Focus(_modalRows[0][0]);
    }

    private void ShowLibraryMenu(Button tile)
    {
        if (tile.Tag is int index) ShowGameOptions(index, tile);
    }

    /// <summary>The Options card for a game, shared by the Library and the Home page.</summary>
    private void ShowGameOptions(int index, Control anchor)
    {
        if (index < 0 || index >= _games.Count) return;
        var game = _games[index];
        var items = new List<(string, Action)>
        {
            ("Play", () => { CloseModal(); _selected = index; Launch(); }),
            ("Game settings", () => { CloseModal(); ShowSettings(game); }),
        };
        if (TrophyStore.Has(game)) items.Add(("Trophies", () => { CloseModal(); ShowTrophies(game); }));
        items.Add(("Information", () => { CloseModal(); ShowGameInformation(game); }));
        ShowLibraryPopup(anchor, items.ToArray());
    }

    private void ShowLibrarySortMenu() => ShowLibraryPopup(_librarySortButton!, new (string, Action)[]
    {
        ((_libraryDescending ? "    " : "✓  ") + "Name (A - Z)", () => { CloseModal(); _libraryDescending = false; PopulateLibrary(); Focus(_libraryTiles.FirstOrDefault() ?? _librarySortButton); }),
        ((_libraryDescending ? "✓  " : "    ") + "Name (Z - A)", () => { CloseModal(); _libraryDescending = true; PopulateLibrary(); Focus(_libraryTiles.FirstOrDefault() ?? _librarySortButton); }),
    }, 300);

    /// <summary>The console's Information page for a game: cover, title and a list of details.</summary>
    private void ShowGameInformation(Game game)
    {
        _audio.Sounds.Request(UiSound.Open);
        if (_modal is null) _returnFocus = FocusManager?.GetFocusedElement() as Control; else _scene.Children.Remove(_modal);
        _modalRows.Clear(); _editor = null; _modalKey = null;
        var layer = new Grid
        {
            Width = 1600, Height = 900,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(.3, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(.3, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#FF2A2D36"), 0), new GradientStop(Color.Parse("#FF0A0B0F"), 1) },
            },
        };
        var heading = Text("Information", 27, weight: FontWeight.Light); heading.HorizontalAlignment = HorizontalAlignment.Left; heading.VerticalAlignment = VerticalAlignment.Top; heading.Margin = new(77, 62, 0, 0);
        layer.Children.Add(heading);
        layer.Children.Add(new Border
        {
            Width = 294, Height = 294, CornerRadius = new(4), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(145, 160, 0, 0),
            Background = Brush("#253143"), Child = new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) },
        });
        var name = Text(game.Name, 36, weight: FontWeight.Light); name.HorizontalAlignment = HorizontalAlignment.Left; name.VerticalAlignment = VerticalAlignment.Top; name.Margin = new(524, 150, 0, 0);
        layer.Children.Add(name);
        var size = Text("Calculating…", 19, "#B5BCC8");
        var values = KytyBridge.Load(game.TitleId, game.Path);
        var details = new (string Label, Control Value)[]
        {
            ("Title ID", Text(game.TitleId.Length > 0 ? game.TitleId : "-", 19, "#B5BCC8")),
            ("Version", Text(game.Version.Length > 0 ? game.Version : "-", 19, "#B5BCC8")),
            ("Last update", Text(File.GetLastWriteTime(game.Path).ToString("d/MM/yyyy  h:mm tt", System.Globalization.CultureInfo.InvariantCulture), 19, "#B5BCC8")),
            ("Size", size),
            ("Installed in", Text(System.IO.Path.GetDirectoryName(game.Path) ?? game.Path, 19, "#B5BCC8")),
            ("Upscaling", Text(ChoiceLabel("upscaler", values["upscaler"]) + "  ·  " + ChoiceLabel("upscale_preset", values["upscale_preset"]), 19, "#B5BCC8")),
            ("Frame generation", Text(FrameGenerationSummary(values).Detail, 19, "#B5BCC8")),
            ("Screen & video", Text(values["resolution"] + "  ·  " + values["vblank"] + " Hz", 19, "#B5BCC8")),
        };
        var list = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 918, Margin = new(524, 236, 0, 0) };
        foreach (var (label, value) in details)
        {
            var row = new Grid { ColumnDefinitions = new("*,Auto"), Height = 60 };
            var left = Text(label, 21, weight: FontWeight.Light); left.VerticalAlignment = VerticalAlignment.Center;
            value.HorizontalAlignment = HorizontalAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 1); row.Children.Add(left); row.Children.Add(value);
            list.Children.Add(row); list.Children.Add(new Border { Height = 1, Background = Brush("#26FFFFFF") });
        }
        layer.Children.Add(list);
        _ = Task.Run(() =>
        {
            long total = 0;
            try
            {
                if (File.Exists(game.Path) && GameArchive.IsArchive(game.Path)) total = new FileInfo(game.Path).Length;
                else if (System.IO.Path.GetDirectoryName(game.Path) is { } folder) total = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var text = total <= 0 ? "-" : total >= 1L << 30 ? $"{total / (double)(1L << 30):0.0} GB" : $"{total / (double)(1L << 20):0.0} MB";
            Avalonia.Threading.Dispatcher.UIThread.Post(() => size.Text = text);
        });
        _modal = new Border { Child = layer, Opacity = 0, Transitions = Fade(200) };
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints();
        var shown = _modal; Avalonia.Threading.Dispatcher.UIThread.Post(() => shown.Opacity = 1, Avalonia.Threading.DispatcherPriority.Background);
    }
}
