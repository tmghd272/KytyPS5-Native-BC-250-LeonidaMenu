using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    /// <summary>The console's "Game or App Error" screen, shown when a game session ends with a failure.</summary>
    private void ShowGameError(string gameName, int exitCode, string? logFile)
    {
        _audio.Sounds.Request(UiSound.Error);
        if (_modal is null) _returnFocus = FocusManager?.GetFocusedElement() as Control; else _scene.Children.Remove(_modal);
        _modalRows.Clear(); _editor = null; _modalKey = null;
        var layer = new Grid
        {
            Width = 1600, Height = 900,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(.2, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(.8, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#FF2B2D35"), 0), new GradientStop(Color.Parse("#FF0E1015"), 1) },
            },
        };
        // A soft light from the top left, like the console's error background.
        layer.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new RelativePoint(.16, 0, RelativeUnit.Relative), GradientOrigin = new RelativePoint(.16, 0, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(.5, RelativeUnit.Relative), RadiusY = new RelativeScalar(.8, RelativeUnit.Relative),
                GradientStops = new GradientStops { new GradientStop(Color.Parse("#40FFFFFF"), 0), new GradientStop(Color.Parse("#00FFFFFF"), 1) },
            },
        });
        var title = Text("Game or App Error", 38, weight: FontWeight.Light); title.HorizontalAlignment = HorizontalAlignment.Left; title.VerticalAlignment = VerticalAlignment.Top; title.Margin = new(80, 64, 0, 0);
        var code = Text($"Exit code {exitCode}", 20, "#AEB4C0", FontWeight.Light); code.HorizontalAlignment = HorizontalAlignment.Right; code.VerticalAlignment = VerticalAlignment.Top; code.Margin = new(0, 76, 81, 0);
        layer.Children.Add(title); layer.Children.Add(code);

        var game = _games.FirstOrDefault(candidate => candidate.Name == gameName);
        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 352, 0, 0), Spacing = 0 };
        var message = Text("Something went wrong with this game or app.", 26, weight: FontWeight.Light); message.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(message);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 62, 0, 0) };
        if (game is not null) row.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new(3), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, Child = new Image { Stretch = Stretch.UniformToFill, Source = GameIcon(game) } });
        var name = Text(gameName, 30, weight: FontWeight.Light); name.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(name);
        center.Children.Add(row);
        if (!string.IsNullOrEmpty(logFile))
        {
            var log = Text("Session log: " + logFile, 15, "#8C93A0"); log.HorizontalAlignment = HorizontalAlignment.Center; log.Margin = new(0, 34, 0, 0); log.TextWrapping = TextWrapping.Wrap; log.MaxWidth = 1100; log.TextAlignment = TextAlignment.Center;
            center.Children.Add(log);
        }
        layer.Children.Add(center);

        // A game that crashed with cheats or patches on: one button turns them off, without touching any file.
        if (game is not null)
        {
            var stored = KytyBridge.Load(game.TitleId, game.Path);
            if (stored.GetValueOrDefault("patchesOn", "1") != "0" && File.Exists(stored.GetValueOrDefault("patchFile", "")))
            {
                var off = Button("Disable cheats and patches", () => { }, "play");
                off.Click += (_, _) =>
                {
                    try { KytyBridge.UpdateProfile(game.TitleId, game.Path, values => values["patchesOn"] = "0", clearMenuPreferences: false); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { off.Content = "Could not save: " + e.Message; return; }
                    off.Content = "Cheats and patches disabled";
                };
                off.Width = 520; off.Height = 58; off.FontSize = 22; off.CornerRadius = new(29); off.BorderThickness = new(2);
                off.HorizontalAlignment = HorizontalAlignment.Center; off.VerticalAlignment = VerticalAlignment.Top; off.Margin = new(0, 684, 0, 0);
                off.HorizontalContentAlignment = HorizontalAlignment.Center; off.VerticalContentAlignment = VerticalAlignment.Center;
                layer.Children.Add(off); _modalRows.Add([off]);
            }
        }
        var ok = Button("OK", CloseModal, "play");
        ok.Width = 325; ok.Height = 65; ok.FontSize = 26; ok.FontWeight = FontWeight.SemiBold; ok.CornerRadius = new(33); ok.BorderThickness = new(3);
        ok.HorizontalAlignment = HorizontalAlignment.Center; ok.VerticalAlignment = VerticalAlignment.Top; ok.Margin = new(0, 762, 0, 0);
        ok.HorizontalContentAlignment = HorizontalAlignment.Center; ok.VerticalContentAlignment = VerticalAlignment.Center;
        layer.Children.Add(ok); _modalRows.Add([ok]);

        _modal = new Border { Child = layer, Opacity = 0, Transitions = Fade(220) };
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints();
        var shown = _modal; Avalonia.Threading.Dispatcher.UIThread.Post(() => shown.Opacity = 1, Avalonia.Threading.DispatcherPriority.Background);
        Focus(ok);
    }
}
