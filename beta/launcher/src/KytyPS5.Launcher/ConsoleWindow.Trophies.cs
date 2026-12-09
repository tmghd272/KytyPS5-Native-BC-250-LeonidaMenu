using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Animation;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private readonly List<Button> _trophyRows = [];
    private static readonly string[] GradeNames = ["", "Platinum", "Gold", "Silver", "Bronze"];
    private static readonly string[] GradeColors = ["", "#BFD4F2", "#E6C25A", "#C4CAD4", "#C98C5A"];

    private static string TrophyUserId(Game game) => KytyBridge.Load(game.TitleId, game.Path).GetValueOrDefault("userId", "1000");

    private static readonly string[] TrophySorts = ["Game Default", "Not Earned", "Earned Date (New - Old)", "Grade (Platinum - Bronze)"];
    private Grid? _trophyHost;
    private Button? _trophySort;
    private int _trophySortMode;
    private ScrollViewer? _trophyScroll;
    private Avalonia.Threading.DispatcherTimer? _listTimer;
    private string _trophiesFrom = "home";

    private async void ShowTrophies(Game game)
    {
        var set = await Task.Run(() => TrophyStore.Load(game, TrophyUserId(game), icons: true));
        if (_page is not ("home" or "library") || _modal is not null) return;
        if (set is null) { Message("No trophies", "This game has no readable trophy list."); return; }
        _trophiesFrom = _page;
        RemoveHomeHost();
        _page = "trophies"; _actions.Clear(); _tiles.Clear(); _trophyRows.Clear(); _backdrop.Opacity = .3; _trophySortMode = 0;
        SetActiveTab(-1);
        const double left = 143, width = 1314;
        var host = new Grid { Width = 1600, Height = 900, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
        // A soft spotlight from the top, as behind the console's trophy list.
        host.Children.Add(new Border { IsHitTestVisible = false, Background = new RadialGradientBrush
        {
            Center = new RelativePoint(.32, 0, RelativeUnit.Relative), GradientOrigin = new RelativePoint(.32, 0, RelativeUnit.Relative), RadiusX = new RelativeScalar(.55, RelativeUnit.Relative), RadiusY = new RelativeScalar(.7, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#30FFFFFF"), 0), new GradientStop(Color.Parse("#00FFFFFF"), 1) },
        } });
        host.Children.Add(new Border { IsHitTestVisible = false, Background = Brush("#66080A0F") });

        // Header: game icon and name on the left, progress, earned and cup counts on the right.
        var iconImage = new Border { Width = 50, Height = 50, CornerRadius = new(6), ClipToBounds = true, BorderBrush = Brush("#55FFFFFF"), BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(80, 57, 0, 0),
            Child = new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) } };
        host.Children.Add(iconImage);
        var title = Text(game.Name, 36, "#F1F3F6", FontWeight.Light); title.HorizontalAlignment = HorizontalAlignment.Left; title.VerticalAlignment = VerticalAlignment.Top; title.Margin = new(left, 58, 0, 0);
        host.Children.Add(title);
        StackPanel Stat(string label, Control value) { var box = new StackPanel { Spacing = 2 }; box.Children.Add(Text(label, 17, "#B5BCC8")); box.Children.Add(value); return box; }
        var stats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 54, 97, 0) };
        var progress = new StackPanel { Spacing = 4 }; progress.Children.Add(Text(set.Percentage + "%", 26));
        var track = new Grid { Width = 96, Height = 3 }; track.Children.Add(new Border { Background = Brush("#33FFFFFF") });
        track.Children.Add(new Border { Background = Brush("#E6E8EC"), Width = 96 * set.Percentage / 100.0, HorizontalAlignment = HorizontalAlignment.Left });
        progress.Children.Add(track);
        // The large platinum cup only appears once the platinum is earned.
        if (set.EarnedOf(1) > 0)
        {
            var platinum = Cup(GradeColors[1]); platinum.Width = 42; platinum.Height = 60; platinum.VerticalAlignment = VerticalAlignment.Top; platinum.Margin = new(0, 2, 0, 0);
            stats.Children.Add(platinum);
        }
        stats.Children.Add(Stat("Progress", progress));
        stats.Children.Add(Stat("Earned", Text($"{set.Earned}/{set.Total}", 26)));
        var cups = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 30, VerticalAlignment = VerticalAlignment.Bottom };
        for (var grade = 2; grade <= 4; grade++)
        {
            var one = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var cup = Cup(GradeColors[grade]); cup.Width = 30; cup.Height = 30;
            one.Children.Add(cup); one.Children.Add(Text(set.EarnedOf(grade).ToString(), 26, "#D5DAE3"));
            cups.Children.Add(one);
        }
        stats.Children.Add(cups);
        host.Children.Add(stats);
        // Names the group the focused trophy belongs to, like the console's heading above the list.
        var groupLabel = Text("All trophies: " + set.Total, 18, "#C9CED8"); groupLabel.HorizontalAlignment = HorizontalAlignment.Left; groupLabel.VerticalAlignment = VerticalAlignment.Top; groupLabel.Margin = new(left, 160, 0, 0);
        host.Children.Add(groupLabel);
        var sortLabel = Text("Sort by: " + TrophySorts[0], 18, "#C9CED8"); sortLabel.HorizontalAlignment = HorizontalAlignment.Right; sortLabel.VerticalAlignment = VerticalAlignment.Top; sortLabel.Margin = new(0, 160, 143, 0);
        host.Children.Add(sortLabel);

        var list = new StackPanel { Spacing = 22, Margin = new(4, 6, 40, 120) };
        var groupOf = new Dictionary<Button, string>();
        void Populate()
        {
            list.Children.Clear(); _trophyRows.Clear(); groupOf.Clear();
            var now = DateTimeOffset.Now;
            DateTimeOffset When(TrophyEntry t) => set.EarnedAt.TryGetValue(t.Id, out var at) ? at : DateTimeOffset.MinValue;
            var groups = new List<(string Name, List<TrophyEntry> Items)>();
            void Group(string name, IEnumerable<TrophyEntry> items) { var all = items.ToList(); if (all.Count > 0) groups.Add((name, all)); }
            var locked = set.Trophies.Where(t => !set.Unlocked.Contains(t.Id)).ToList();
            var earned = set.Trophies.Where(t => set.Unlocked.Contains(t.Id)).ToList();
            switch (_trophySortMode)
            {
                case 1:
                    Group("Not earned (with progress)", locked.Where(t => set.Percent(t) is not null).OrderByDescending(t => set.Percent(t)).ThenBy(t => t.Id));
                    Group("Not earned", locked.Where(t => set.Percent(t) is null).OrderBy(t => t.Hidden).ThenBy(t => t.Id));
                    Group("Earned", earned.OrderBy(t => t.Id));
                    break;
                case 2:
                    Group("Earned in the last 30 days", earned.Where(t => now - When(t) <= TimeSpan.FromDays(30)).OrderByDescending(When));
                    Group("Earned earlier", earned.Where(t => now - When(t) > TimeSpan.FromDays(30)).OrderByDescending(When));
                    Group("Not earned", locked.OrderBy(t => t.Hidden).ThenBy(t => t.Id));
                    break;
                case 3:
                    for (var grade = 1; grade <= 4; grade++) Group(GradeNames[grade], set.Trophies.Where(t => t.Grade == grade).OrderBy(t => t.Id));
                    break;
                default:
                    Group("All trophies", set.Trophies.OrderBy(t => t.Id));
                    break;
            }
            foreach (var (name, items) in groups)
            {
                var heading = $"{name}: {items.Count}";
                if (_trophySortMode != 0)
                {
                    var header = Text(heading, 20, "#C9CED8"); header.Margin = new(6, 4, 0, -6);
                    list.Children.Add(header);
                }
                foreach (var trophy in items)
                {
                    var row = TrophyRow(set, trophy, game);
                    groupOf[row] = heading;
                    NoAutoScroll(row);
                    row.GotFocus += (_, _) => { groupLabel.Text = heading; ScrollToRow(row); };
                    _trophyRows.Add(row); list.Children.Add(row);
                }
            }
            groupLabel.Text = groups.Count > 0 ? $"{groups[0].Name}: {groups[0].Items.Count}" : "";
            if (_trophySortMode == 0) groupLabel.Text = "All trophies: " + set.Total;
        }
        Populate();
        var scroll = new ScrollViewer { Content = list, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Width = width + 40, Margin = new(left - 4, 200, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
        host.Children.Add(scroll);

        // The round button at the left opens the sort menu.
        var sort = Button("", () =>
        {
            ShowSortMenu(choice => { _trophySortMode = choice; sortLabel.Text = "Sort by: " + TrophySorts[choice]; Populate(); scroll.Offset = default; });
        }, "round");
        sort.Width = 56; sort.Height = 56; sort.HorizontalAlignment = HorizontalAlignment.Left; sort.VerticalAlignment = VerticalAlignment.Top; sort.Margin = new(66, 200, 0, 0);
        sort.Content = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M3,4 L19,4 M3,10 L15,10 M3,16 L11,16 M17,10 L17,19 M14,16 L17,19 L20,16"), Stroke = Brush("#F5F6FA"), StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 26, Height = 26, Stretch = Stretch.Uniform };
        _trophySort = sort; host.Children.Add(sort);

        var position = _layoutGrid is null ? -1 : _scene.Children.IndexOf(_layoutGrid);
        // The page fades in while the list rises a little into place.
        host.Opacity = 0; host.Transitions = Fade(260);
        scroll.RenderTransform = TransformOperations.Parse("translateY(28px)");
        scroll.Transitions = new() { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        if (position >= 0) _scene.Children.Insert(position, host); else _scene.Children.Add(host);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { host.Opacity = 1; scroll.RenderTransform = TransformOperations.Parse("translateY(0px)"); }, Avalonia.Threading.DispatcherPriority.Background);
        _trophyHost = host; _body.Content = null; UpdateHints();
        _trophyScroll = scroll;
        Focus(_trophyRows.FirstOrDefault());
    }

    /// <summary>The sort menu beside the round button: the current choice is ticked, picking one applies it at once.</summary>
    private void ShowSortMenu(Action<int> choose)
    {
        if (_modal is not null || _trophySort is null) return;
        _audio.Sounds.Request(UiSound.Open);
        _returnFocus = _trophySort; _modalRows.Clear(); _editor = null;
        var stack = new StackPanel { Spacing = 2 };
        var title = Text("Sort by", 18, "#C9CED8"); title.Margin = new(22, 14, 0, 8);
        stack.Children.Add(title);
        for (var i = 0; i < TrophySorts.Length; i++)
        {
            var index = i;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            line.Children.Add(new TextBlock { Text = i == _trophySortMode ? "✓" : "", Width = 28, FontSize = 22 });
            line.Children.Add(Text(TrophySorts[i], 23));
            var item = Button("", () => { CloseModal(); choose(index); }, "menuItem");
            item.Content = line; item.Padding = new(18, 0);
            _modalRows.Add([item]); stack.Children.Add(item);
        }
        var layer = new Grid { Width = 1600, Height = 900 };
        layer.Children.Add(new Border { Background = Brush("#80060709") });
        var card = new Border { Background = Brush("#F01D2027"), CornerRadius = new(8), Padding = new(3, 3, 3, 8), Width = 520, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new(66 + 56 + 14, 188, 0, 0), Child = stack, RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative) };
        card.RenderTransform = TransformOperations.Parse("scale(.94)");
        card.Transitions = new() { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        Avalonia.Threading.Dispatcher.UIThread.Post(() => card.RenderTransform = TransformOperations.Parse("scale(1)"), Avalonia.Threading.DispatcherPriority.Background);
        layer.Children.Add(card);
        _modal = new Border { Child = layer };
        _modal.Opacity = 0; _modal.Transitions = Fade(150);
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints();
        var shown = _modal; Avalonia.Threading.Dispatcher.UIThread.Post(() => shown.Opacity = 1, Avalonia.Threading.DispatcherPriority.Background);
        Focus(_modalRows[Math.Clamp(_trophySortMode, 0, _modalRows.Count - 1)][0]);
    }

    /// <summary>The console's Information card for a trophy: its art, details, grade and trophy set, with Options and Show Hidden Information prompts under it.</summary>
    private bool ShowTrophyInfo(bool reveal = false)
    {
        var source = (reveal ? _returnFocus : FocusManager?.GetFocusedElement()) as Avalonia.Controls.Button;
        if (source is not { Tag: ValueTuple<TrophySet, TrophyEntry, Game> info } || (_modal is not null && !reveal)) return false;
        var (set, trophy, game) = info;
        if (_modal is not null) { _scene.Children.Remove(_modal); _modal = null; }
        var earned = set.Unlocked.Contains(trophy.Id);
        var hiddenTrophy = trophy.Hidden && !earned;
        var concealed = hiddenTrophy && !reveal;
        var onHome = _page == "home";
        if (!reveal) _audio.Sounds.Request(UiSound.Open);
        _returnFocus = source; _modalRows.Clear(); _editor = null;

        // Header: the game icon only appears on the Home page, like the console.
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new(20, 21, 20, 0), VerticalAlignment = VerticalAlignment.Top };
        if (onHome) head.Children.Add(new Border { Width = 39, Height = 39, CornerRadius = new(3), ClipToBounds = true, Child = new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) } });
        var heading = Text("Information", 23, weight: FontWeight.Light); heading.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(heading);

        // Art, name and description sit on the rows below and are clipped under the header when they run long.
        Control art;
        if (earned && trophy.Icon is { } png)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            try { using var stream = new MemoryStream(png); image.Source = Bitmap.DecodeToWidth(stream, 320); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or InvalidOperationException) { }
            art = new Border { Width = 153, Height = 153, CornerRadius = new(3), ClipToBounds = true, Child = image };
        }
        else
        {
            var glyph = new Grid();
            var cup = Cup("#F5F6FA"); cup.Width = 68; cup.Height = 68; cup.HorizontalAlignment = HorizontalAlignment.Left; cup.VerticalAlignment = VerticalAlignment.Top; cup.Margin = new(37, 37, 0, 0);
            var padlock = Padlock(38); padlock.HorizontalAlignment = HorizontalAlignment.Right; padlock.VerticalAlignment = VerticalAlignment.Bottom; padlock.Margin = new(0, 0, 36, 37);
            glyph.Children.Add(cup); glyph.Children.Add(padlock);
            art = new Border { Width = 153, Height = 153, CornerRadius = new(3), Background = Brush("#262B3A"), Child = glyph };
        }
        art.HorizontalAlignment = HorizontalAlignment.Center;
        var top = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        top.Children.Add(art);
        var name = Text(concealed ? "Hidden trophy" : trophy.Name, 27, weight: FontWeight.Light); name.TextWrapping = TextWrapping.Wrap; name.TextAlignment = TextAlignment.Center; name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new(24, 24, 24, 0);
        top.Children.Add(name);
        var hasDescription = !concealed && trophy.Description.Length > 0;
        if (hasDescription)
        {
            var description = Text(trophy.Description, 21, "#D3D8E0", FontWeight.Light); description.TextWrapping = TextWrapping.Wrap; description.TextAlignment = TextAlignment.Center; description.HorizontalAlignment = HorizontalAlignment.Center; description.Margin = new(32, 14, 32, 0);
            top.Children.Add(description);
        }
        top.Margin = new(0, 0, 0, hasDescription ? 13 : 28);
        var topHost = new Border { ClipToBounds = true, Child = top };
        Grid.SetRow(topHost, 1);

        // The three detail rows: status or progress, grade, and the trophy set.
        Control Detail(Control? icon, string value, string label)
        {
            var row = new Grid { ColumnDefinitions = new("90,*"), Height = 108 };
            if (icon is not null) { icon.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = VerticalAlignment.Center; icon.Margin = new(20, 0, 0, 0); row.Children.Add(icon); }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new(0, 0, 14, 0) };
            text.Children.Add(Text(value, 26, weight: FontWeight.Light)); text.Children.Add(Text(label, 19, "#B5BCC8", FontWeight.Light));
            Grid.SetColumn(text, 1); row.Children.Add(text);
            return row;
        }
        Control Divider() => new Border { Height = 1, Background = Brush("#33FFFFFF"), Margin = new(90, 0, 20, 0) };
        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 10) };
        if (!concealed && !earned && trophy.Progressive && trophy.Target > 0) rows.Children.Add(Detail(null, $"{set.Current(trophy)}/{trophy.Target}", "Progress"));
        else if (earned && set.EarnedAt.TryGetValue(trophy.Id, out var earnedAt))
            rows.Children.Add(Detail(null, "Earned  |  " + earnedAt.ToString("d/MM/yyyy  h:mm tt", System.Globalization.CultureInfo.InvariantCulture), "Status"));
        else rows.Children.Add(Detail(null, earned ? "Earned" : "Not earned", "Status"));
        rows.Children.Add(Divider());
        var gradeCup = Cup(concealed ? "#6B707A" : GradeColors[trophy.Grade]); gradeCup.Width = 30; gradeCup.Height = 36;
        rows.Children.Add(Detail(gradeCup, concealed ? "Hidden trophy" : GradeNames[trophy.Grade], "Grade"));
        rows.Children.Add(Divider());
        rows.Children.Add(Detail(new Border { Width = 53, Height = 53, CornerRadius = new(3), ClipToBounds = true, Child = new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) } }, game.Name, "Trophy set"));
        Grid.SetRow(rows, 2);

        var content = new Grid { RowDefinitions = new("Auto,*,Auto") };
        content.Children.Add(head); content.Children.Add(topHost); content.Children.Add(rows);
        var panel = new Border { Background = Brush("#FF212630"), CornerRadius = new(10), Width = earned ? 543 : 433, Height = 675, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(70, 155, 0, 0), ClipToBounds = true, Child = content };
        var layer = new Grid { Width = 1600, Height = 900 };
        layer.Children.Add(new Border { Background = Brush("#A0060709") });
        layer.Children.Add(panel);

        // Prompts under the card: Options (Home page) goes to the trophy list; Square reveals a hidden trophy.
        Control? hint = null;
        Avalonia.Controls.Button? go = null;
        Control Hint(string glyph, string label)
        {
            var round = glyph is not ("≡" or "+");
            var chipText = Text(glyph, round ? 16 : 22, "#1B1F27", FontWeight.Bold); chipText.HorizontalAlignment = HorizontalAlignment.Center; chipText.VerticalAlignment = VerticalAlignment.Center;
            var chip = new Border { Width = 28, Height = 28, CornerRadius = new(round ? 14 : 7), Background = Brush("#C9CED8"), VerticalAlignment = VerticalAlignment.Center, Child = chipText };
            var text = Text(label, 22, weight: FontWeight.SemiBold); text.VerticalAlignment = VerticalAlignment.Center;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 0, 12, 0), Children = { chip, text } };
            return new Border { Width = 433, Height = 36, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(70, 845, 0, 0), Child = line };
        }
        if (concealed) hint = Hint(_pad.LibraryLabel == "Square" ? "□" : _pad.LibraryLabel, "Show Hidden Information");
        else if (onHome) hint = Hint(_pad.OptionsLabel == "+" ? "+" : "≡", _pad.OptionsLabel);
        if (hint is not null) layer.Children.Add(hint);
        void ToggleGo()
        {
            if (go is null)
            {
                _audio.Sounds.Request(UiSound.Open);
                go = Button("Go to Trophies", () => { CloseModal(); ShowTrophies(game); }, "menuItem");
                go.Width = 250; go.Height = 70; go.Padding = new(0); go.FontSize = 26; go.ClipToBounds = false; go.HorizontalContentAlignment = HorizontalAlignment.Center; go.VerticalContentAlignment = VerticalAlignment.Center;
                go.HorizontalAlignment = HorizontalAlignment.Left; go.VerticalAlignment = VerticalAlignment.Top; go.Margin = new(517, 765, 0, 0);
                if (hint is not null) hint.IsVisible = false;
                layer.Children.Add(go); _modalRows.Clear(); _modalRows.Add([go]); Focus(go);
            }
            else
            {
                layer.Children.Remove(go); go = null; _modalRows.Clear();
                if (hint is not null) hint.IsVisible = true;
            }
        }
        _modalKey = pressed =>
        {
            if (pressed == PadAction.Options) { if (onHome) ToggleGo(); return true; }
            if (pressed == PadAction.Library && concealed) { ShowTrophyInfo(true); return true; }
            return false;
        };

        _modal = new Border { Child = layer };
        if (!reveal)
        {
            // The card slides in from the left edge while the page dims.
            panel.RenderTransform = TransformOperations.Parse("translateX(-48px)");
            panel.Transitions = new() { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(280), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
            Avalonia.Threading.Dispatcher.UIThread.Post(() => panel.RenderTransform = TransformOperations.Parse("translateX(0px)"), Avalonia.Threading.DispatcherPriority.Background);
            _modal.Opacity = 0; _modal.Transitions = Fade(150);
        }
        _scene.Children.Add(_modal);
        _modalBack = () => { if (go is not null) ToggleGo(); else CloseModal(); };
        UpdateHints();
        var shown = _modal; if (!reveal) Avalonia.Threading.Dispatcher.UIThread.Post(() => shown.Opacity = 1, Avalonia.Threading.DispatcherPriority.Background);
        return true;
    }

    private Button TrophyRow(TrophySet set, TrophyEntry trophy, Game game)
    {
        var earned = set.Unlocked.Contains(trophy.Id);
        var concealed = trophy.Hidden && !earned;
        var percent = earned ? null : set.Percent(trophy);
        var tint = Color.Parse(GradeColors[trophy.Grade]);
        var grid = new Grid { ColumnDefinitions = new("152,*,1,28,*"), Height = 137 };
        Control icon;
        if (earned && trophy.Icon is { } png)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            try { using var stream = new MemoryStream(png); image.Source = Bitmap.DecodeToWidth(stream, 192); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or InvalidOperationException) { }
            icon = new Border { Width = 97, Height = 97, CornerRadius = new(5), ClipToBounds = true, BorderBrush = Brush("#55FFFFFF"), BorderThickness = new(1), Child = image };
        }
        else
        {
            // Locked trophies show a cup with a padlock, plus their progress when they have one; hidden ones show only the cup.
            var glyph = new Grid { Width = 97, Height = 97 };
            var cup = Cup("#EEF0F4"); var padlock = Padlock(percent is null ? 30 : 16);
            if (percent is { } value)
            {
                // A small cup and padlock with the percentage next to them, never on top of each other.
                var mark = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
                cup.Width = 32; cup.Height = 32; cup.HorizontalAlignment = HorizontalAlignment.Left; cup.VerticalAlignment = VerticalAlignment.Top;
                padlock.HorizontalAlignment = HorizontalAlignment.Right; padlock.VerticalAlignment = VerticalAlignment.Bottom;
                mark.Children.Add(cup); mark.Children.Add(padlock);
                var label = Text(value + "%", 21, "#F5F6FA", FontWeight.SemiBold); label.VerticalAlignment = VerticalAlignment.Center;
                glyph.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { mark, label } });
            }
            else
            {
                cup.Width = 54; cup.Height = 54; cup.HorizontalAlignment = HorizontalAlignment.Center; cup.VerticalAlignment = VerticalAlignment.Center; cup.Margin = new(0, 0, 8, 6);
                padlock.HorizontalAlignment = HorizontalAlignment.Right; padlock.VerticalAlignment = VerticalAlignment.Bottom; padlock.Margin = new(0, 0, 14, 14);
                glyph.Children.Add(cup); glyph.Children.Add(padlock);
            }
            icon = new Border { Width = 97, Height = 97, CornerRadius = new(5), Background = Brush("#3A3F49"), Child = glyph };
        }
        icon.HorizontalAlignment = HorizontalAlignment.Left; icon.VerticalAlignment = VerticalAlignment.Center; icon.Margin = new(27, 0, 0, 0);
        grid.Children.Add(icon);

        var labels = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 26, 0, 0) };
        labels.Children.Add(Text(concealed ? "Hidden trophy" : trophy.Name, 26, "#F5F6FA", FontWeight.SemiBold));
        if (!concealed)
        {
            var gradeLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var cup = Cup(GradeColors[trophy.Grade]); cup.Width = 18; cup.Height = 18;
            gradeLine.Children.Add(cup); gradeLine.Children.Add(Text(GradeNames[trophy.Grade], 20, "#B5BCC8"));
            labels.Children.Add(gradeLine);
        }
        Grid.SetColumn(labels, 1); grid.Children.Add(labels);
        if (earned && set.EarnedAt.TryGetValue(trophy.Id, out var earnedAt))
        {
            var date = Text(earnedAt.ToString("d/MM/yyyy h:mm tt", System.Globalization.CultureInfo.InvariantCulture), 18, "#B5BCC8");
            date.HorizontalAlignment = HorizontalAlignment.Right; date.VerticalAlignment = VerticalAlignment.Top; date.Margin = new(0, 28, 26, 0);
            Grid.SetColumn(date, 1); grid.Children.Add(date);
        }
        var divider = new Border { Background = Brush("#22FFFFFF"), Margin = new(0, 24, 0, 24) };
        Grid.SetColumn(divider, 2); grid.Children.Add(divider);
        if (!concealed && trophy.Description.Length > 0)
        {
            var description = Text(trophy.Description, 19, "#B5BCC8"); description.TextWrapping = TextWrapping.Wrap; description.MaxWidth = 430;
            description.VerticalAlignment = VerticalAlignment.Top; description.HorizontalAlignment = HorizontalAlignment.Left; description.Margin = new(0, 28, 0, 0);
            Grid.SetColumn(description, 4); grid.Children.Add(description);
        }
        var layers = new Grid();
        if (!concealed)
            layers.Children.Add(new Border { IsHitTestVisible = false, CornerRadius = new(12), Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
                GradientStops = new GradientStops { new GradientStop(Color.FromArgb(0, tint.R, tint.G, tint.B), .62), new GradientStop(Color.FromArgb(96, tint.R, tint.G, tint.B), 1) },
            } });
        layers.Children.Add(grid);
        var row = Button("", () => ShowTrophyInfo(), "trophyRow");
        row.Content = layers; row.Tag = (set, trophy, game);
        Avalonia.Automation.AutomationProperties.SetName(row, concealed ? "Hidden trophy" : trophy.Name);
        return row;
    }

    private void NavigateTrophies(PadAction action)
    {
        if (action == PadAction.Back) { OpenPage(_trophiesFrom); return; }
        var focused = FocusManager?.GetFocusedElement() as Button;
        if (_trophySort is not null && focused == _trophySort)
        {
            if (action is PadAction.Right or PadAction.Down) Focus(_trophyRows.FirstOrDefault());
            else if (action == PadAction.Accept) _trophySort.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            return;
        }
        var index = _trophyRows.IndexOf(focused!);
        if (index < 0) { Focus(_trophyRows.FirstOrDefault()); return; }
        if (action == PadAction.Accept) { focused!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); return; }
        if (action == PadAction.Left || action == PadAction.Up && index == 0) { Focus(_trophySort); return; }
        var step = action switch { PadAction.Up => -1, PadAction.Down => 1, PadAction.Previous => -4, PadAction.Next => 4, _ => 0 };
        if (step == 0) return;
        var row = _trophyRows[Math.Clamp(index + step, 0, _trophyRows.Count - 1)];
        Focus(row);
    }

    /// <summary>Keeps the focused row inside the visible list, easing the scroll instead of jumping.</summary>
    private void ScrollToRow(Button row)
    {
        if (_trophyScroll is not { Content: Control list } scroll) return;
        var top = row.TranslatePoint(new Point(0, 0), list)?.Y;
        if (top is null) return;
        var offset = scroll.Offset.Y; var view = scroll.Viewport.Height; var height = row.Bounds.Height;
        double target = offset;
        if (top.Value - 24 < offset) target = Math.Max(0, top.Value - 24);
        else if (top.Value + height + 90 > offset + view) target = top.Value + height + 90 - view; // stays clear of the prompts along the bottom
        if (Math.Abs(target - offset) < 1) return;
        _listTimer?.Stop();
        _listTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _listTimer.Tick += (_, _) =>
        {
            var distance = target - scroll.Offset.Y;
            if (Math.Abs(distance) < 1) { scroll.Offset = new Vector(0, target); _listTimer?.Stop(); return; }
            scroll.Offset = new Vector(0, scroll.Offset.Y + distance * .3);
        };
        _listTimer.Start();
    }
}
