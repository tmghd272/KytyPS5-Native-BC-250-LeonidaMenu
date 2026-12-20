using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace KytyPS5;

internal sealed partial class ConsoleWindow : Window
{
    private readonly Preferences _preferences = Preferences.Load();
    private readonly Gamepad _pad = new();
    private readonly AudioEngine _audio = new();
    private readonly DispatcherTimer _inputTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Grid _scene = new();
    private readonly Image _backdrop = new() { Stretch = Stretch.UniformToFill };
    private readonly ContentControl _body = new();
    private readonly StackPanel _hints = new() { Orientation = Orientation.Horizontal, Spacing = 36 };
    private readonly TextBlock _clock = Text("", 20);
    private readonly TextBlock _connection = Text("", 15, "#9EAEC1");
    private static readonly string[] MainPages = ["home", "library", "settings"];
    private readonly List<Button> _tabs = [];
    private readonly List<Button> _tiles = [];
    private readonly List<Button> _actions = [];
    private readonly Dictionary<string, Bitmap> _icons = [];
    private Bitmap? _backgroundBitmap, _pendingBitmap;
    private readonly Image _backdropIn = new() { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false, Transitions = Fade(480) };
    private int _homeSlideFrom = -1;
    private List<Game> _games = [];
    private int _selected;
    private int _artGeneration;
    private string _page = "home";
    private Process? _gameProcess;
    private bool _launching;
    private readonly Queue<string> _logLines = new();
    private string? _logFile;
    private long _clockAt;
    private string? _inputStatus;
    private bool _closing;
    private long _focusSequence;
    private Game? Selected => _games.ElementAtOrDefault(_selected);

    public ConsoleWindow()
    {
        // The game menu music volume now defaults to 100%: set once, then left alone so a later change sticks.
        var volumeMarker = System.IO.Path.Combine(Preferences.Root, "game-music-volume-100");
        if (!File.Exists(volumeMarker))
        {
            _preferences.GameMusicVolume = 100; _preferences.Save();
            try { Directory.CreateDirectory(Preferences.Root); File.WriteAllText(volumeMarker, ""); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        _audio.Configure(_preferences.Audio);
        _audio.Sounds.Schedule = callback => Dispatcher.UIThread.Post(callback, DispatcherPriority.Input);
        Title = "KytyPS5";
        Width = 1440; Height = 810; MinWidth = 960; MinHeight = 540;
        Background = Brush("#0A0B0E");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowState = _preferences.Fullscreen || Environment.GetEnvironmentVariable("PS5_MINIMAL_SESSION") == "1"
            ? WindowState.FullScreen : WindowState.Maximized;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://KytyPS5/Assets/kytyps5.png")));
        var layout = new Grid { RowDefinitions = new("100,*,70") };
        _layoutGrid = layout;
        _scene.Width = 1600; _scene.Height = 900;
        _scene.Children.Add(_backdrop);
        _scene.Children.Add(_backdropIn);
        _scene.Children.Add(_shadeSide = new Border { Transitions = Fade(), Background = new LinearGradientBrush {
            StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
            GradientStops = new() { new(Color.Parse("#ED0A0B0E"), 0), new(Color.Parse("#A30A0B0E"), .45), new(Color.Parse("#280A0B0E"), 1) } } });
        _scene.Children.Add(_shadeBottom = new Border { Transitions = Fade(), Background = new LinearGradientBrush {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = new() { new(Color.Parse("#A00A0B0E"), 0), new(Color.Parse("#000A0B0E"), .38), new(Color.Parse("#F50A0B0E"), 1) } } });
        _scene.Children.Add(_shadeDim = new Border { Background = Brush("#080A0F"), Opacity = 0, IsHitTestVisible = false, Transitions = Fade() });
        _scene.Children.Add(layout);
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(50, 18, 71, 14), Transitions = Fade() };
        _topBar = header;
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, page) in new[] { ("Games", "home"), ("Library", "library") })
        {
            var button = Button(label, () => OpenPage(page), "top");
            button.Padding = new(26, 6);
            _tabs.Add(button); navigation.Children.Add(button);
        }
        header.Children.Add(navigation);
        // Settings is the gear icon at the right, as on the console; it stays the third entry of the tab row.
        var gear = Button("", () => OpenPage("settings"), "top");
        _gearIcon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M19.14,12.94c0.04-0.3,0.06-0.61,0.06-0.94c0-0.32-0.02-0.64-0.07-0.94l2.03-1.58c0.18-0.14,0.23-0.41,0.12-0.61l-1.92-3.32c-0.12-0.22-0.37-0.29-0.59-0.22l-2.39,0.96c-0.5-0.38-1.03-0.7-1.62-0.94L14.4,2.81c-0.04-0.24-0.24-0.41-0.48-0.41h-3.84c-0.24,0-0.43,0.17-0.47,0.41L9.25,5.35C8.66,5.59,8.12,5.92,7.63,6.29L5.24,5.33c-0.22-0.08-0.47,0-0.59,0.22L2.74,8.87C2.62,9.08,2.66,9.34,2.86,9.48l2.03,1.58C4.84,11.36,4.8,11.69,4.8,12s0.02,0.64,0.07,0.94l-2.03,1.58c-0.18,0.14-0.23,0.41-0.12,0.61l1.92,3.32c0.12,0.22,0.37,0.29,0.59,0.22l2.39-0.96c0.5,0.38,1.03,0.7,1.62,0.94l0.36,2.54c0.05,0.24,0.24,0.41,0.48,0.41h3.84c0.24,0,0.44-0.17,0.47-0.41l0.36-2.54c0.59-0.24,1.13-0.56,1.62-0.94l2.39,0.96c0.22,0.08,0.47,0,0.59-0.22l1.92-3.32c0.12-0.22,0.07-0.47-0.12-0.61L19.14,12.94z M12,15.6c-1.98,0-3.6-1.62-3.6-3.6s1.62-3.6,3.6-3.6s3.6,1.62,3.6,3.6S13.98,15.6,12,15.6z"),
            Fill = Brush("#F5F6FA"), Width = 30, Height = 30, Stretch = Stretch.Uniform, Opacity = .75,
        };
        gear.Content = _gearIcon; gear.Padding = new(0); gear.MinHeight = 0; gear.Width = 50; gear.Height = 50; gear.Classes.Add("gear"); gear.HorizontalContentAlignment = HorizontalAlignment.Center; gear.VerticalContentAlignment = VerticalAlignment.Center; gear.HorizontalAlignment = HorizontalAlignment.Center;
        // The console names the gear under it while it is hovered or focused.
        var gearName = new TextBlock { Text = "Settings", FontSize = 15, Foreground = Brush("#E6E8EC"), Opacity = 0, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, -22), Transitions = Fade() };
        void ShowGearName() => gearName.Opacity = gear.IsFocused || gear.IsPointerOver ? 1 : 0;
        gear.GotFocus += (_, _) => { _gearIcon.Opacity = 1; ShowGearName(); };
        gear.LostFocus += (_, _) => { _gearIcon.Opacity = _page == "settings" ? 1 : .75; ShowGearName(); };
        gear.PointerEntered += (_, _) => ShowGearName();
        gear.PointerExited += (_, _) => ShowGearName();
        var gearHost = new Grid(); gearHost.Children.Add(gear); gearHost.Children.Add(gearName);
        _tabs.Add(gear);
        _clock.FontSize = 34; _clock.FontWeight = FontWeight.Light; _clock.Margin = new(150, 0, 0, 0); _clock.Text = DateTime.Now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 26, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(_connection); brand.Children.Add(gearHost); brand.Children.Add(_clock);
        Grid.SetColumn(brand, 1); header.Children.Add(brand); layout.Children.Add(header);
        Grid.SetRow(_body, 1); layout.Children.Add(_body);
        // The button prompts are one overlay above every page, card and dialog, over a soft fade that keeps them readable.
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(80, 0, 80, 36), Transitions = Fade(), IsHitTestVisible = false };
        _footerBar = footer;
        footer.Children.Add(_hints);
        _pageShade = new Border { IsHitTestVisible = false, Opacity = 0, Height = 180, VerticalAlignment = VerticalAlignment.Bottom, Transitions = Fade(260), Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#000B0C0F"), 0), new GradientStop(Color.Parse("#800B0C0F"), .4), new GradientStop(Color.Parse("#CC0B0C0F"), .7), new GradientStop(Color.Parse("#D90B0C0F"), 1) },
        } };
        var promptLayer = new Grid { IsHitTestVisible = false, ZIndex = 900 };
        promptLayer.Children.Add(_pageShade); promptLayer.Children.Add(footer);
        _scene.Children.Add(promptLayer);
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = _scene };
        AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (object? _, KeyEventArgs e) => _keysHeld.Remove(e.Key), RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (object? _, PointerEventArgs e) =>
        {
            // Only a real mouse movement wakes the prompts, not the pointer events Avalonia replays when the page moves under a still mouse.
            var at = e.GetPosition(this);
            if (Math.Abs(at.X - _lastPointer.X) + Math.Abs(at.Y - _lastPointer.Y) < 4) return;
            _lastPointer = at; WakeHints();
        }, RoutingStrategies.Tunnel);
        _inputTimer.Tick += (_, _) =>
        {
            foreach (var action in _pad.Poll(IsActive)) Input(action, 1);
            var status = _pad.Connected ? _pad.Name : "Keyboard ready";
            if (_inputStatus != status) { _inputStatus = status; _connection.Text = status.Length > 28 ? "Controller connected" : status; UpdateHints(); }
            if (Environment.TickCount64 > _clockAt) { _clockAt = Environment.TickCount64 + 15000; _clock.Text = DateTime.Now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture); }
            UpdateFooterVisibility(); if (_page == "settings") UpdateSettingsBar();
            RefreshAudioStatus();
            PublishSessionHealth();
        };
        Opened += async (_, _) =>
        {
            _inputTimer.Start(); await ReloadLibrary(); ApplyTheme(); _libraryLoaded = true;
            if (Environment.GetEnvironmentVariable("PS5_MINIMAL_SESSION") == "1") Activate();
            if (LauncherHandoff.TryConsumeResult(LauncherHandoff.HandoffDir) is { } handoffResult)
            {
                if (!string.IsNullOrEmpty(handoffResult.LogFile)) _logFile = handoffResult.LogFile;
                if (handoffResult.Activity is not null && handoffResult.ExitCode == 78)
                    Message("Could not launch activity", "The selected legacy backend cannot launch activities. Use a current native or upscaler backend.");
                else if (handoffResult.ExitCode != 0)
                    ShowGameError(handoffResult.GameName, handoffResult.ExitCode, handoffResult.LogFile);
            }
            if (Environment.GetEnvironmentVariable("KYTYPS5_UI_SMOKE_DIR") is { } directory) await RunUiSmoke(directory);
            else if (Environment.GetEnvironmentVariable("KYTYPS5_POINTER_TEST_DIR") is { } pointerDirectory) await PreparePointerVerification(pointerDirectory);
        };
        Closing += (_, e) =>
        {
            if (_gameProcess is not null && !_closing)
            {
                e.Cancel = true;
                Confirm("A game is running", "Stop the game and close KytyPS5?", "Stop & exit", () => { StopGame(); _closing = true; Close(); });
            }
            else if (HasUnsaved && !_closing && _modal is null)
            {
                e.Cancel = true;
                GuardUnsaved(() => { _closing = true; Close(); });
            }
        };
        UpscalerProfiles.Changed += OnUpscalerProfileChanged;
        Closed += (_, _) =>
        {
            _closing = true;
            UpscalerProfiles.Changed -= OnUpscalerProfileChanged;
            _inputTimer.Stop(); _audioSaveTimer?.Dispose(); _pad.Dispose(); _audio.Dispose(); _backgroundBitmap?.Dispose();
            foreach (var icon in _icons.Values) icon.Dispose();
            _preferences.Save();
        };
        ShowHome();
    }

    private static SolidColorBrush Brush(string color) => new(Color.Parse(color));
    private static TextBlock Text(string text, double size = 20, string color = "#F5F6FA", FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(color), FontWeight = weight ?? FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };
    private Button Button(string label, Action action, string style = "")
    {
        var button = new Button { Content = label };
        if (style.Length > 0) button.Classes.Add(style);
        // All input methods raise the same Click event; navigation operations coalesce semantic feedback.
        button.Click += (_, _) =>
        {
            using var operation = _audio.Sounds.Operation();
            if (!button.Classes.Contains("audioPreview") && !button.Classes.Contains("readOnly"))
                _audio.Sounds.Request(label is "Back" or "Cancel" || label.StartsWith("←", StringComparison.Ordinal) ? UiSound.Back : UiSound.Confirm);
            action();
        };
        button.GotFocus += (_, _) => _audio.Sounds.Request(UiSound.Move);
        button.PointerEntered += (_, _) => _audio.Sounds.Request(UiSound.Move);
        return button;
    }
    private void Focus(Control? control)
    {
        var request = ++_focusSequence;
        _focusTarget = control;
        if (control is null) return;
        if (!control.Focus(NavigationMethod.Directional))
            Dispatcher.UIThread.Post(() =>
            {
                if (request != _focusSequence || _closing) return;
                control.Focus(NavigationMethod.Directional); control.BringIntoView();
            }, DispatcherPriority.Loaded);
        else control.BringIntoView();
    }

    private async Task ReloadLibrary()
    {
        // Where the person is in Settings, noted before the page is rebuilt so that a reload never throws them back to the main list.
        var inSettings = _page == "settings" && _modal is null;
        var settingsGame = _settingsGame; var settingsLevel = _settingsLevel;
        var settingsGroup = inSettings && _category >= 0 && _category < _groups.Length ? _groups[_category].Id : null;
        var focusedRow = FocusManager?.GetFocusedElement() as Button; var rowIndex = focusedRow is null ? -1 : _rows.IndexOf(focusedRow);
        _games = await Task.Run(() => Game.Scan(_preferences));
        UpscalerProfiles.ScanInBackground(_games); // games added or found: identify their upscaler interface
        _selected = Math.Max(0, _games.FindIndex(g => g.Path == _preferences.LastGame));
        if (_page == "settings" && _modal is null && settingsGroup is not null)
        {
            var game = settingsGame is null ? null : _games.FirstOrDefault(g => g.Path == settingsGame.Path) ?? settingsGame;
            ShowSettings(game, settingsLevel == 1 ? settingsGroup : null, keepCategory: true);
            if (settingsLevel == 1 && _rows.Count > 0) Focus(_rows[Math.Clamp(rowIndex, 0, _rows.Count - 1)]);
        }
        else if (_page is "home" or "library" or "settings") OpenPage(_page);
        await UpdateArtwork();
    }

    private void OpenPage(string page)
    {
        if (_modal is not null) return;
        if (_page == "settings" && page != "settings" && HasUnsaved) { GuardUnsaved(() => OpenPage(page)); return; }
        if (_page != page) _audio.Sounds.Request(UiSound.Open);
        _editRow = null; _backToGlobal = false;
        var previousPage = _page;
        _page = page;
        SetActiveTab(Array.IndexOf(MainPages, page));
        if (page == "settings") ShowSettings(null);
        else if (page == "library") ShowLibrary();
        else ShowHome();
        // The Library changes the selected game without touching the backdrop, so Home catches up (and fades) on return.
        if (previousPage == "library" && page == "home") _ = UpdateArtwork();
        UpdateHints();
    }

    private void SetActiveTab(int index)
    {
        for (var i = 0; i < _tabs.Count; i++) _tabs[i].Classes.Set("active", i == index);
        if (_gearIcon is not null) _gearIcon.Opacity = index == _tabs.Count - 1 ? 1 : .75;
    }

    private bool NavigateTabs(PadAction action, Control? first)
    {
        var focused = FocusManager?.GetFocusedElement() as Button;
        var index = _tabs.IndexOf(focused!);
        if (index < 0 || action is PadAction.Previous or PadAction.Next or PadAction.Back) return false;
        if (action is PadAction.Left or PadAction.Right)
            Focus(_tabs[Math.Clamp(index + (action == PadAction.Right ? 1 : -1), 0, _tabs.Count - 1)]);
        else if (action == PadAction.Down) Focus(first);
        else if (action == PadAction.Accept) focused!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        return true;
    }

    private static StackPanel CardText(string title, string value)
    {
        var detail = Text(value, 13, "#A9B3C2"); detail.TextWrapping = TextWrapping.NoWrap; detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var stack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Text(title, 16, weight: FontWeight.SemiBold)); stack.Children.Add(detail);
        return stack;
    }

    private static Avalonia.Controls.Shapes.Path Cup(string color)
    {
        var tint = Color.Parse(color);
        Color Mix(double amount) => Color.FromArgb(tint.A, (byte)(tint.R + (255 - tint.R) * amount), (byte)(tint.G + (255 - tint.G) * amount), (byte)(tint.B + (255 - tint.B) * amount));
        return new()
        {
            Data = Geometry.Parse("M4,1 L12,1 L12,6 C12,8.6 10.2,10.2 8.7,10.7 L8.7,13 L10.8,13.6 L10.8,15 L5.2,15 L5.2,13.6 L7.3,13 L7.3,10.7 C5.8,10.2 4,8.6 4,6 Z M4,2.4 L2,2.4 C2,5.2 2.8,6.5 4.3,7.3 L4.1,6 C3.4,5.5 3.3,4.7 3.3,3.7 L4,3.7 Z M12,2.4 L14,2.4 C14,5.2 13.2,6.5 11.7,7.3 L11.9,6 C12.6,5.5 12.7,4.7 12.7,3.7 L12,3.7 Z"),
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops { new GradientStop(Mix(.55), 0), new GradientStop(tint, .6), new GradientStop(tint, 1) },
            },
            Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>The "···" menu on Home: a small card beside the button with the secondary actions for the selected game.</summary>
    private void ShowGameMenu()
    {
        if (Selected is not { } game) return;
        _audio.Sounds.Request(UiSound.Open);
        if (_modal is null) _returnFocus = FocusManager?.GetFocusedElement() as Control;
        else _scene.Children.Remove(_modal);
        _modalRows.Clear(); _editor = null;
        var stack = new StackPanel { Spacing = 2 };
        void Item(string label, Action action)
        {
            var item = Button(label, action, "menuItem");
            _modalRows.Add([item]); stack.Children.Add(item);
        }
        Item("Game settings", () => { CloseModal(); ShowSettings(game); });
        if (game.SupportsActivityLaunch && _gameProcess is null && !_launching) Item("Launch activity…", () => { CloseModal(); ShowActivities(game); });
        if (TrophyStore.Has(game)) Item("Trophies", () => { CloseModal(); ShowTrophies(game); });
        // The card opens right beside the "···" button, like the console's own mini menu.
        var anchor = _moreButton?.TranslatePoint(new Point(0, 0), _scene) ?? new Point(430, 690);
        var width = _moreButton?.Bounds.Width ?? 60;
        _modal = new Border { Background = Brush("#EB1D1F25"), CornerRadius = new(8), Padding = new(3), Width = 470,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(anchor.X + width + 12, anchor.Y - 4, 0, 0), Child = stack };
        _modal.Opacity = 0; _modal.Transitions = Fade(150);
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints();
        var shown = _modal; Dispatcher.UIThread.Post(() => shown.Opacity = 1, DispatcherPriority.Background);
        Focus(_modalRows[0][0]);
    }

    private Button MakeTile(Game game, double size, bool label, Action action)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, Width = size - 14, Height = size - 14 };
        if (game.Icon is { } path)
        {
            if (!_icons.TryGetValue(path, out var bitmap))
            {
                try { using var stream = File.OpenRead(path); bitmap = Bitmap.DecodeToWidth(stream, 256); _icons[path] = bitmap; }
                catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { }
            }
            image.Source = bitmap;
        }
        var art = new Grid { Width = size - 14, Height = size - 14, ClipToBounds = true };
        art.Children.Add(Text(game.Name, 24)); art.Children.Add(image);
        var content = new StackPanel { Spacing = 12 }; content.Children.Add(art);
        if (label) content.Children.Add(new TextBlock { Text = game.Name, FontSize = 19, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = size - 14 });
        var button = Button("", action, "tile"); button.Content = content; button.Width = size;
        return button;
    }

    /// <summary>The strip tile that is currently selected: a game, or the Game Library tile at the end.</summary>
    private Button? CurrentHomeTile => _tiles.ElementAtOrDefault(_homeOnLibrary ? _games.Count : _selected);

    private void SelectGame(int index, bool rebuild = true)
    {
        if (_page == "home" && (index != _selected || _homeOnLibrary)) _homeSlideFrom = _homeOnLibrary ? _games.Count : _selected;
        _homeOnLibrary = false;
        _selected = Math.Clamp(index, 0, Math.Max(0, _games.Count - 1));
        _preferences.LastGame = Selected?.Path ?? "";
        if (rebuild) ShowHome();
        else Dispatcher.UIThread.Post(() => ShowHome());
        if (_page == "home" && index != _selected) _homeSlideFrom = _selected;
        _ = UpdateArtwork();
        if (_page == "home" && index != _selected) _homeSlideFrom = _selected;
    }

    private async Task UpdateArtwork()
    {
        var generation = ++_artGeneration;
        var path = Selected?.Background;
        var bitmap = await Task.Run(() =>
        {
            try { if (path is null) return null; using var stream = File.OpenRead(path); return Bitmap.DecodeToWidth(stream, 1600); }
            catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
        });
        if (generation != _artGeneration) { bitmap?.Dispose(); return; }
        if (_pendingBitmap is not null) { if (!ReferenceEquals(_pendingBitmap, _backgroundBitmap)) _pendingBitmap.Dispose(); _pendingBitmap = null; }
        if (bitmap is null || _backgroundBitmap is null || _page != "home")
        {
            var old = _backgroundBitmap;
            _backdropIn.Source = null; _backdropIn.Opacity = 0;
            _backdrop.Source = bitmap; _backgroundBitmap = bitmap; old?.Dispose();
            PlayMusic(); return;
        }
        // On Home the new artwork fades in over the old one.
        _pendingBitmap = bitmap; _backdropIn.Source = bitmap; _backdropIn.Opacity = 1;
        PlayMusic();
        await Task.Delay(500);
        if (generation != _artGeneration || !ReferenceEquals(_pendingBitmap, bitmap)) return;
        var previous = _backgroundBitmap;
        _backdrop.Source = bitmap; _backgroundBitmap = bitmap; _pendingBitmap = null;
        _backdropIn.Opacity = 0;
        previous?.Dispose();
    }

    private async void AddFolder(string folder)
    {
        if (!_preferences.GameFolders.Contains(folder)) _preferences.GameFolders.Add(folder);
        _preferences.ExcludedGames.RemoveAll(path => path == folder || path.StartsWith(folder + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal));
        _preferences.Save(); await ReloadLibrary();
    }

    private void UpdateHints()
    {
        _hintsUntil = Environment.TickCount64 + 4000;   // a new page or dialog shows its prompts for a moment
        if (_page == "settings") RefreshSettingsHints();
        var pad = _pad.Connected;
        string ok = _pad.AcceptLabel, back = _pad.BackLabel, prev = _pad.PreviousLabel, next = _pad.NextLabel;
        // Home shows no footer, like the console home screen; every other page keeps its hints.
        UpdateFooterVisibility();
        if (_page != "home") { if (_page is not ("trophies" or "library" or "settings")) RemoveHomeHost(); ApplyHomeShade(false, 0); }
        if (_topBar is not null && _page != "home") { var covered = _page is "trophies" or "library" or "settings"; _topBar.Opacity = covered ? 0 : 1; _topBar.IsHitTestVisible = !covered; }
        _hints.Children.Clear();
        if (_modal is not null) FillHints(_hints, ("dpad", "Navigate"), ("accept", "Select"), ("back", "Back"));
        else if (_page == "library")
        {
            if (_librarySearching) FillHints(_hints, ("dpad", "Navigate"), ("accept", "Type"), ("prev", "Delete"), ("back", "Cancel"));
            else FillHints(_hints, ("accept", "Play"), ("settings", "Game Settings"), ("options", "Options"), ("back", "Back"));
        }
        else if (_page == "trophies") FillHints(_hints, ("updown", "Scroll"), ("prev+next", "Jump"), ("left", "Sort"), ("accept", "Details"), ("back", "Back"));
        else if (_page == "home") FillHints(_hints, ("dpad", "Navigate"), ("accept", "Select"), ("options", "Options"), ("settings", "Settings"), ("library", "Library"));
        else if (_page != "settings") FillHints(_hints, ("dpad", "Navigate"), ("accept", "Select"), ("back", "Back"));
    }

    private PadAction _lastInput; private int _lastInputSource; private long _lastInputAt;

    /// <summary>Every button press arrives here, from the controller (1) or the keyboard (2).</summary>
    private void Input(PadAction action, int source)
    {
        var now = Environment.TickCount64;
        // Some setups, Steam Input's desktop layout for one, send a single press twice: as a controller button and as an arrow key.
        // The second copy, from the other source and a moment later, is dropped so one press never moves twice.
        if (action == _lastInput && source != _lastInputSource && now - _lastInputAt < 120) return;
        _lastInput = action; _lastInputSource = source; _lastInputAt = now;
        Navigate(action);
    }

    // Slows a held key down to a steady repeat, as the controller does. Without this the system's own key repeat skips whole rows.
    private readonly Dictionary<Key, (long Start, long Last)> _keysHeld = [];

    private bool KeyRepeatAllowed(Key key, bool directional)
    {
        var now = Environment.TickCount64;
        if (!_keysHeld.TryGetValue(key, out var held)) { _keysHeld[key] = (now, now); return true; }
        var vertical = key is Key.Up or Key.Down; // these speed up the longer they are held; Left and Right stay at one speed
        var gap      = !vertical ? 85 : now - held.Start > 800 ? 50 : 75;
        if (!directional || now - held.Start < 350 || now - held.Last < gap) return false;
        _keysHeld[key] = (held.Start, now); return true;
    }

    private void OnInputKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) { WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen; e.Handled = true; return; }
        var action = e.Key switch { Key.Up => PadAction.Up, Key.Down => PadAction.Down, Key.Left => PadAction.Left, Key.Right => PadAction.Right,
            Key.Enter => PadAction.Accept, Key.Escape => PadAction.Back, Key.F3 => PadAction.Settings,
            Key.F4 => PadAction.Library, Key.Q => PadAction.Previous, Key.E => PadAction.Next, Key.F10 => PadAction.Menu, Key.O => PadAction.Options, _ => (PadAction?)null };
        if (_editor is not null && FocusManager?.GetFocusedElement() == _editor && e.Key != Key.Escape) return;
        if (action is { } input)
        {
            e.Handled = true;
            if (KeyRepeatAllowed(e.Key, input is PadAction.Up or PadAction.Down or PadAction.Left or PadAction.Right)) Input(input, 2);
        }
    }

    private long _hintsUntil, _statusUntil;
    private Point _lastPointer;
    // Two separate options, kept as marker files so the preferences file is untouched. Outside Settings the prompts are off unless turned on;
    // the Settings page's own prompts are on unless turned off.
    private static string PromptsOnFile => System.IO.Path.Combine(Preferences.Root, "button-prompts-on");
    private static string SettingsPromptsOffFile => System.IO.Path.Combine(Preferences.Root, "settings-button-prompts-off");
    private bool ButtonPrompts { get; set; } = File.Exists(PromptsOnFile);
    private bool SettingsPrompts { get; set; } = !File.Exists(SettingsPromptsOffFile);
    private static void SetMarker(string path, bool present)
    {
        try { if (!present) File.Delete(path); else { Directory.CreateDirectory(Preferences.Root); File.WriteAllText(path, ""); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private void SetButtonPrompts(bool on) { ButtonPrompts = on; SetMarker(PromptsOnFile, on); UpdateFooterVisibility(); }
    private void SetSettingsPrompts(bool on) { SettingsPrompts = on; SetMarker(SettingsPromptsOffFile, !on); UpdateFooterVisibility(); }
    private string _lastStatus = "";
    private Border? _footerShade, _pageShade;

    /// <summary>Settings shows its key hints only while the player is using the pad or keyboard, then fades them out.</summary>
    private void WakeHints(bool scroll = false)
    {
        _hintsUntil = Environment.TickCount64 + 4000;
        if (scroll) _scrollUntil = Environment.TickCount64 + 1600;
        UpdateFooterVisibility();
    }

    private void UpdateFooterVisibility()
    {
        if (_footerBar is null) return;
        var now = Environment.TickCount64;
        if (_saveStatus.Text != _lastStatus)
        {
            _lastStatus = _saveStatus.Text ?? ""; // a message such as "Settings saved" stays for a few seconds; only pending changes stay pinned
            if (_lastStatus.Length > 0 && _lastStatus != "Unsaved changes") _statusUntil = now + 4000;
        }
        var idle = !(_page == "settings" && _modal is null && HasUnsaved) && now > _hintsUntil;
        var show = !idle;
        var settings = _page == "settings";
        var ownPage = settings && _modal is null;   // the Settings page draws its own prompts, which stay on
        var prompts = show && !ownPage && ButtonPrompts && _modalKey is null;   // a card that draws its own prompts (the trophy card) hides the overlay
        if (_pageShade is not null) _pageShade.Opacity = prompts ? 1 : 0;
        _footerBar.Opacity = prompts ? 1 : 0; _footerBar.IsHitTestVisible = false;
        if (_footerShade is not null) _footerShade.Opacity = settings && (show || HasUnsaved || now < _statusUntil) ? 1 : 0;
        if (ownPage)
        {
            var fade = show ? 1 : 0; _settingsSub.Opacity = fade; _settingsHints.Opacity = SettingsPrompts ? fade : 0;
            _saveStatus.Opacity = HasUnsaved || now < _statusUntil ? 1 : 0;
        }
    }

    private Control? _focusTarget;

    /// <summary>A direction that goes nowhere (the edge of a list, the first or last tab) plays the console's "cannot move" sound.</summary>
    private void Navigate(PadAction action)
    {
        var directional = action is PadAction.Up or PadAction.Down or PadAction.Left or PadAction.Right;
        if (!directional) { NavigateCore(action); return; }
        using var edgeSound = _audio.Sounds.Operation();
        var before = FocusManager?.GetFocusedElement();
        var page = _page; var modal = _modal; var editing = _editRow;
        _focusTarget = null;
        NavigateCore(action);
        var moved = _focusTarget is not null && !ReferenceEquals(_focusTarget, before) || !ReferenceEquals(FocusManager?.GetFocusedElement(), before);
        if (!moved && !_launching && _gameProcess is null && _editor is null && editing is null && _editRow is null &&
            _page == page && ReferenceEquals(_modal, modal))
            _audio.Sounds.Request(UiSound.Blocked);
    }

    private void NavigateCore(PadAction action)
    {
        WakeHints(true);
        using var soundOperation = _audio.Sounds.Operation();
        if (_launching) return;
        if (action == PadAction.Back) _audio.Sounds.Request(UiSound.Back);
        if (action is PadAction.Previous or PadAction.Next && _editor is null)
            _audio.Sounds.Request(action == PadAction.Previous ? UiSound.Previous : UiSound.Next);
        if (_modal is not null) { NavigateModal(action); return; }
        if (action == PadAction.Options && _page != "library")
        {
            if (_page == "home" && !_homeOnLibrary && Selected is not null) ShowGameOptions(_selected, _tiles.ElementAtOrDefault(_selected) ?? FocusManager?.GetFocusedElement() as Control ?? _topBar!);
            return;
        }
        if (_editRow is not null && _page == "settings") { NavigateEdit(action); return; }
        if (_gameProcess is not null && action is not PadAction.Menu) return;
        if (_page == "trophies" && action != PadAction.Menu) { NavigateTrophies(action); return; }
        if (_page == "library" && action != PadAction.Menu) { NavigateLibrary(action); return; }
        if (action == PadAction.Menu) { if (_page == "settings") GuardUnsaved(ShowSystem); else ShowSystem(); return; }
        if (_page == "settings" && action is PadAction.Library or PadAction.Settings)
        {
            // On this page X saves what has been changed and Y discards it. Nothing is written until then.
            if (action == PadAction.Library) { if (SavePending() && _page == "settings") RefreshSettingsFocus(); }
            else AskDiscard();
            return;
        }
        if (action == PadAction.Settings && Selected is not null) { ShowSettings(Selected); return; }
        if (action == PadAction.Library) { OpenPage("library"); return; }
        if (_page == "settings") { NavigateSettings(action); return; }
        var focus = FocusManager?.GetFocusedElement() as Button;
        if (action is PadAction.Previous or PadAction.Next)
        {
            var index = Array.IndexOf(MainPages, _page);
            OpenPage(MainPages[Math.Clamp(index + (action == PadAction.Next ? 1 : -1), 0, MainPages.Length - 1)]); return;
        }
        if (action == PadAction.Back) { OpenPage("home"); return; }
        if (NavigateTabs(action, CurrentHomeTile ?? _actions.FirstOrDefault())) return;
        var tile = _tiles.IndexOf(focus!);
        if (tile >= 0)
        {
            var step = _page == "library" ? 6 : 1;
            if (action is PadAction.Left or PadAction.Right || _page == "library" && action is PadAction.Up or PadAction.Down)
            {
                var delta = action == PadAction.Left ? -1 : action == PadAction.Right ? 1 : action == PadAction.Up ? -step : step;
                var next = tile + delta;
                if (next < 0 && action == PadAction.Up) Focus(_actions.FirstOrDefault());
                else Focus(_tiles[Math.Clamp(next, 0, _tiles.Count - 1)]);
            }
            else if (action == PadAction.Up) Focus(_tabs[0]);
            else if (action == PadAction.Down) Focus(_actions.FirstOrDefault());
            else if (action == PadAction.Accept)
            {
                if (tile < _games.Count) { _selected = tile; Launch(); }
                else focus!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            }
            return;
        }
        var item = _actions.IndexOf(focus!);
        if (action == PadAction.Accept) focus?.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        else if (_page == "home" && item >= 0 && item < _homeRows.Count)
        {
            // Home has rows (buttons, cards, trophies); Up/Down move between rows and Left/Right stay inside one.
            var row = _homeRows[item]; var first = _homeRows.IndexOf(row); var count = _homeRows.Count(r => r == row);
            if (action == PadAction.Up) Focus(row == 0 ? CurrentHomeTile ?? _tabs[0] : _actions[_homeRows.IndexOf(row - 1)]);
            else if (action == PadAction.Down) { var next = _homeRows.IndexOf(row + 1); if (next >= 0) Focus(_actions[next]); }
            else if (action is PadAction.Left or PadAction.Right) Focus(_actions[first + Math.Clamp(item - first + (action == PadAction.Right ? 1 : -1), 0, count - 1)]);
        }
        else if (action == PadAction.Up) Focus(CurrentHomeTile ?? _tabs[0]);
        else if (action == PadAction.Down) Focus(_actions.ElementAtOrDefault(0));
        else if (action is PadAction.Left or PadAction.Right && _actions.Count > 0) Focus(_actions[Math.Clamp(item + (action == PadAction.Right ? 1 : -1), 0, _actions.Count - 1)]);
    }

    private void Launch()
    {
        if (Selected is { } game) Launch(game);
    }

    private async void Launch(Game game, string? activity = null)
    {
        if (_gameProcess is not null || _launching) return;
        _launching = true;
        try
        {
            var command = KytyBridge.Build(game.Path, game.TitleId, activity);
            _preferences.LastGame = game.Path;
            _preferences.Save();
            _audio.Sounds.Request(UiSound.Launch);
            await _audio.SuspendForGameAsync();
            if (_closing) return;
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in command.Environment)
                if (value is not null) env[key] = value;
            var logDir = System.IO.Path.Combine(Environment.GetEnvironmentVariable("KYTYPS5_STATE_ROOT") ?? Preferences.Root, "logs"); Directory.CreateDirectory(logDir);
            _logFile = System.IO.Path.Combine(logDir, $"{game.TitleId}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _logLines.Clear();

            // Close-on-launch handoff: exit the Avalonia/.NET GUI cleanly so ~250 MiB RAM + pinned GPU GTT
            // are completely released before the emulator starts; AppRun runs the game and reopens the GUI on exit.
            if (LauncherHandoff.Enabled && LauncherHandoff.HandoffDir is { } handoffDir)
            {
                LauncherHandoff.WriteRequest(handoffDir, new HandoffRequest
                {
                    Exe = command.Exe,
                    Args = [.. command.Arguments],
                    Env = env,
                    LogFile = _logFile,
                    GameName = game.Name,
                    TitleId = game.TitleId,
                    Activity = activity,
                });
                _launching = false;
                _closing = true;
                Close();
                return;
            }

            var info = new ProcessStartInfo(command.Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in command.Arguments) info.ArgumentList.Add(argument);
            foreach (var (key, value) in env) info.Environment[key] = value;
            var process = new Process { StartInfo = info };
            _gameProcess = process;
            // Stream to disk without accumulating a session-sized log in memory.
            using var writer = new StreamWriter(_logFile, false) { AutoFlush = true };
            void Log(object sender, DataReceivedEventArgs args)
            {
                if (args.Data is null) return;
                lock (writer) { writer.WriteLine(args.Data); _logLines.Enqueue(args.Data); while (_logLines.Count > 150) _logLines.Dequeue(); }
            }
            process.OutputDataReceived += Log; process.ErrorDataReceived += Log;
            if (!process.Start()) throw new IOException("Could not start the native runtime.");
            _launching = false;
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            _inputTimer.Interval = TimeSpan.FromMilliseconds(250); ShowHome();
            await process.WaitForExitAsync();
            process.WaitForExit();
            var code = process.ExitCode;
            process.OutputDataReceived -= Log; process.ErrorDataReceived -= Log;
            if (!_closing) await RestoreDashboardSdrAsync();
            process.Dispose(); _gameProcess = null;
            _inputTimer.Interval = TimeSpan.FromMilliseconds(33);
            if (_closing) return;
            _audio.Resume(); OpenPage("home"); Activate(); PlayMusic();
            if (activity is not null && code == 78)
                Message("Could not launch activity", "The selected legacy backend cannot launch activities. Use a current native or upscaler backend.");
            else if (code != 0) ShowGameError(game.Name, code, _logFile);
        }
        catch (Exception e)
        {
            _gameProcess?.Dispose(); _gameProcess = null; _inputTimer.Interval = TimeSpan.FromMilliseconds(33);
            _audio.Resume(); PlayMusic(); _audio.Sounds.Request(UiSound.Error);
            Message("Could not launch game", e.Message);
        }
        finally { _launching = false; }
    }

    private async Task RestoreDashboardSdrAsync()
    {
        if (Environment.GetEnvironmentVariable("KYTYPS5_LABWC_CONFIG") is null ||
            Environment.GetEnvironmentVariable("KYTYPS5_BUNDLE_ROOT") is not { } bundle) return;
        try
        {
            var info = new ProcessStartInfo(System.IO.Path.Combine(bundle, "bin/python3")) { UseShellExecute = false };
            info.ArgumentList.Add("-I");
            info.ArgumentList.Add(System.IO.Path.Combine(bundle, "session-hdr.py"));
            info.ArgumentList.Add("off");
            using var process = Process.Start(info);
            if (process is not null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode != 0) Console.Error.WriteLine("Could not restore SDR in the PS5 dashboard.");
            }
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(error.Message);
        }
    }

    private void StopGame() { try { _gameProcess?.Kill(true); } catch (InvalidOperationException) { } }
    private void PlayMusic()
    {
        if (_gameProcess is not null || _launching || _closing) return;
        var preview = !_preferences.GameMusicOff && Selected is { } game ? System.IO.Path.Combine(game.Folder, "sce_sys", "snd0.at9") : null;
        var usePreview = preview is not null && File.Exists(preview);
        _audio.Configure(_preferences.Audio, _preferences.GameMusicVolume / 100f, usePreview);
        _ = _audio.SelectMusicAsync(usePreview ? preview : null);
    }
}
