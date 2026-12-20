using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private Game? _settingsGame;
    private readonly List<Button> _categories = [];
    private readonly List<Button> _rows = [];
    private readonly Dictionary<Button, Action<int>> _adjust = [];
    // A value row picked with A: Left / Right change it until A keeps it or B puts it back.
    private Button? _editRow;
    private string _editBefore = "", _editBeforeValue = "";
    private int _editNet;
    private ContentControl _settingsContent = new();
    private TextBlock _saveStatus = Text("", 16, "#9AA1AD");
    private Button? _scopeButton;
    private Dictionary<string, string> _values = [];
    private Dictionary<string, double> _gfxDraft = new(StringComparer.Ordinal);
    private string _gfxLoadedPath = "";
    private bool _gfxDirty;
    private bool _backToGlobal; // this game's settings were opened from the All games page: B goes back there
    private int _category;
    // The pages follow the desktop launcher: General, Graphics & display, Audio & controller, Network, Debug.
    // Cheats, patches and the developer settings keep their own pages.
    private readonly (string Id, string Title, string Symbol, string Description)[] _groups = [
        ("General", "General", "⚙", "User profile, notifications and compatibility options"),
        ("Display", "Graphics & Display", "◫", "Output, rendering and per-game graphics"),
        ("Upscaling", "Upscaling & Frame Generation", "↗", "Resolution scaling and frame generation"),
        ("Audio", "Audio & Controller", "♪", "Sound output and controller options"),
        ("Network", "Network", "◎", "Online and network options"),
        ("Cheats", "Cheats & Patches", "✧", "Cheats, game patches, mods and add-on content"),
        ("Performance", "Performance Profiles", "◇", "Emulator performance profile"),
        ("Debug", "Debug", "✱", "Logging, validation and capture tools"),
        ("Developer", "Advanced", "⌘", "Emulator backend, kernel and renderer options"),
        ("Launcher", "Appearance & Library", "◉", "Launcher theme, music and game folders"),
        ("About", "About", "ⓘ", "Credits and software licences") ];

    private static string CanonicalGroup(string group) => group switch
    {
        "Graphics" => "Display",
        "Frame Generation" => "Upscaling",
        "Runtime implementations" => "Performance",
        "BC-250 Renderer" or "GPU / Synchronization" or "Extra" => "Developer",
        "Patches / Advanced" => "Debug",
        "CPU / Controller" => "General",
        _ => group,
    };

    private static readonly string[] UpscalingOptions = ["upscaler", "upscale_preset", "upscale_output", "framegen", "fg_quality", "fg_game_upscaler", "fg_mode"];

    private void AddSection(StackPanel content, string title, params string[] ids)
    {
        content.Children.Add(Text(title, 26, "#C6DFFF", FontWeight.SemiBold));
        AddOptions(content, ids);
    }

    private void ReturnToSetting(string group, string? action = null)
    {
        ShowSettings(_settingsGame, group);
        Focus(_rows.FirstOrDefault(b => action is not null && Equals(b.Name, action)) ?? _rows.FirstOrDefault() ?? LeftFocus());
    }

    private Grid? _settingsHost;
    private Border? _settingsBar;
    private StackPanel _settingsHints = new() { Orientation = Orientation.Horizontal, Spacing = 36 };

    private void RefreshSettingsHints()
    {
        _settingsHints.Children.Clear();
        if (_editRow is not null) { FillHints(_settingsHints, ("lr", "Adjust"), ("accept", "Confirm"), ("back", "Cancel")); return; }
        if (HasUnsaved) FillHints(_settingsHints, ("dpad", "Navigate"), ("accept", _settingsLevel == 0 ? "Select" : "Change"), ("back", "Back"), ("library", "Save"), ("settings", "Discard"));
        else FillHints(_settingsHints, ("dpad", "Navigate"), ("accept", _settingsLevel == 0 ? "Select" : "Change"), ("back", "Back"));
    }

    /// <summary>Fills a hint bar. A role like "prev+next" draws two buttons for one action.</summary>
    private void FillHints(StackPanel panel, params (string Role, string Text)[] items)
    {
        foreach (var (role, text) in items)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in role.Split('+')) item.Children.Add(HintGlyph(part));
            var label = Text(text, 18, "#E6E9EF"); label.VerticalAlignment = VerticalAlignment.Center;
            item.Children.Add(label); panel.Children.Add(item);
        }
    }

    /// <summary>A controller button drawn as the console does, or a keycap when no controller is connected.</summary>
    private Control HintGlyph(string role)
    {
        if (!_pad.Connected)
        {
            var key = role switch { "dpad" => "↑ ↓ ← →", "lr" => "← →", "accept" => "Enter", "back" => "Esc", "library" => "F4", "settings" => "F3", "updown" => "↑ ↓", "left" => "←", "prev" => "Q", "next" => "E", "options" => "O", "menu" => "F10", _ => "?" };
            return new Border { CornerRadius = new(5), BorderThickness = new(1.5), BorderBrush = Brush("#AEB6C4"), Padding = new(8, 1), VerticalAlignment = VerticalAlignment.Center, Child = Text(key, 15, "#E6E9EF") };
        }
        if (role is "prev" or "next" or "options" or "menu")
        {
            var name = role switch { "prev" => _pad.PreviousLabel, "next" => _pad.NextLabel, "options" => _pad.OptionsLabel, _ => _pad.MenuLabel };
            return new Border { CornerRadius = new(14), BorderThickness = new(2), BorderBrush = Brush("#E6E9EF"), Padding = new(10, 1), MinWidth = 32, VerticalAlignment = VerticalAlignment.Center, Child = Text(name, 14, "#E6E9EF", FontWeight.SemiBold) };
        }
        if (role is "dpad" or "lr" or "updown" or "left")
        {
            var host = new Grid { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center };
            host.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M9,1 H17 V9 H25 V17 H17 V25 H9 V17 H1 V9 H9 Z"), Fill = Brush(role == "dpad" ? "#E6E9EF" : "#55E6E9EF") });
            if (role == "lr") host.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M1,9 H9 V17 H1 Z M17,9 H25 V17 H17 Z"), Fill = Brush("#E6E9EF") });
            return host;
        }
        var label = role switch { "accept" => _pad.AcceptLabel, "back" => _pad.BackLabel, "library" => _pad.LibraryLabel, _ => _pad.SettingsLabel };
        var glyph = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        var shape = label switch
        {
            "Cross" => "M9,9 L19,19 M19,9 L9,19", "Circle" => "M14,8 A6,6 0 1 0 14.01,8 Z",
            "Square" => "M9,9 H19 V19 H9 Z", "Triangle" => "M14,8 L20,19 H8 Z", _ => "",
        };
        if (shape.Length > 0)
        {
            glyph.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Stroke = Brush("#E6E9EF"), StrokeThickness = 2 });
            glyph.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(shape), Stroke = Brush("#E6E9EF"), StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round });
            return glyph;
        }
        var color = _pad.Family == PadFamily.Xbox
            ? label switch { "A" => "#7BC74D", "B" => "#E5533D", "X" => "#4A90E2", _ => "#F2B824" }
            : "#E6E9EF";
        glyph.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Stroke = Brush(color), StrokeThickness = 2 });
        var letter = Text(label, 15, color, FontWeight.SemiBold); letter.HorizontalAlignment = HorizontalAlignment.Center; letter.VerticalAlignment = VerticalAlignment.Center;
        glyph.Children.Add(letter);
        return glyph;
    }
    private long _scrollUntil;

    // Rows fade out under the title and above the bottom text instead of being covered by a dark band.
    private static IBrush RowFadeMask(bool top, bool bottom)
    {
        var stops = new GradientStops();
        if (top) { stops.Add(new GradientStop(Color.Parse("#00000000"), .15)); stops.Add(new GradientStop(Color.Parse("#FF000000"), .26)); }
        else stops.Add(new GradientStop(Color.Parse("#FF000000"), 0));
        if (bottom) { stops.Add(new GradientStop(Color.Parse("#FF000000"), .76)); stops.Add(new GradientStop(Color.Parse("#00000000"), .87)); }
        else stops.Add(new GradientStop(Color.Parse("#FF000000"), 1));
        return new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = stops };
    }
    private Control? _maskedTarget; private int _maskKey = -1;

    /// <summary>The thin scroll line at the right of the list, drawn only while the pad or keyboard is moving through it.</summary>
    private void UpdateSettingsBar()
    {
        if (_settingsBar is null) return;
        var scroller = _settingsLevel == 0 ? _settingsList : _settingsContent.Content as ScrollViewer;
        if (scroller is null) { _settingsBar.Opacity = 0; return; }
        // The fade under the title belongs to rows that are actually cropped; a list resting at the top shows its first row in full.
        var cropped = scroller.Offset.Y > 1;
        Control maskTarget = _settingsLevel == 0 ? _settingsList : _settingsContent;
        const bool more = false; // rows keep running under the bottom hints, as on the console; only the top edge fades
        var key = (cropped ? 1 : 0) | (more ? 2 : 0);
        if (!ReferenceEquals(_maskedTarget, maskTarget) || key != _maskKey)
        {
            if (_maskedTarget is not null && !ReferenceEquals(_maskedTarget, maskTarget)) _maskedTarget.OpacityMask = null;
            maskTarget.OpacityMask = key == 0 ? null : RowFadeMask(cropped, more);
            _maskedTarget = maskTarget; _maskKey = key;
        }
        var extent = scroller.Extent.Height; var viewport = scroller.Viewport.Height;
        if (viewport <= 0 || extent <= viewport + 1) { _settingsBar.Opacity = 0; return; }
        const double top = 150, track = 720;
        var height = Math.Max(48, track * viewport / extent);
        var y = top + (track - height) * Math.Clamp(scroller.Offset.Y / (extent - viewport), 0, 1);
        _settingsBar.Height = height;
        _settingsBar.Margin = new Thickness(_settingsLevel == 1 && _subs.Count > 0 ? 1470 : 1358, y, 0, 0);
        _settingsBar.Opacity = Environment.TickCount64 < _scrollUntil ? 1 : 0;
    }
    private Avalonia.Threading.DispatcherTimer? _settingsScrollTimer;

    /// <summary>Focus must not make the scroll viewer jump by itself: the page scrolls through its own eased animation instead.</summary>
    private void HookSettingsRow(Button row)
    {
        NoAutoScroll(row);
        row.GotFocus += (_, _) => ScrollSettingsTo(row);
    }

    /// <summary>Keeps the focused row inside the visible band, scrolling only as far as needed.</summary>
    private void ScrollSettingsTo(Button row)
    {
        var scroll = _settingsLevel == 0 ? _settingsList : _settingsContent.Content as ScrollViewer;
        if (scroll is null || scroll.Content is not Control content) return;
        // Right after a page is built it has not been measured yet: try again once the layout exists, so the first focus still scrolls.
        if (scroll.Viewport.Height <= 0) { Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (row.IsFocused) ScrollSettingsTo(row); }, Avalonia.Threading.DispatcherPriority.Loaded); return; }
        var local = row.TranslatePoint(new Point(0, 0), content)?.Y;
        if (local is null) return;
        var top = local.Value + content.Margin.Top;
        var height = row.Bounds.Height; var offset = scroll.Offset.Y;
        // The footer (hints and the page subtitle) covers the bottom of the screen, so a row counts as visible only above it.
        const double bandTop = 200; var bandBottom = Math.Min(780, scroll.Viewport.Height - 110);
        var target = offset;
        if (top - offset < bandTop) target = top - bandTop;
        else if (top + height - offset > bandBottom) target = top + height - bandBottom;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        target = Math.Clamp(target, 0, max);
        // The first row brings the whole top of the page back, the note above it included; the last row brings the very end.
        var rowsHere = _settingsLevel == 0 ? _categories.Cast<Button>().ToList() : _rows.Cast<Button>().ToList();
        if (ReferenceEquals(row, rowsHere.FirstOrDefault()) || target < 140) target = 0;
        else if (ReferenceEquals(row, rowsHere.LastOrDefault())) target = max;
        if (Math.Abs(target - offset) < 1) return;
        _settingsScrollTimer?.Stop();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var distance = target - scroll.Offset.Y;
            if (Math.Abs(distance) < 1) { scroll.Offset = new Vector(0, target); timer.Stop(); return; }
            scroll.Offset = new Vector(0, scroll.Offset.Y + distance * .3);
        };
        _settingsScrollTimer = timer; timer.Start();
    }

    private int _settingsLevel;           // 0 = the list of settings, 1 = one page of it
    private int _section;                 // the entry picked in the page's left-hand list
    private int _subsPage = -1;
    private readonly List<Button> _subs = [];
    private StackPanel _subHost = new();
    private ScrollViewer _settingsList = new();
    private ScrollViewer _subScroll = new();
    private Border _subDivider = new();
    private TextBlock _settingsTitle = Text("Settings", 36, weight: FontWeight.Light);
    private TextBlock _settingsSub = Text("", 16, "#9AA1AD");

    /// <summary>Where Left / Back lead from the rows: the page's own list, or the settings list.</summary>
    private Control? LeftFocus() => _settingsLevel == 1
        ? _subs.Count > 0 ? _subs[Math.Clamp(_section, 0, _subs.Count - 1)] : _scopeButton
        : _categories[_category];

    private void ShowSettings(Game? game, string? group = null, bool keepCategory = false)
    {
        if (HasUnsaved && _modal is null && ScopeOf(game) != _pendingScope)
        {
            GuardUnsaved(() => ShowSettings(game, group));
            return;
        }
        _audio.Sounds.Request(UiSound.Open);
        _settingsContent = new();
        _saveStatus = Text("", 16, "#9AA1AD");
        _page = "settings"; _settingsGame = game; _backdrop.Opacity = .12;
        // Opening the list always starts at the top; the last used category is not remembered.
        _category = group is null ? (keepCategory ? _category : 0) : Math.Max(0, Array.FindIndex(_groups, g => g.Id == CanonicalGroup(group)));
        _settingsLevel = group is null ? 0 : 1; _section = 0; _subsPage = -1;
        _profileInspection = null; _developerCategory = null; _developerSearch = "";
        _values = LoadValues();
        _superkekaVariant = ImplementationSettings.Base(_values) == "superkeka-dev" ? "dev" : "main";
        _categories.Clear(); _subs.Clear();
        if (_settingsHost is not null) { _scene.Children.Remove(_settingsHost); _settingsHost = null; }
        else RemoveHomeHost();
        var page = new Grid { Width = 1600, Height = 900 };
        page.Children.Add(new Border { IsHitTestVisible = false, Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#FF25272D"), 0), new GradientStop(Color.Parse("#FF15171B"), .55), new GradientStop(Color.Parse("#FF0D0F12"), 1) },
        } });
        page.Children.Add(new Border { IsHitTestVisible = false, Background = new RadialGradientBrush
        {
            Center = new RelativePoint(.16, 0, RelativeUnit.Relative), GradientOrigin = new RelativePoint(.16, 0, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(.5, RelativeUnit.Relative), RadiusY = new RelativeScalar(.85, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#4DD2BBA3"), 0), new GradientStop(Color.Parse("#00D2BBA3"), 1) },
        } });
        page.Children.Add(new Border { IsHitTestVisible = false, Background = new RadialGradientBrush
        {
            Center = new RelativePoint(.08, 1, RelativeUnit.Relative), GradientOrigin = new RelativePoint(.08, 1, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(.6, RelativeUnit.Relative), RadiusY = new RelativeScalar(.4, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#40A5ABB5"), 0), new GradientStop(Color.Parse("#00A5ABB5"), 1) },
        } });
        _settingsTitle = Text("Settings", 36, weight: FontWeight.Light);
        _settingsTitle.HorizontalAlignment = HorizontalAlignment.Left; _settingsTitle.VerticalAlignment = VerticalAlignment.Top; _settingsTitle.Margin = new(80, 60, 0, 0);
        _settingsSub = Text("", 16, "#9AA1AD");
        _settingsSub.HorizontalAlignment = HorizontalAlignment.Left; _settingsSub.VerticalAlignment = VerticalAlignment.Bottom; _settingsSub.Margin = new(80, 0, 0, 84);
        page.Children.Add(_settingsTitle);
        var scope = Button(game is null ? "Game Settings" : "Default Settings", () => { _backToGlobal = false; ShowSettings(game is null ? Selected : null, _settingsLevel == 1 ? _groups[_category].Id : null); if (_page == "settings") Focus(_scopeButton); });
        _scopeButton = scope;
        scope.IsEnabled = game is not null || Selected is not null;
        scope.HorizontalAlignment = HorizontalAlignment.Right; scope.VerticalAlignment = VerticalAlignment.Top; scope.Margin = new(0, 56, 80, 0);
        scope.MinHeight = 46; scope.FontSize = 17; scope.Padding = new(20, 6);
        var navigation = new StackPanel { Margin = new(0, 152, 0, 130) };
        for (var i = 0; i < _groups.Length; i++)
        {
            var index = i;
            var button = Button("", () => EnterCategory(index), "psRow");
            var row = new Grid { ColumnDefinitions = new("82,*") };
            var icon = Text(_groups[i].Symbol, 30, "#E6E9EF"); icon.VerticalAlignment = VerticalAlignment.Center; icon.HorizontalAlignment = HorizontalAlignment.Center;
            var label = Text(_groups[i].Title, 25); label.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(label, 1);
            var line = new Border { Height = 1, Background = Brush("#1FFFFFFF"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, -1) }; Grid.SetColumn(line, 1);
            row.Children.Add(icon); row.Children.Add(label); row.Children.Add(line);
            button.Content = row; button.VerticalContentAlignment = VerticalAlignment.Stretch;
            Avalonia.Automation.AutomationProperties.SetName(button, _groups[i].Title);
            HookSettingsRow(button);
            _categories.Add(button); navigation.Children.Add(button);
        }
        _settingsList = new ScrollViewer { Content = navigation, Margin = new(248, 0, 248, 0), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
        _subHost = new StackPanel();
        _subScroll = new ScrollViewer { Content = _subHost, Margin = new(137, 150, 0, 100), Width = 334, HorizontalAlignment = HorizontalAlignment.Left, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
        _subDivider = new Border { Width = 1, Background = Brush("#33FFFFFF"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(476, 160, 0, 120), IsHitTestVisible = false };
        _settingsBar = new Border { Width = 3, CornerRadius = new(2), Background = Brush("#B3FFFFFF"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Opacity = 0, Transitions = Fade(200) };
        page.Children.Add(_settingsList); page.Children.Add(_subScroll); page.Children.Add(_subDivider); page.Children.Add(_settingsContent); page.Children.Add(_settingsBar);
        page.Children.Add(scope);
        // A solid fade under the bottom text, drawn above the rows but below the text, so the rows never show through it.
        _footerShade = new Border { IsHitTestVisible = false, Opacity = 0, Height = 180, VerticalAlignment = VerticalAlignment.Bottom, Transitions = Fade(260), Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#000B0C0F"), 0), new GradientStop(Color.Parse("#800B0C0F"), .4), new GradientStop(Color.Parse("#CC0B0C0F"), .7), new GradientStop(Color.Parse("#D90B0C0F"), 1) },
        } };
        page.Children.Add(_footerShade); page.Children.Add(_settingsSub);
        _saveStatus.HorizontalAlignment = HorizontalAlignment.Right; _saveStatus.TextAlignment = TextAlignment.Right; _saveStatus.VerticalAlignment = VerticalAlignment.Bottom; _saveStatus.Margin = new(0, 0, 80, 84);
        page.Children.Add(_saveStatus);
        _settingsHints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36 };
        _settingsHints.HorizontalAlignment = HorizontalAlignment.Left; _settingsHints.VerticalAlignment = VerticalAlignment.Bottom; _settingsHints.Margin = new(80, 0, 0, 40);
        _settingsHints.Transitions = Fade(); _settingsSub.Transitions = Fade(); _saveStatus.Transitions = Fade();
        page.Children.Add(_settingsHints); RefreshSettingsHints();
        _hintsUntil = Environment.TickCount64 + 4000;
        _settingsHost = page; _body.Content = null;
        var hostAt = _layoutGrid is null ? -1 : _scene.Children.IndexOf(_layoutGrid);
        if (hostAt >= 0) _scene.Children.Insert(hostAt, page); else _scene.Children.Add(page);
        SetCategory(_category);
        Focus(_settingsLevel == 0 ? _categories[_category] : _subs.Count > 0 ? _subs[0] : _rows.FirstOrDefault() ?? _scopeButton);
        SetActiveTab(2);
        ShowUnsavedStatus();
        UpdateHints();
    }

    private void EnterCategory(int index)
    {
        _settingsLevel = 1; _section = 0; _subsPage = -1;
        _profileInspection = null; _developerCategory = null; _developerSearch = "";
        _category = Math.Clamp(index, 0, _groups.Length - 1);
        SetCategory(_category);
        Focus(_subs.Count > 0 ? _subs[0] : _rows.FirstOrDefault() ?? _scopeButton);
    }

    private void ShowSettingsList()
    {
        _settingsLevel = 0;
        ApplySettingsLevel();
        UpdateHints();
        Focus(_categories[_category]);
        var returned = _categories[_category];
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollSettingsTo(returned), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void SetSection(int index)
    {
        if (index == _section) return;
        _section = index;
        SetCategory(_category);
    }

    private void ApplySettingsLevel()
    {
        var list = _settingsLevel == 0;
        _settingsList.IsVisible = list;
        _subScroll.IsVisible = !list && _subs.Count > 0;
        _subDivider.IsVisible = _subScroll.IsVisible;
        _settingsContent.IsVisible = !list;
        _settingsTitle.Text = list ? "Settings" : _groups[_category].Title;
        _settingsSub.Text = list
            ? (_settingsGame is null ? "Default settings for all games" : _settingsGame.Name + "  ·  Game-specific settings")
            : _groups[_category].Description;
        _settingsContent.Margin = _subs.Count > 0 ? new Thickness(560, 0, 150, 0) : new Thickness(248, 0, 248, 0);
    }

    private void SetCategory(int index)
    {
        // Some settings rebuild the page when they change. An edit in progress carries over to the same row of the new page.
        var editIndex = _editRow is null ? -1 : _rows.IndexOf(_editRow);
        var samePage  = Math.Clamp(index, 0, _groups.Length - 1) == _category;
        // The rebuilt page starts at the top. Keep where it was, or every change would flash the list from the top back down.
        double? keepOffset = samePage && _settingsLevel == 1 && _settingsContent.Content is ScrollViewer before && before.Offset.Y > 0 ? before.Offset.Y : null;
        _settingsScrollTimer?.Stop();
        BuildCategory(index);
        if (keepOffset is { } keep && _settingsContent.Content is ScrollViewer after) KeepScrollOffset(after, keep);
        ShowUnsavedStatus();
        if (editIndex >= 0 && samePage && editIndex < _rows.Count && _adjust.ContainsKey(_rows[editIndex]))
        {
            _editRow = _rows[editIndex]; _editRow.Classes.Add("editing");
        }
        UpdateHints();
    }

    private (string Title, Action<StackPanel> Build) Section(string title, Action<StackPanel> build) => (title, build);

    /// <summary>Puts a freshly built page back at its old scroll position as soon as it has been laid out.</summary>
    private static void KeepScrollOffset(ScrollViewer scroll, double offset)
    {
        void Restore(object? sender, EventArgs e)
        {
            if (scroll.Viewport.Height <= 0 || scroll.Extent.Height <= 0) return;
            scroll.LayoutUpdated -= Restore;
            scroll.Offset = new Vector(0, Math.Clamp(offset, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
        }
        scroll.LayoutUpdated += Restore;
    }

    /// <summary>The entries of a page's left-hand list. A page with a single entry shows no list.</summary>
    private (string Title, Action<StackPanel> Build)[] SectionsOf(string id)
    {
        var legacy = _values.GetValueOrDefault(ImplementationSettings.Backend, ImplementationSettings.Consolidated) == ImplementationSettings.Consolidated &&
                     _values.GetValueOrDefault(ImplementationSettings.LegacyRenderer) == "fast";
        switch (id)
        {
            case "General":
                return [Section("User Profile", c => AddOptions(c, ["user", "userId", "language"])),
                        Section("Notifications", c => AddOptions(c, ["noTrophy", "trophySeconds"])),
                        Section("General", c => AddOptions(c, ["fullscreen", "hideCursor", "overlay", "nosplash"])),
                        Section("Compatibility", c => AddOptions(c, ["amd", "playgo", "vr"]))];
            case "Display":
                return [Section("Display Output", c => AddOptions(c, ["resolution", "present", "vblank", "gpu", "hdr"])),
                        Section("Rendering", c =>
                        {
                            AddOptions(c, ["tessellation", "nativeRt"]);
                            if (legacy) AddOptions(c, ["shaderopt", "readbackLinear", "readbackTiled", "rawsync"]);
                        }),
                        Section("Game Graphics", AddGameGraphics)];
            case "Upscaling":
                return [Section("Upscaling", c =>
                {
                    c.Children.Add(Note(UpscalerProfiles.Describe(_settingsGame)));
                    AddOptions(c, UpscalingOptions);
                    if ((_settingsGame is null || GameRuntimeTuning.SupportsVersion(_settingsGame.TitleId, _settingsGame.Version)) &&
                        _values.GetValueOrDefault(ImplementationSettings.Backend) == ImplementationSettings.Consolidated &&
                        _values.GetValueOrDefault(ImplementationSettings.LegacyRenderer) != "fast")
                    {
                        _runtimeTuningHost = new StackPanel { Spacing = 10 };
                        AddRuntimeTuning(_runtimeTuningHost, _settingsGame);
                        c.Children.Add(_runtimeTuningHost);
                    }
                })];
            case "Audio":
                return [Section("Interface Sounds", AddAudioSettings),
                        Section("Controller", c => AddOptions(c, ["mic", "volume", "vibration", "lightbar", "keyboard", "keymap"]))];
            case "Network":
                return [Section("Network", c => AddOptions(c, ["network"]))];
            case "Cheats":
                return _settingsGame is null
                    ? [Section("Cheats", AddCheats)]
                    : [Section("Cheats", AddCheats), Section("Patches", AddPatchPaths), Section("Mods", AddMods)];
            case "Performance": return [Section("Performance", AddPerformanceProfiles)];
            case "Debug":
                return [Section("Debugging", c => AddOptions(c, ["validation", "shaderValidate", "gpuAssist", "commandDump", "debugDump", "profile", "spirvPrint", "renderdoc"])),
                        Section("Log Output", c => AddOptions(c, ["shaderlog", "shaderFolder", "printf", "printfFolder", "bufferFolder"]))];
            case "Developer": return [Section("Advanced", AddDeveloperSettings)];
            case "Launcher": return [Section("Appearance", AddLauncherSettings)];
            default: return [Section("About", AddAbout)];
        }
    }

    private void BuildCategory(int index)
    {
        var next = Math.Clamp(index, 0, _groups.Length - 1);
        if (next != _category)
        {
            _profileInspection = null; _developerCategory = null; _developerSearch = ""; _section = 0; _subsPage = -1;
            _saveStatus.Text = ""; // a page's own note (such as the audio one) must not follow you to another page
        }
        _category = next;
        _rows.Clear(); _adjust.Clear(); _profileGridActions.Clear(); _runtimeTuningHost = null; _editRow = null;
        var sections = SectionsOf(_groups[_category].Id);
        _section = Math.Clamp(_section, 0, sections.Length - 1);
        if (_subsPage != _category)
        {
            _subHost.Children.Clear(); _subs.Clear(); _subsPage = _category;
            if (sections.Length > 1)
                for (var i = 0; i < sections.Length; i++)
                {
                    var section = i;
                    var button = Button(sections[i].Title, () => { SetSection(section); Focus(_rows.FirstOrDefault()); }, "psSub");
                    button.Content = new TextBlock { Text = sections[i].Title, FontSize = 21, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                    button.VerticalContentAlignment = VerticalAlignment.Center;
                    _subs.Add(button); _subHost.Children.Add(button);
                }
        }
        for (var i = 0; i < _subs.Count; i++) _subs[i].Classes.Set("active", i == _section);
        var content = new StackPanel { Margin = new(0, 152, 12, 130) };
        sections[_section].Build(content);
        foreach (var rowButton in _rows) HookSettingsRow(rowButton);
        ApplySettingsLevel();
        _settingsContent.Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
    }

    private void AddOptions(StackPanel content, IEnumerable<string> ids, bool advanced = false)
    {
        foreach (var id in ids)
        {
            var option = KytyBridge.Options.First(o => o.Id == id);
            var description = Describe(id);
            if (advanced)
            {
                var variable = option.Flag ?? (option.IsEnvironment ? option.Id : "");
                var summary = "Default  " + ChoiceLabel(id, option.Default);
                if (option.Choices is { } choices) summary += "   ·   Values  " + string.Join(" / ", choices.Select(v => ChoiceLabel(id, v)));
                description = string.Join("\n", new[] { description, variable, summary }.Where(s => s.Length > 0));
            }
            var value = _values.GetValueOrDefault(id, option.Default);
            var row = Setting(option.Label, ChoiceLabel(id, value), description);
            if (option.Choices is { Length: > 0 } options)
            {
                void Adjust(int direction)
                {
                    using var operation = _audio.Sounds.Operation();
                    var current = _values.GetValueOrDefault(id, option.Default);
                    var index = Array.IndexOf(options, current);
                    var next = options[(Math.Max(0, index) + direction + options.Length) % options.Length];
                    if (!SaveValue(id, next)) return;
                    UpdateRowValue(row, ChoiceLabel(id, next));
                    _audio.Sounds.Request(option.Boolean || options.Length == 2 && options.All(c => c is "0" or "1")
                        ? next == "1" ? UiSound.Enable : UiSound.Disable : UiSound.Confirm);
                }
                _adjust[row] = Adjust; row.Click += (_, _) => Adjust(1);
            }
            else row.Click += (_, _) => EditOption(id, option.Label);
            content.Children.Add(row);
        }
    }

    private static Border Note(string message) => new() { Background = Brush("#162B40"), CornerRadius = new(8), Padding = new(20, 16), Margin = new(0, 0, 0, 9), Child = Text(message, 16, "#BED9F4") };

    private Button Setting(string title, string value, string description = "", bool interactive = true)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 24, MinHeight = 66 };
        var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 8) };
        labels.Children.Add(Text(title, 22));
        if (description.Length > 0) labels.Children.Add(Text(description, 14, "#8F98A6"));
        grid.Children.Add(labels);
        var state = Text(value, 19, "#AEB6C4");
        state.TextAlignment = TextAlignment.Right; state.VerticalAlignment = VerticalAlignment.Center; state.MaxWidth = 520; state.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(state, 1); grid.Children.Add(state);
        if (interactive && value is "On" or "Off")
        {
            var pill = TogglePill(value == "On"); Grid.SetColumn(pill, 1); grid.Children.Add(pill);
            state.IsVisible = false; state.Tag = pill;
        }
        var line = new Border { Height = 1, Background = Brush("#1FFFFFFF"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, -1) }; Grid.SetColumnSpan(line, 2); grid.Children.Add(line);
        var row = Button("", () => { }, "setting");
        if (!interactive) row.Classes.Add("readOnly");
        row.Content = grid; row.Tag = state; row.VerticalContentAlignment = VerticalAlignment.Stretch;
        Avalonia.Automation.AutomationProperties.SetName(row, title);
        _rows.Add(row); return row;
    }

    private static Border TogglePill(bool on)
    {
        var knob = new Border { Width = 22, Height = 22, CornerRadius = new(11), VerticalAlignment = VerticalAlignment.Center, Margin = new(3, 0) };
        var pill = new Border { Width = 50, Height = 28, CornerRadius = new(14), Child = knob, VerticalAlignment = VerticalAlignment.Center };
        SetPill(pill, on); return pill;
    }

    private static void SetPill(Border pill, bool on)
    {
        pill.Background = Brush(on ? "#80858F" : "#383C44");
        if (pill.Child is Border knob) { knob.Background = Brush(on ? "#FFFFFF" : "#B6BBC5"); knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left; }
    }

    private static void UpdateRowValue(Button row, string value)
    {
        if (row.Tag is not TextBlock text) return;
        text.Text = value;
        if (text.Tag is Border pill)
        {
            var onOff = value is "On" or "Off";
            pill.IsVisible = onOff; text.IsVisible = !onOff;
            if (onOff) SetPill(pill, value == "On");
        }
    }

    // Changes are staged in memory and written only when the player saves them (X / F4). The self-tests keep the old write-through.
    private readonly List<(Action<Dictionary<string, string>> Update, string? MenuSetting)> _pending = [];
    private string _pendingScope = "";
    private readonly bool _stageChanges = Environment.GetEnvironmentVariable("KYTYPS5_UI_SMOKE_DIR") is null &&
                                          Environment.GetEnvironmentVariable("KYTYPS5_POINTER_TEST_DIR") is null;

    private static string ScopeOf(Game? game) => (game?.TitleId ?? "") + "|" + (game?.Path ?? "");

    private bool HasUnsaved => _pending.Count > 0;

    /// <summary>The stored profile with every staged change applied on top.</summary>
    private Dictionary<string, string> LoadValues()
    {
        var values = KytyBridge.Load(_settingsGame?.TitleId, _settingsGame?.Path);
        if (_pending.Count > 0 && _pendingScope == ScopeOf(_settingsGame)) foreach (var (update, _) in _pending) update(values);
        return values;
    }

    private int UnsavedCount()
    {
        if (_pending.Count == 0) return 0;
        var stored = KytyBridge.Load(_settingsGame?.TitleId, _settingsGame?.Path);
        var staged = LoadValues();
        return staged.Keys.Union(stored.Keys).Count(k => stored.GetValueOrDefault(k) != staged.GetValueOrDefault(k));
    }

    private void ShowUnsavedStatus()
    {
        if (!HasUnsaved) return;
        var count = UnsavedCount();
        _saveStatus.Text = "Unsaved changes";
    }

    /// <summary>Records a change to the profile. It is written to disk only by SavePending.</summary>
    private bool Commit(Action<Dictionary<string, string>> update, string? menuSetting = null)
    {
        try
        {
            if (_stageChanges)
            {
                if (_pending.Count == 0) _pendingScope = ScopeOf(_settingsGame);
                _pending.Add((update, menuSetting));
                _values = LoadValues();
                if (UnsavedCount() == 0) _pending.Clear(); // changed back to what is stored: nothing left to save
                if (HasUnsaved) ShowUnsavedStatus(); else _saveStatus.Text = "Settings unchanged";
            }
            else
            {
                KytyBridge.UpdateProfile(_settingsGame?.TitleId, _settingsGame?.Path, update, clearMenuPreferences: false, menuSetting: menuSetting);
                _values = KytyBridge.Load(_settingsGame?.TitleId, _settingsGame?.Path);
                _saveStatus.Text = "Settings saved  ·  Applies on next launch";
            }
            UpdateHints();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Message("Could not save setting", e.Message); return false;
        }
    }

    private bool SavePending()
    {
        if (!HasUnsaved) { _saveStatus.Text = "Nothing to save"; return true; }
        var count = UnsavedCount();
        try
        {
            foreach (var (update, menuSetting) in _pending)
                KytyBridge.UpdateProfile(_settingsGame?.TitleId, _settingsGame?.Path, update, clearMenuPreferences: false, menuSetting: menuSetting);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Message("Could not save settings", e.Message); return false;
        }
        _pending.Clear();
        _values = LoadValues();
        _saveStatus.Text = "Settings saved  ·  Applies on next launch";
        _audio.Sounds.Request(UiSound.Confirm);
        UpdateHints();
        return true;
    }

    private void DiscardPending()
    {
        if (!HasUnsaved) return;
        _pending.Clear();
        _values = LoadValues();
        _saveStatus.Text = "Changes discarded";
        _audio.Sounds.Request(UiSound.Back);
        UpdateHints();
    }

    private void AskDiscard()
    {
        if (!HasUnsaved) { _saveStatus.Text = "Nothing to discard"; return; }
        var count = UnsavedCount();
        Confirm("Discard Changes?", "Your unsaved changes will be lost.", "Discard", () => RefreshSettingsAfter(DiscardPending));
    }

    private void RefreshSettingsAfter(Action change)
    {
        change();
        if (_page == "settings") RefreshSettingsFocus();
    }

    /// <summary>Runs the action straight away, or after the player has chosen what to do with their unsaved changes.</summary>
    private void GuardUnsaved(Action proceed)
    {
        if (!HasUnsaved || _modal is not null) { proceed(); return; }
        var count = UnsavedCount();
        var stack = BeginDialog("Unsaved Changes", "You have unsaved changes. Save them before leaving?");
        ModalButtons(stack, ("Keep Editing", CloseModal),
            ("Discard", () => { CloseModal(); DiscardPending(); proceed(); }),
            ("Save", () => { CloseModal(); if (SavePending()) proceed(); }));
        Focus(_modalRows[0][0]);
    }

    private bool SaveValue(string key, string value) =>
        Commit(values => values[key] = value, key is "upscaler" or "framegen" ? key : null);

    private void EditOption(string id, string title)
    {
        void Apply(string value) { SaveValue(id, value); SetCategory(_category); Focus(_rows.FirstOrDefault()); }
        if (id is "patch" or "addcont" or "shaderFolder" or "bufferFolder" or "printfFolder")
        {
            // Paths are chosen in the same folder browser as Add Games, not typed on the on-screen keyboard.
            var current = _values.GetValueOrDefault(id, "");
            var start = Directory.Exists(current) ? current : System.IO.Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = id == "patch" && Directory.Exists(KytyBridge.PatchWriteRoot()) ? KytyBridge.PatchWriteRoot()
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            BrowseFolder(start, Apply, files: true);
            return;
        }
        EditText(title, _values.GetValueOrDefault(id, ""), Apply, id is "keymap" or "extraArguments" or "extraEnvironment");
    }

    /// <summary>Patches: the path override, the DLC folder, and which patch file is actually in use.</summary>
    private void AddPatchPaths(StackPanel content)
    {
        AddOptions(content, ["patch", "addcont"]);
        var inUse = _values.GetValueOrDefault("patchFile", "");
        var chosen = _values.GetValueOrDefault("patch", "");
        content.Children.Add(Setting("Patch file in use", inUse.Length > 0 ? inUse : "None",
            chosen.Length > 0 && chosen != inUse
                ? "The path above is not usable for this game, so the matching file in " + KytyBridge.PatchWriteRoot() + " is used instead."
                : "Looked up by the game's title ID and version in " + KytyBridge.PatchWriteRoot() + " unless a path is set above.", interactive: false));
        if (chosen.Length > 0)
        {
            var clear = Setting("Use the patches folder", "Clear path", "Forget the path above and look in " + KytyBridge.PatchWriteRoot() + " again.");
            clear.Click += (_, _) => { SaveValue("patch", ""); SetCategory(_category); Focus(_rows.FirstOrDefault()); };
            content.Children.Add(clear);
        }
    }

    private void AddGameGraphics(StackPanel content)
    {
        if (_settingsGame is null)
        {
            if (Selected is { } selected)
            {
                content.Children.Add(Note("Game graphics settings are independent per title and executable version. Open the selected game's profile below."));
                var manage = Setting(selected.Name, "Open game graphics", selected.TitleId + "  /  " + selected.Version);
                manage.Click += (_, _) => ShowSettings(selected, "Graphics");
                content.Children.Add(manage);
            }
            else
            {
                content.Children.Add(Note("Select a game in your library to configure its independent graphics settings."));
            }
            return;
        }

        var profile = GameGraphicsSettings.FindProfile(_settingsGame.TitleId, _settingsGame.Version);
        if (profile is null)
        {
            var titleMatch = GameGraphicsSettings.FindProfileForTitle(_settingsGame.TitleId);
            var msg = titleMatch is not null
                ? $"Installed {_settingsGame.Name} ({_settingsGame.TitleId}) is version {_settingsGame.Version}; verified graphics settings require version {titleMatch.Version}. No unverified controls are exposed."
                : $"No verified graphics settings profile exists for {_settingsGame.Name} ({_settingsGame.TitleId} {_settingsGame.Version}).";
            content.Children.Add(Note(msg));
            return;
        }

        var configPath = GameGraphicsSettings.ConfigPath(_settingsGame.TitleId, _settingsGame.Path);
        if (!string.Equals(_gfxLoadedPath, configPath, StringComparison.Ordinal))
        {
            _gfxDraft = GameGraphicsSettings.LoadOverrides(profile, configPath);
            _gfxLoadedPath = configPath;
            _gfxDirty = false;
        }

        var runtimeStatus = GameGraphicsSettings.LoadRuntimeStatus(profile, configPath);
        var conflicts = GameGraphicsSettings.DetectConflicts(profile, _values.GetValueOrDefault("patchFile"));
        var hasLastWorking = File.Exists(GameGraphicsSettings.LastWorkingPath(configPath));
        var hasPendingRestart = profile.Settings.Any(def =>
            def.ApplyMode != GraphicsApplyMode.Live &&
            (_gfxDraft.ContainsKey(def.Id) ||
             (runtimeStatus?.Settings.TryGetValue(def.Id, out var rs) == true && rs.PendingRestart)));

        var headerText = $"{profile.GameName}  ·  {profile.TitleId}  ·  v{profile.Version}  —  " +
                         $"Shared with the in-game PS menu ({profile.Settings.Count} verified settings). " +
                         "Live settings apply in-game on the next frame boundary; Restart settings apply on game launch.";
        content.Children.Add(Note(headerText));

        if (hasPendingRestart)
        {
            content.Children.Add(new Border
            {
                Background = Brush("#3D2B12"),
                CornerRadius = new(8),
                Padding = new(18, 12),
                Margin = new(0, 0, 0, 8),
                Child = Text("PENDING RESTART: One or more Restart-required graphics settings are modified and will take effect on the next game launch.", 15, "#FFD27D"),
            });
        }

        var summaryNote = !string.IsNullOrEmpty(conflicts.Summary) ? conflicts.Summary : runtimeStatus?.ConflictSummary ?? "";
        if (!string.IsNullOrEmpty(summaryNote))
        {
            content.Children.Add(new Border
            {
                Background = Brush("#2A2438"),
                CornerRadius = new(8),
                Padding = new(18, 12),
                Margin = new(0, 0, 0, 8),
                Child = Text(summaryNote, 15, "#D9C7FF"),
            });
        }

        Action refreshActions = () => { }; // set once the action rows below exist
        foreach (var category in profile.Categories)
        {
            var catSettings = profile.Settings.Where(s => s.Category == category).ToList();
            if (catSettings.Count == 0) continue;
            content.Children.Add(new TextBlock
            {
                Text = category.ToUpperInvariant(),
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush("#7FB6FF"),
                Margin = new(4, 12, 0, 2),
            });

            foreach (var def in catSettings)
            {
                GraphicsRuntimeStatusItem? st = null;
                runtimeStatus?.Settings.TryGetValue(def.Id, out st);
                var verifiedOriginal = GameGraphicsSettings.ResolveVerifiedOriginal(def, runtimeStatus);
                var hasOverride = _gfxDraft.TryGetValue(def.Id, out var currentVal);
                var conflictReason = conflicts.SettingConflicts.GetValueOrDefault(def.Id)
                    ?? (st?.Conflict == true ? st.ConflictReason : null);
                var isConflict = !string.IsNullOrEmpty(conflictReason);

                var row = BuildGraphicsSettingRow(def, hasOverride, currentVal, verifiedOriginal, st, conflictReason);
                if (!isConflict)
                {
                    void Step(int direction)
                    {
                        using var operation = _audio.Sounds.Operation();
                        var has = _gfxDraft.TryGetValue(def.Id, out var cur);
                        var baseVal = has ? cur
                            : verifiedOriginal.HasValue ? verifiedOriginal.Value
                            : st?.EffectiveKnown == true && st.EffectiveValue.HasValue ? st.EffectiveValue.Value
                            : def.StepSeed;

                        double next;
                        if (def.Kind == GraphicsControlKind.Toggle)
                        {
                            next = baseVal >= 0.5 ? 0.0 : 1.0;
                        }
                        else if (def.Kind == GraphicsControlKind.Selector)
                        {
                            var count = Math.Max(1, def.Choices?.Length ?? 1);
                            var idx = Math.Clamp((int)Math.Round(baseVal), 0, count - 1);
                            next = (idx + (direction > 0 ? 1 : count - 1)) % count;
                        }
                        else
                        {
                            next = GameGraphicsSettings.Clamp(def, baseVal + direction * def.Step);
                        }

                        if (profile.TitleId == "PPSA26344" && def.Id == "ladder_preset")
                        {
                            foreach (var cid in new[] { "lod_scale", "dynamic_detail_reduce", "sun_shadow_views_delta", "small_caster_cull" })
                                _gfxDraft.Remove(cid);
                        }
                        if (def.ApplyMode != GraphicsApplyMode.Live &&
                            verifiedOriginal.HasValue &&
                            GameGraphicsSettings.ValuesEqual(def, next, verifiedOriginal.Value))
                        {
                            _gfxDraft.Remove(def.Id);
                        }
                        else
                        {
                            _gfxDraft[def.Id] = next;
                        }
                        _gfxDirty = true;
                        _saveStatus.Text = $"Staged {def.Label} — select Apply Changes or Save Custom Configuration.";
                        _audio.Sounds.Request(def.Kind == GraphicsControlKind.Toggle
                            ? (next >= 0.5 ? UiSound.Enable : UiSound.Disable)
                            : UiSound.Confirm);
                        if (def.ApplyMode == GraphicsApplyMode.Live && !(profile.TitleId == "PPSA26344" && def.Id == "ladder_preset"))
                        {
                            // A live setting changes nothing else on the page: refresh this row and the action rows where they are,
                            // so the list does not rebuild (and flash) on every change.
                            var changed = _gfxDraft.TryGetValue(def.Id, out var newVal);
                            var fresh = BuildGraphicsSettingRow(def, changed, newVal, verifiedOriginal, st, conflictReason);
                            _rows.Remove(fresh);
                            if (fresh.Content is Grid freshGrid)
                            {
                                fresh.Content = null;
                                row.Content = freshGrid;
                                row.Tag = fresh.Tag;
                            }
                            refreshActions();
                        }
                        else
                        {
                            var idxFocus = _rows.IndexOf(row);
                            SetCategory(_category);
                            Focus(_rows.ElementAtOrDefault(idxFocus));
                        }
                    }
                    _adjust[row] = Step;
                    row.Click += (_, _) => Step(1);
                }
                content.Children.Add(row);
            }
        }

        content.Children.Add(new TextBlock
        {
            Text = "ACTIONS",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush("#7FB6FF"),
            Margin = new(4, 14, 0, 2),
        });

        var applyRow = Setting("Apply Changes", _gfxDirty ? "Apply pending" : "Up to date",
            "Commits staged per-game graphics settings to the shared configuration file.");
        applyRow.Click += (_, _) =>
        {
            try
            {
                GameGraphicsSettings.SaveOverrides(profile, configPath, _gfxDraft, updateLastWorkingIfMissing: false);
                _gfxDirty = false;
                var restartNeeded = profile.Settings.Any(s => s.ApplyMode != GraphicsApplyMode.Live && _gfxDraft.ContainsKey(s.Id));
                _saveStatus.Text = restartNeeded
                    ? "✓  Applied — restart-required settings take effect on the next game launch."
                    : "✓  Applied — shared with the in-game PS menu.";
                _audio.Sounds.Request(UiSound.Confirm);
                refreshActions();
            }
            catch (Exception e) { Message("Could not apply graphics settings", e.Message); }
        };
        content.Children.Add(applyRow);

        var saveRow = Setting("Save Custom Configuration", _gfxDraft.Count > 0 ? $"{_gfxDraft.Count} override(s)" : "Default",
            "Persists your custom profile to the shared per-game configuration used by both launcher and PS menu.");
        saveRow.Click += (_, _) =>
        {
            try
            {
                GameGraphicsSettings.SaveOverrides(profile, configPath, _gfxDraft, updateLastWorkingIfMissing: true);
                _gfxDirty = false;
                _saveStatus.Text = "✓  Saved custom graphics configuration (shared with PS menu).";
                _audio.Sounds.Request(UiSound.Confirm);
                refreshActions();
            }
            catch (Exception e) { Message("Could not save graphics configuration", e.Message); }
        };
        content.Children.Add(saveRow);

        var restoreRow = Setting("Restore Defaults", _gfxDraft.Count > 0 ? "Restore originals" : "Using defaults",
            "Clears custom overrides and restores every setting to the game's verified original values.");
        restoreRow.Click += (_, _) => Confirm(
            "Restore verified original graphics settings?",
            $"All custom graphics overrides for {profile.GameName} will be cleared so the game uses its verified original values.",
            "Restore Defaults",
            () =>
            {
                try
                {
                    GameGraphicsSettings.RestoreDefaults(profile, configPath);
                    _gfxDraft.Clear();
                    _gfxDirty = false;
                    _saveStatus.Text = "✓  Restored verified original game graphics settings.";
                    SetCategory(_category);
                    Focus(_rows.FirstOrDefault());
                }
                catch (Exception e) { Message("Could not restore defaults", e.Message); }
            });
        content.Children.Add(restoreRow);

        var recoverRow = Setting("Recover Last Known Working", hasLastWorking ? "Available" : "None yet",
            "Restores the last verified working graphics configuration snapshot saved after a stable run.");
        recoverRow.Click += (_, _) =>
        {
            if (GameGraphicsSettings.TryRecoverLastWorking(profile, configPath, out var recovered, out var msg))
            {
                _gfxDraft = recovered;
                _gfxDirty = false;
                _saveStatus.Text = "✓  " + msg;
                _audio.Sounds.Request(UiSound.Confirm);
                SetCategory(_category);
                Focus(_rows.FirstOrDefault());
            }
            else
            {
                _saveStatus.Text = msg;
                Message("Last known working configuration", msg);
            }
        };
        content.Children.Add(recoverRow);

        refreshActions = () =>
        {
            UpdateRowValue(applyRow, _gfxDirty ? "Apply pending" : "Up to date");
            UpdateRowValue(saveRow, _gfxDraft.Count > 0 ? $"{_gfxDraft.Count} override(s)" : "Default");
            UpdateRowValue(restoreRow, _gfxDraft.Count > 0 ? "Restore originals" : "Using defaults");
            UpdateRowValue(recoverRow, File.Exists(GameGraphicsSettings.LastWorkingPath(configPath)) ? "Available" : "None yet");
        };
    }

    private Button BuildGraphicsSettingRow(
        GraphicsSettingDefinition def,
        bool hasOverride,
        double currentVal,
        double? verifiedOriginal,
        GraphicsRuntimeStatusItem? runtimeStatus,
        string? conflictReason)
    {
        var isConflict = !string.IsNullOrEmpty(conflictReason);
        var grid = new Grid { ColumnDefinitions = new("*,275"), ColumnSpacing = 22 };
        var left = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };

        // Title + Mode / Conflict Badge
        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(Text(def.Label, 20));
        var (badgeText, badgeBg, badgeFg) = isConflict
            ? ("CONFLICT", "#5C1E26", "#FFB8C0")
            : def.ApplyMode == GraphicsApplyMode.Live
                ? ("LIVE", "#163A2B", "#8AF0B8")
                : def.ApplyMode == GraphicsApplyMode.ReloadRequired
                    ? ("RELOAD", "#3B3116", "#FFE08A")
                    : ("RESTART", "#3B2814", "#FFC37A");
        titleLine.Children.Add(new Border
        {
            Background = Brush(badgeBg),
            CornerRadius = new(4),
            Padding = new(8, 2), Margin = new(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Text(badgeText, 12, badgeFg, FontWeight.SemiBold),
        });
        left.Children.Add(titleLine);

        if (def.Description.Length > 0)
            left.Children.Add(Text(def.Description, 14, "#A4B5CA"));

        if (isConflict)
        {
            left.Children.Add(Text("Conflict: " + conflictReason, 14, "#FF9CA8"));
        }
        else if (def.Kind is GraphicsControlKind.Toggle or GraphicsControlKind.Selector)
        {
            // Inline option pills: ALWAYS append (Default) to the verified original option, even when another is selected!
            var optionStrip = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 3, 0, 0) };
            var count = def.Kind == GraphicsControlKind.Toggle ? 2 : (def.Choices?.Length ?? 0);
            int? activeIdx = hasOverride ? (int)Math.Round(currentVal)
                : verifiedOriginal.HasValue ? (int)Math.Round(verifiedOriginal.Value)
                : runtimeStatus?.EffectiveKnown == true && runtimeStatus.EffectiveValue.HasValue
                    ? (int)Math.Round(runtimeStatus.EffectiveValue.Value)
                : null;

            for (var i = 0; i < count; i++)
            {
                var isSelected = activeIdx.HasValue && activeIdx.Value == i;
                var label = GameGraphicsSettings.FormatOptionLabel(def, i, verifiedOriginal);
                optionStrip.Children.Add(new Border
                {
                    Background = Brush(isSelected ? "#264B73" : "#111B29"),
                    BorderBrush = Brush(isSelected ? "#7FB6FF" : "#28394F"),
                    BorderThickness = new(1),
                    CornerRadius = new(5),
                    Padding = new(9, 3),
                    Margin = new(0, 0, 6, 4),
                    Child = Text(label, 13, isSelected ? "#FFFFFF" : "#9BB0C9", isSelected ? FontWeight.SemiBold : FontWeight.Normal),
                });
            }
            left.Children.Add(optionStrip);
        }
        else
        {
            // Visual slider track with labeled verified original tick mark!
            var span = Math.Max(1e-6, def.MaxValue - def.MinValue);
            var displayVal = hasOverride ? currentVal
                : verifiedOriginal.HasValue ? verifiedOriginal.Value
                : runtimeStatus?.EffectiveKnown == true && runtimeStatus.EffectiveValue.HasValue ? runtimeStatus.EffectiveValue.Value
                : def.StepSeed;
            var curFrac = Math.Clamp((displayVal - def.MinValue) / span, 0.0, 1.0);

            const double trackWidth = 340.0;
            var trackCanvas = new Canvas { Width = trackWidth, Height = 18, Margin = new(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            var bgBar = new Border { Width = trackWidth, Height = 6, Background = Brush("#243448"), CornerRadius = new(3) };
            Canvas.SetTop(bgBar, 6);
            trackCanvas.Children.Add(bgBar);

            var fillBar = new Border { Width = Math.Max(4.0, trackWidth * curFrac), Height = 6, Background = Brush("#6DB3FF"), CornerRadius = new(3) };
            Canvas.SetTop(fillBar, 6);
            trackCanvas.Children.Add(fillBar);

            if (verifiedOriginal.HasValue)
            {
                var origFrac = Math.Clamp((verifiedOriginal.Value - def.MinValue) / span, 0.0, 1.0);
                var tick = new Border { Width = 3, Height = 16, Background = Brush("#FFD86B"), CornerRadius = new(1) };
                Canvas.SetLeft(tick, Math.Clamp(trackWidth * origFrac - 1.5, 0, trackWidth - 3));
                Canvas.SetTop(tick, 1);
                trackCanvas.Children.Add(tick);
            }

            var thumb = new Border { Width = 12, Height = 12, Background = Brush("#FFFFFF"), CornerRadius = new(6) };
            Canvas.SetLeft(thumb, Math.Clamp(trackWidth * curFrac - 6, 0, trackWidth - 12));
            Canvas.SetTop(thumb, 3);
            trackCanvas.Children.Add(thumb);

            left.Children.Add(trackCanvas);
            var rangeStr = $"{GameGraphicsSettings.FormatRawValue(def, def.MinValue)} .. {GameGraphicsSettings.FormatRawValue(def, def.MaxValue)}";
            if (verifiedOriginal.HasValue)
                rangeStr += $"   ·   Original tick: {GameGraphicsSettings.FormatRawValue(def, verifiedOriginal.Value)} (Default)";
            left.Children.Add(Text(rangeStr, 13, verifiedOriginal.HasValue ? "#E8CE82" : "#8EA2BA"));
        }

        if (runtimeStatus?.EffectiveKnown == true && !string.IsNullOrEmpty(runtimeStatus.EffectiveLabel))
        {
            var effText = "Last effective value: " + runtimeStatus.EffectiveLabel +
                          (runtimeStatus.Overwritten ? "  (OVERWRITTEN BY GAME)" : "");
            left.Children.Add(Text(effText, 13, runtimeStatus.Overwritten ? "#FFB969" : "#8BC7B0"));
        }

        grid.Children.Add(left);

        var rightValue = isConflict
            ? "Conflict"
            : GameGraphicsSettings.FormatSelectedValue(def, hasOverride, currentVal, verifiedOriginal);
        var state = Text(rightValue + (isConflict ? "" : "  ›"), 19, isConflict ? "#FF9CA8" : "#BBDFFF", FontWeight.Medium);
        state.TextAlignment = TextAlignment.Right;
        state.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(state, 1);
        grid.Children.Add(state);

        var row = Button("", () => { }, "setting");
        row.Content = grid;
        row.Tag = state;
        _rows.Add(row);
        return row;
    }

    private void AddCheats(StackPanel content)
    {
        if (_settingsGame is null && Selected is { } selected)
        {
            content.Children.Add(Note("Cheats are configured per game. Open the selected game's cheat controls below."));
            var manage = Setting(selected.Name, "Manage cheats", selected.TitleId + "  /  " + selected.Version);
            manage.Click += (_, _) =>
            {
                _backToGlobal = true;
                ShowSettings(selected, "Cheats");
                Focus(_rows.FirstOrDefault() ?? LeftFocus()); // land on the cheats, not back on the sidebar
            };
            content.Children.Add(manage); return;
        }
        var controls = new KytyCheatControls(_settingsGame?.TitleId, _settingsGame?.Path, _values.GetValueOrDefault("patchFile"));
        var stack = (controls.Tab.Content as ScrollViewer)?.Content as StackPanel;
        if (stack is null) return;
        var applyOn = _values.GetValueOrDefault("patchesOn", "1") != "0";
        // The master switch is saved at once, like the cheat toggles below. Off = the game starts with no cheats or
        // patches at all, which is the way out after a crash without touching any file.
        var master = Setting("Cheats and patches", applyOn ? "On" : "Off",
            "Turn off to launch this game without any cheats or patches. Your selections are kept.");
        var choices = stack.Children.OfType<CheckBox>().ToList();
        var summary = Note("");
        var cheatRows = new List<(CheckBox Box, Button Row)>();
        // Toggling changes the rows in place. Rebuilding the page would throw the scroll position back to the top.
        void Refresh()
        {
            foreach (var (box, row) in cheatRows) UpdateRowValue(row, box.IsChecked == true ? "On" : "Off");
            UpdateRowValue(master, applyOn ? "On" : "Off");
            if (summary.Child is TextBlock text)
                text.Text = applyOn
                    ? $"{controls.EnabledCount} of {choices.Count} enabled. Changes apply on the next launch."
                    : "Cheats and patches are disabled for this game. Turn them back on to use your selections.";
        }
        void ToggleMaster(int direction)
        {
            using var operation = _audio.Sounds.Operation();
            var next = applyOn ? "0" : "1";
            try { KytyBridge.UpdateProfile(_settingsGame!.TitleId, _settingsGame.Path, values => values["patchesOn"] = next, clearMenuPreferences: false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Message("Could not save setting", e.Message); return; }
            _values = LoadValues();
            applyOn = next == "1";
            _audio.Sounds.Request(applyOn ? UiSound.Enable : UiSound.Disable);
            Refresh();
        }
        master.Click += (_, _) => ToggleMaster(1); _adjust[master] = ToggleMaster; content.Children.Add(master);
        if (choices.Count == 0)
        {
            foreach (var text in stack.Children.OfType<TextBlock>().Skip(1)) content.Children.Add(Note(text.Text ?? ""));
            return;
        }
        content.Children.Add(summary);
        var clear = Setting("Reset to default", "", "Disables every cheat and patch for this game.");
        clear.Click += (_, _) =>
        {
            using var operation = _audio.Sounds.Operation();
            controls.SetAll(false);
            if (!controls.Save(out var error)) { Message("Could not save cheats", error); Refresh(); return; }
            _audio.Sounds.Request(UiSound.Disable);
            Refresh();
        };
        content.Children.Add(clear);
        foreach (var check in choices)
        {
            var row = Setting(check.Content?.ToString() ?? "Cheat", check.IsChecked == true ? "On" : "Off");
            void Toggle(int direction)
            {
                using var operation = _audio.Sounds.Operation();
                check.IsChecked = check.IsChecked != true;
                if (!controls.Save(out var error))
                {
                    Message("Could not save cheats", error);
                    check.IsChecked = check.IsChecked != true; Refresh(); return;
                }
                _audio.Sounds.Request(check.IsChecked == true ? UiSound.Enable : UiSound.Disable);
                Refresh();
            }
            row.Click += (_, _) => Toggle(1); _adjust[row] = Toggle; content.Children.Add(row);
            cheatRows.Add((check, row));
        }
        Refresh();
    }

    // Mods are program files (.elf) the emulator loads into the game, such as the Leonida menu. They live in the mods
    // folder next to the user's patches. A choice is saved at once; nothing is deleted or rewritten.
    private void AddMods(StackPanel content)
    {
        if (_settingsGame is null) { content.Children.Add(Note("Mods are set per game. Open a game's settings to manage them.")); return; }
        var game = _settingsGame;
        var folder = KytyBridge.ModsFolder();
        var files = KytyBridge.FindMods();
        var modsOn = _values.GetValueOrDefault("modsOn", "1") != "0";
        var chosen = _values.GetValueOrDefault("modFile", "");
        if (chosen != "none" && !files.Contains(chosen)) chosen = "";
        string Effective() => chosen == "none" ? "" : chosen.Length > 0 ? chosen : files.FirstOrDefault() ?? "";
        void Save(string key, string value)
        {
            KytyBridge.UpdateProfile(game.TitleId, game.Path, values => values[key] = value, clearMenuPreferences: false);
            _values = LoadValues();
        }
        var master = Setting("Mods", modsOn ? "On" : "Off", "Turn off to launch this game without any mods. Your selection is kept.");
        var summary = Note("");
        var rows = new List<(string Path, Button Row)>();
        void Refresh()
        {
            foreach (var (path, row) in rows) UpdateRowValue(row, path == Effective() ? "On" : "Off");
            UpdateRowValue(master, modsOn ? "On" : "Off");
            if (summary.Child is TextBlock text)
                text.Text = !modsOn ? "Mods are disabled for this game."
                    : files.Count == 0 ? "No mods found. Put mod files (.elf) in " + folder
                    : game.TitleId != "PPSA38500" ? "Only Grand Theft Auto VI loads mods at the moment."
                    : "One mod is loaded at a time, so turning one on turns the others off. Changes apply on the next launch.";
        }
        master.Click += (_, _) => ToggleMaster(1); _adjust[master] = ToggleMaster; content.Children.Add(master);
        void ToggleMaster(int direction)
        {
            using var operation = _audio.Sounds.Operation();
            try { Save("modsOn", modsOn ? "0" : "1"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Message("Could not save setting", e.Message); return; }
            modsOn = _values.GetValueOrDefault("modsOn", "1") != "0";
            _audio.Sounds.Request(modsOn ? UiSound.Enable : UiSound.Disable);
            Refresh();
        }
        content.Children.Add(summary);
        foreach (var path in files)
        {
            var file = path;
            var info = new FileInfo(file);
            var row = Setting(Path.GetFileNameWithoutExtension(file), "Off", $"{info.Length / 1048576.0:0.#} MB  /  {info.LastWriteTime:yyyy-MM-dd}" + (file == files[0] ? "  /  newest" : ""));
            void Choose(int direction)
            {
                using var operation = _audio.Sounds.Operation();
                var turnOff = Effective() == file;
                try { Save("modFile", turnOff ? "none" : file == files[0] ? "" : file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Message("Could not save setting", e.Message); return; }
                chosen = _values.GetValueOrDefault("modFile", "");
                if (chosen != "none" && !files.Contains(chosen)) chosen = "";
                modsOn = _values.GetValueOrDefault("modsOn", "1") != "0";
                _audio.Sounds.Request(turnOff ? UiSound.Disable : UiSound.Enable);
                Refresh();
            }
            row.Click += (_, _) => Choose(1); _adjust[row] = Choose; content.Children.Add(row);
            rows.Add((file, row));
        }
        var open = Setting("Open mods folder", "", folder);
        open.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo("xdg-open", folder) { UseShellExecute = false }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Message("Could not open folder", e.Message); }
        };
        content.Children.Add(open);
        Refresh();
    }

    private void AddAbout(StackPanel content)
    {
        content.Children.Add(Text("Credits", 24, weight: FontWeight.SemiBold));
        foreach (var contributor in Tributes.LoadContributors(Tributes.DirectoryPath))
        {
            var row = Setting(contributor.Name, Uri.TryCreate(contributor.Repository, UriKind.Absolute, out _) ? "Project page  ↗" : "", contributor.Description);
            if (Uri.TryCreate(contributor.Repository, UriKind.Absolute, out var uri) && uri.Scheme == "https")
                row.Click += (_, _) => OpenCreditLink(uri);
            content.Children.Add(row);
        }
        if (content.Children.Count == 1) content.Children.Add(Note("The credits list could not be loaded."));
        content.Children.Add(Text("Software", 24, weight: FontWeight.SemiBold));
        var credits = Setting("Software credits & licenses", "View", "Attribution for KytyPS5, the KytyPS5-Native upstream and the other software it uses.");
        credits.Click += (_, _) => ShowSoftwareCredits(); content.Children.Add(credits);
    }

    private void AddLauncherSettings(StackPanel content)
    {
        void Choice(string title, Func<string> read, Action<int> change, string description = "")
        {
            var row = Setting(title, read(), description);
            void Adjust(int direction)
            {
                using var operation = _audio.Sounds.Operation();
                change(direction); _preferences.Save(); UpdateRowValue(row, read());
                _audio.Sounds.Request(read() == "On" ? UiSound.Enable : read() == "Off" ? UiSound.Disable : UiSound.Confirm);
            }
            row.Click += (_, _) => Adjust(1); _adjust[row] = Adjust; content.Children.Add(row);
        }
        Choice("Launcher theme", () => _preferences.Theme, direction =>
        {
            var themes = new[] { "Midnight", "Graphite", "OLED" };
            _preferences.Theme = themes[(Array.IndexOf(themes, _preferences.Theme) + direction + 3) % 3]; ApplyTheme();
        });
        Choice("Fullscreen launcher", () => _preferences.Fullscreen ? "On" : "Off", _ =>
        {
            _preferences.Fullscreen = !_preferences.Fullscreen; WindowState = _preferences.Fullscreen ? WindowState.FullScreen : WindowState.Maximized;
        }, "F11 also toggles fullscreen.");
        Choice("Button prompts", () => ButtonPrompts ? "On" : "Off", _ => SetButtonPrompts(!ButtonPrompts),
            "Shows the controller or keyboard buttons along the bottom of every screen except Settings.");
        Choice("Settings button prompts", () => SettingsPrompts ? "On" : "Off", _ => SetSettingsPrompts(!SettingsPrompts),
            "Shows the controller or keyboard buttons along the bottom of the Settings screens.");
        Choice("Game menu music", () => _preferences.GameMusicOff ? "Off" : "On", _ => { _preferences.GameMusicOff = !_preferences.GameMusicOff; PlayMusic(); },
            "Plays the selected game's own menu music. Games without it play no music.");
        Choice("Game menu music volume", () => _preferences.GameMusicVolume + "%",
            direction => { _preferences.GameMusicVolume = Math.Clamp(_preferences.GameMusicVolume + direction * 5, 0, 100); PlayMusic(); },
            "100% is the level the PlayStation 5 plays it at.");
        var add = Setting("Add a game folder", "Browse", "Choose a game install or a folder containing game installs.");
        add.Click += (_, _) => BrowseFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AddFolder); content.Children.Add(add);
        var refresh = Setting("Refresh library", "Scan folders"); refresh.Click += async (_, _) => await ReloadLibrary(); content.Children.Add(refresh);
        // The start-up script (AppRun) opens the other UI when this one exits with 75. Shown only when it is installed.
        if (File.Exists(System.IO.Path.Combine(Environment.GetEnvironmentVariable("KYTYPS5_BUNDLE_ROOT") ?? "", "desktop", "launcher")))
        {
            var desktop = Setting("Switch to desktop UI", "", "Closes this launcher and opens the desktop one, which has a button to switch back.");
            desktop.Click += (_, _) => Confirm("Switch to desktop UI?", "This launcher closes and the desktop UI opens. You can switch back from there.", "Switch",
                () => { _closing = true; Environment.ExitCode = 75; Close(); });
            content.Children.Add(desktop);
        }
        foreach (var folder in _preferences.GameFolders)
        {
            var row = Setting(System.IO.Path.GetFileName(folder), "Remove folder", folder);
            row.Click += (_, _) => Confirm("Remove library folder?", "The game files will stay on disk.\n" + folder, "Remove folder", async () => { _preferences.GameFolders.Remove(folder); _preferences.Save(); await ReloadLibrary(); });
            content.Children.Add(row);
        }
    }

    private void ApplyTheme()
    {
        _scene.Background = Brush(_preferences.Theme == "OLED" ? "#000000" : _preferences.Theme == "Graphite" ? "#191C22" : "#080D16");
        if (_preferences.Theme == "OLED") _backdrop.Opacity = _page == "settings" ? .05 : .65;
    }

    private void NavigateSettings(PadAction action)
    {
        if (_editRow is not null) { NavigateEdit(action); return; }
        if (action is PadAction.Previous or PadAction.Next)
        {
            // LB / RB switch the main pages here as everywhere else.
            var target = Math.Clamp(Array.IndexOf(MainPages, _page) + (action == PadAction.Next ? 1 : -1), 0, MainPages.Length - 1);
            if (MainPages[target] != _page) OpenPage(MainPages[target]);
            return;
        }
        var focused = FocusManager?.GetFocusedElement() as Button;
        var nav = _categories.IndexOf(focused!);
        var sub = _subs.IndexOf(focused!);
        var index = _rows.IndexOf(focused!);
        if (action == PadAction.Back)
        {
            if (_profileInspection is not null) { _profileInspection = null; RefreshSettingsFocus(); return; }
            if (_developerCategory is not null || _developerSearch.Length > 0) { _developerCategory = null; _developerSearch = ""; RefreshSettingsFocus(); return; }
            if (_settingsLevel == 1)
            {
                if (index >= 0 && _subs.Count > 0) Focus(_subs[Math.Clamp(_section, 0, _subs.Count - 1)]);
                else ShowSettingsList();
            }
            else if (_backToGlobal && _settingsGame is not null) { _backToGlobal = false; ShowSettings(null); }
            else OpenPage("home");
            return;
        }
        if (focused is not null && focused == _scopeButton)
        {
            if (action == PadAction.Accept) focused.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            else if (action == PadAction.Down)
                Focus(_settingsLevel == 0 ? _categories[0] : _subs.Count > 0 ? _subs[0] : _rows.FirstOrDefault()); // always from the top, never where you left off
            return;
        }
        if (nav >= 0)
        {
            if (action is PadAction.Up or PadAction.Down)
            {
                var target = nav + (action == PadAction.Down ? 1 : -1);
                if (target < 0) Focus(_scopeButton); else if (target < _categories.Count) Focus(_categories[target]);
            }
            else if (action == PadAction.Accept) EnterCategory(nav);
            return;
        }
        if (sub >= 0)
        {
            if (action is PadAction.Up or PadAction.Down)
            {
                var target = sub + (action == PadAction.Down ? 1 : -1);
                if (target < 0) Focus(_scopeButton);
                else if (target < _subs.Count) { SetSection(target); Focus(_subs[_section]); }
            }
            else if (action is PadAction.Accept or PadAction.Right) Focus(_rows.FirstOrDefault());
            return;
        }
        if (index >= 0)
        {
            if (NavigateProfileGrid(focused!, action)) return;
            if (action is PadAction.Up or PadAction.Down)
            {
                if (action == PadAction.Up && index == 0) Focus(_scopeButton);
                else Focus(_rows[Math.Clamp(index + (action == PadAction.Down ? 1 : -1), 0, _rows.Count - 1)]);
            }
            else if (action == PadAction.Left)
            {
                if (_subs.Count > 0) Focus(_subs[Math.Clamp(_section, 0, _subs.Count - 1)]); // the arrows never change a value until A has picked it
            }
            else if (action == PadAction.Accept)
            {
                if (_adjust.ContainsKey(focused!) && focused!.Classes.Contains("setting"))
                {
                    if ((focused.Tag as TextBlock)?.Tag is Border) _adjust[focused](1); // an on / off switch flips straight away
                    else BeginEdit(focused);
                }
                else focused?.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            }
        }
        else if (action == PadAction.Accept) focused?.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        else if (action is PadAction.Down or PadAction.Right) Focus(LeftFocus());
    }

    // What a row shows. A row built a moment ago has no visual tree until a layout pass has run, so one is forced first;
    // if it still has none, the row's own value text is compared instead.
    private static string RowValue(Button row) => (row.Tag as TextBlock)?.Text ?? "";

    private static bool RowReady(Button row) { row.UpdateLayout(); return row.GetVisualDescendants().Any(); }

    private static string RowSnapshot(Button row) => string.Join("\u00a6", row.GetVisualDescendants()
        .Select(v => v switch { TextBlock t => t.Text ?? "", Slider s => s.Value.ToString("R"), _ => null }).Where(t => t is not null));

    private bool RowIsAsBefore(Button row) => RowReady(row) ? RowSnapshot(row) == _editBefore : RowValue(row) == _editBeforeValue;

    private void BeginEdit(Button row)
    {
        _editRow = row; _editNet = 0;
        _editBefore = RowReady(row) ? RowSnapshot(row) : ""; _editBeforeValue = RowValue(row);
        row.Classes.Add("editing"); UpdateHints();
    }

    private void EndEdit()
    {
        _editRow?.Classes.Remove("editing"); _editRow = null; UpdateHints();
    }

    // While a value is being edited only Left / Right, A (keep) and B (undo) do anything: no other input can leave it half done.
    private void NavigateEdit(PadAction action)
    {
        var row = _editRow!;
        if (!_rows.Contains(row) || !_adjust.TryGetValue(row, out var adjust)) { EndEdit(); return; }
        if (action is PadAction.Left or PadAction.Right)
        {
            var direction = action == PadAction.Right ? 1 : -1;
            adjust(direction); _editNet += direction;
        }
        else if (action == PadAction.Accept) EndEdit();
        else if (action == PadAction.Back)
        {
            // Step the other way until the row reads as it did when A picked it (bounded, and clamped sliders stop at the same place).
            // Some rows rebuild the page when they change, so the row and its handler are looked up again on every step.
            var back = _editNet > 0 ? -1 : 1;
            for (var i = 0; _editNet != 0 && i < 16; i++)
            {
                var current = _editRow;
                if (current is null || !_adjust.TryGetValue(current, out var step) || RowIsAsBefore(current)) break;
                step(back);
            }
            EndEdit();
        }
    }

    internal static (string Detail, string Group) FrameGenerationSummary(IReadOnlyDictionary<string, string> values)
    {
        var lossless = values.GetValueOrDefault("fg_mode", "off");
        return lossless is "fixed" or "adaptive"
            ? ("Lossless Scaling  ·  " + ChoiceLabel("fg_mode", lossless), "Frame Generation")
            : (ChoiceLabel("framegen", values.GetValueOrDefault("framegen", "auto")), "Upscaling");
    }

    private static string ChoiceLabel(string id, string value) => (id, value) switch
    {
        (_, "inherit") => "Preset default",
        ("hdr", "auto") => "Automatic", ("hdr", "1") => "On", ("hdr", "0") => "Off",
        ("upscaler", "auto") => "Automatic  ·  HLX / FSR 4 when supported",
        ("upscaler", "game") => "Game default", ("upscaler", "hlx_fsr4") => "HLX / FSR 4", ("upscaler", "hlx_dlss_e") => "HLX / DLSS (Model E)",
        ("upscale_preset", "dynamic") => "Dynamic", ("upscale_preset", "dlaa") => "Native / DLAA",
        ("upscale_preset", "ultra_quality") => "Ultra quality  ·  1.3×",
        ("upscale_preset", "quality") => "Quality  ·  1.5×", ("upscale_preset", "balanced") => "Balanced  ·  1.7×",
        ("upscale_preset", "performance") => "Performance  ·  2×", ("upscale_preset", "ultra_performance") => "Ultra performance  ·  3×",
        ("upscale_output", "display") => "Use screen resolution",
        ("upscale_output", "3200x1800") => "3200 × 1800  ·  HLX, shown at 4K", ("upscale_output", "2560x1440") => "2560 × 1440  ·  HLX, shown at 4K",
        ("framegen", "off") => "Off", ("framegen", "fsr3") => "FSR 3  ·  2×", ("framegen", "auto") => "Automatic  ·  FSR 3 2× when supported",
        ("framegen", "fsr3_dynamic") => "FSR 3  ·  match refresh rate",
        ("fg_quality", "auto") => "Automatic  ·  follows the game's output", ("fg_quality", "2160") => "2160 lines",
        ("fg_quality", "1440") => "1440 lines  ·  less memory",
        ("fg_mode", "off") => "Off", ("fg_mode", "fixed") => "Fixed 2×", ("fg_mode", "adaptive") => "Adaptive 60 FPS",
        ("archive_reader", "fast") => "Parallel (Zstd / KYL4)", ("archive_reader", "compatibility") => "Compatibility (serial)",
        ("zswap_shrinker", "auto") => "Auto", ("zswap_shrinker", "enabled") => "Enabled", ("zswap_shrinker", "disabled") => "Disabled",
        ("KYTY_THREAD_LAYOUT", "1") => "PS5 layout (default)", ("KYTY_THREAD_LAYOUT", "host") => "Host split (0-12 / 13-15)", ("KYTY_THREAD_LAYOUT", "0") => "Off",
        ("KYTY_THREAD_RT", "0") => "Off (recommended)", ("KYTY_THREAD_RT", "1") => "On (testing only)",
        ("KYTY_AMM_VA_BATCH", "1") => "Enabled (default)", ("KYTY_AMM_VA_BATCH", "0") => "Disabled",
        ("KYTY_AMM_U1", "0") => "Off (default)", ("KYTY_AMM_U1", "1") => "Enabled",
        ("KYTY_AMM_DEMOTE", "1") => "Enabled (default)", ("KYTY_AMM_DEMOTE", "0") => "Disabled",
        ("KYTY_AMM_RESIDENT_PACK", "1") => "Enabled (default)", ("KYTY_AMM_RESIDENT_PACK", "0") => "Disabled",
        ("KYTY_NATIVE_GPU_KEPT_REMAP", "auto") => "Auto (kernel-detected)", ("KYTY_NATIVE_GPU_KEPT_REMAP", "1") => "Force on", ("KYTY_NATIVE_GPU_KEPT_REMAP", "0") => "Force off",
        ("KYTY_NATIVE_GPU_PM4_MODE", "fast") => "Legacy renderer", ("KYTY_NATIVE_GPU_PM4_MODE", "upstream") => "Current renderer",
        ("KYTY_BC250_AUDIO_TEST", "off") => "Original mix", ("KYTY_BC250_AUDIO_TEST", "dialogue") => "Dialogue test",
        ("language", "0") => "Japanese", ("language", "1") => "English (US)", ("language", "2") => "French",
        ("language", "3") => "Spanish", ("language", "4") => "German", ("language", "5") => "Italian",
        _ => KytyBridge.Options.FirstOrDefault(o => o.Id == id)?.Boolean == true ? (value == "1" ? "On" : "Off") : string.IsNullOrEmpty(value) ? "Not set" : value,
    };

    private static string Describe(string id) => id switch
    {
        "resolution" => "Window and display size. Does not change the resolution the game renders at. Applies at next launch.",
        "present" => "Fifo: v-sync, no tearing. Mailbox: shows the newest frame, no tearing, lower latency. Immediate: no sync, may tear.",
        "vblank" => "Refresh rate the emulated console reports to the game. Independent of your monitor.",
        "gpu" => "Which graphics adapter Kyty uses, by index. Leave at 0 unless the system has more than one GPU.",
        "hdr" => "Outputs HDR10 when the display and desktop session support it. Automatic enables it only when available.",
        "upscaler" => "Game default: the game's own upscaler. Automatic: HLX / FSR 4 where Kyty supports the game. Applies at next launch.",
        "upscale_preset" => "Game render size relative to the output. Native: same size. Higher ratios render smaller. Needs an HLX upscaler; has no effect with Game default. Applies at next launch.",
        "upscale_output" => "Output size for HLX upscaling. Needs an HLX upscaler. 1800p and 1440p use less GPU time and memory, then scale to 4K. Applies at next launch.",
        "framegen" => "FSR 3.1 frame generation. 2×: one generated frame per real frame. Match refresh rate: generates frames only for display refreshes the game misses. Automatic: on below 50 real FPS. Pauses when memory is low.",
        "fg_quality" => "Image height frame generation works at. Automatic matches the game's output. Lower uses less memory. Applies at next launch.",
        "fg_game_upscaler" => "Allows frame generation with Upscaler set to Game default, using the game's own anti-aliasing pass. Applies at next launch.",
        "fg_mode" => "Lossless Scaling frame generation, using your Steam copy. Fixed: 2× the frame rate. Adaptive: targets 60 FPS. Overrides native frame generation.",
        "archive_reader" => "Parallel loads game data faster by reading compressed blocks together. Compatibility reads one block at a time. Both handle Zstd and KYL4 archives.",
        "zswap_shrinker" => "Lets the system trim compressed swap memory while you play, which helps games that run short of memory. Auto turns it on for Ghost of Yotei and Demon's Souls and off for GTA VI, and reverts when the game closes. Needs a one-time setup: run AppRun --install-zswap-helper.",
        "KYTY_THREAD_LAYOUT" => "Keeps the game on cores 0 to 12 and Kyty's own threads on 13 to 15, the way the PS5 splits its CPU. Falls back automatically on CPUs without 16 cores.",
        "KYTY_THREAD_RT" => "Runs game threads at real-time priority. Off by default because it can starve the rest of the system. Try it only when testing.",
        "KYTY_AMM_VA_BATCH" => "Groups GPU memory mapping into larger batches to cut overhead. Turns itself off when the alternative batching below is on.",
        "KYTY_AMM_U1" => "Alternative way to batch GPU memory mapping. Do not enable it together with the batching option above.",
        "KYTY_AMM_DEMOTE" => "Gives unused GPU memory blocks back to the system when memory runs low.",
        "KYTY_AMM_RESIDENT_PACK" => "Packs allocations into memory that is already in use, which reduces fragmentation.",
        "KYTY_NATIVE_GPU_KEPT_REMAP" => "Auto applies a large-page memory fix on older kernels and skips it on kernels that already include it (amdgpu.bc250_prt_remainder_huge=Y).",
        "KYTY_NATIVE_GPU_PM4_MODE" => "Legacy keeps the renderer route saved by older profiles. Current uses the newer renderer.",
        "KYTY_NATIVE_GPU_SKIP_PS" => "Demon's Souls only. Checked against the exact installed game version.",
        "KYTY_DEMONS_SCREAM_ASSERT_RECOVERY" => "Selects the separate recovery build for Demon's Souls.",
        "keymap" => "One Control=Input mapping per line.",
        "patch" => "Only a JSON or PS Patch System XML patch matching this game's title ID and version is applied. Leave it empty to use the matching file in ~/.config/KytyPS5-Beta/patches. Choices are saved here or in-game for the next launch.",
        "volume" => "DualSense built-in speaker level.", "vibration" => "DualSense vibration strength.",
        _ => "",
    };
}
