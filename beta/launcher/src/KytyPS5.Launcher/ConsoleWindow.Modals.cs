using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private Border? _modal;
    private readonly List<List<Button>> _modalRows = [];
    private Control? _returnFocus;
    private TextBox? _editor;
    private Action? _modalBack;
    private Func<PadAction, bool>? _modalKey;

    private StackPanel BeginModal(string title, string description)
    {
        _audio.Sounds.Request(UiSound.Dialog);
        if (_modal is null) _returnFocus = FocusManager?.GetFocusedElement() as Control;
        else _scene.Children.Remove(_modal);
        _modalRows.Clear(); _editor = null; _modalKey = null;
        var stack = new StackPanel { Spacing = 18 };
        var heading = Text(title, 39, weight: FontWeight.Light); heading.HorizontalAlignment = HorizontalAlignment.Center; heading.TextAlignment = TextAlignment.Center;
        stack.Children.Add(heading);
        if (!string.IsNullOrEmpty(description))
        {
            var sub = Text(description, 19, "#C3C8D0"); sub.HorizontalAlignment = HorizontalAlignment.Center; sub.TextAlignment = TextAlignment.Center;
            stack.Children.Add(sub);
        }
        var layout = new Grid { RowDefinitions = new("*,Auto") };
        layout.Children.Add(stack);
        _modal = new Border { Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new GradientStop(Color.Parse("#F2373A42"), 0), new GradientStop(Color.Parse("#F2202227"), 1) },
        }, Padding = new(90, 42), Child = layout };
        _scene.Children.Add(_modal); _modalBack = CloseModal; UpdateHints(); return stack;
    }

    private void CloseModal()
    {
        if (_modal is not null) _audio.Sounds.Request(UiSound.Close);
        if (_modal is not null) _scene.Children.Remove(_modal);
        _modal = null; _editor = null; _modalBack = null; _modalKey = null; _modalRows.Clear(); UpdateHints();
        Focus(_returnFocus ?? (_page == "settings" ? _categories.ElementAtOrDefault(_category) : _tiles.ElementAtOrDefault(_selected)));
    }

    private void ModalButtons(StackPanel stack, params (string Label, Action Action)[] actions)
    {
        var buttons = new List<Button>();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var dialog = stack.HorizontalAlignment == HorizontalAlignment.Center;
        if (dialog) { row.HorizontalAlignment = HorizontalAlignment.Center; row.Margin = new(0, 14, 0, 0); }
        foreach (var (label, action) in actions)
        {
            var button = Button(label, action, dialog ? "dlg" : ""); buttons.Add(button); row.Children.Add(button);
        }
        _modalRows.Add(buttons); stack.Children.Add(row);
    }

    /// <summary>Small questions and notices sit on a centred card instead of the left edge of the screen.</summary>
    private StackPanel BeginDialog(string title, string description)
    {
        var stack = BeginModal(title, description);
        stack.Spacing = 14; stack.Width = 680; stack.HorizontalAlignment = HorizontalAlignment.Center;
        if (stack.Parent is Grid layout)
        {
            layout.Children.Remove(stack);
            layout.Children.Add(new Border
            {
                Width = 800, Padding = new(60, 46), CornerRadius = new(24),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Brush("#CC15171B"), BorderBrush = Brush("#26FFFFFF"), BorderThickness = new(1),
                Child = stack,
            });
        }
        return stack;
    }

    private void Message(string title, string description)
    {
        _audio.Sounds.Request(UiSound.Error);
        var stack = BeginDialog(title, description); ModalButtons(stack, ("OK", CloseModal)); Focus(_modalRows[0][0]);
    }

    private void Confirm(string title, string description, string confirm, Action action)
    {
        var stack = BeginDialog(title, description);
        ModalButtons(stack, ("Cancel", CloseModal), (confirm, () => { CloseModal(); action(); })); Focus(_modalRows[0][0]);
    }

    private void EditText(string title, string value, Action<string> save, bool multiline = false, bool browse = false)
    {
        var stack = BeginModal(title, _pad.Connected ? $"Use the on-screen keys or select the text field to type. {_pad.NextLabel}: Save. {_pad.PreviousLabel}: Delete. Shift: capitals and symbols." : "Use the on-screen keys or select the text field to type. Shift: capitals and symbols.");
        stack.Spacing = 12;
        var editor = new TextBox { Text = value, AcceptsReturn = multiline, Height = multiline ? 152 : 68,
            TextWrapping = TextWrapping.Wrap, CaretIndex = value.Length };
        _editor = editor; stack.Children.Add(editor);
        void Insert(string text)
        {
            var original = editor.Text ?? "";
            var start = Math.Clamp(Math.Min(editor.SelectionStart, editor.SelectionEnd), 0, original.Length);
            var end = Math.Clamp(Math.Max(editor.SelectionStart, editor.SelectionEnd), start, original.Length);
            if (start == end) start = end = Math.Clamp(editor.CaretIndex, 0, original.Length);
            editor.Text = original[..start] + text + original[end..];
            editor.CaretIndex = start + text.Length; editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex;
        }
        void Delete()
        {
            var original = editor.Text ?? ""; var index = Math.Clamp(editor.CaretIndex, 0, original.Length);
            if (index > 0) { editor.Text = original.Remove(index - 1, 1); editor.CaretIndex = index - 1; editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex; }
        }
        var keys = new StackPanel { Spacing = 9, Margin = new(0, 8) };
        var shifted = false;
        var letters = new List<(Button Button, char Character)>();
        char Shift(char character)
        {
            return character switch {
                '1' => '!', '2' => '@', '3' => '#', '4' => '$', '5' => '%', '6' => '^', '7' => '&',
                '8' => '*', '9' => '(', '0' => ')', '-' => '_', '=' => '+', '[' => '{', ']' => '}',
                ';' => ':', ':' => '`', '\'' => '"', ',' => '<', '.' => '>', '/' => '?', '\\' => '|', '#' => '~',
                _ => char.ToUpperInvariant(character) };
        }
        foreach (var line in new[] { "1234567890-_=", "qwertyuiop[]", "asdfghjkl;:'", "zxcvbnm,./\\#" })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            var buttons = new List<Button>();
            foreach (var character in line)
            {
                var key = Button(character.ToString(), () => Insert((shifted ? Shift(character) : character).ToString()), "key");
                key.Width = 86; row.Children.Add(key); buttons.Add(key); letters.Add((key, character));
            }
            keys.Children.Add(row); _modalRows.Add(buttons);
        }
        stack.Children.Add(keys);
        var tools = new StackPanel();
        var actions = new List<(string, Action)> {
            ("Shift", () => { shifted = !shifted; foreach (var (key, character) in letters) key.Content = (shifted ? Shift(character) : character).ToString(); }),
            ("Space", () => Insert(" ")), ("⌫  Delete", Delete), ("@", () => Insert("@")), ("$", () => Insert("$")),
            ("%", () => Insert("%")), ("+", () => Insert("+")),
            ("←", () => { editor.CaretIndex = Math.Max(0, editor.CaretIndex - 1); editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex; }),
            ("→", () => { editor.CaretIndex = Math.Min(editor.Text?.Length ?? 0, editor.CaretIndex + 1); editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex; }),
            ("Clear", () => { editor.Text = ""; editor.CaretIndex = 0; }) };
        if (multiline) actions.Add(("New line", () => Insert("\n")));
        ModalButtons(tools, actions.ToArray()); stack.Children.Add(tools);
        var footer = new List<(string, Action)> { ("Cancel", CloseModal), ("Save", () => { var text = editor.Text ?? ""; CloseModal(); save(text); }) };
        if (browse) footer.Insert(1, ("Browse…", () =>
        {
            var current = editor.Text ?? "";
            var initial = Directory.Exists(current) ? current : System.IO.Path.GetDirectoryName(current);
            BrowseFolder(Directory.Exists(initial) ? initial! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                path => EditText(title, path, save, multiline, browse), true,
                () => EditText(title, current, save, multiline, browse));
        }));
        ModalButtons(stack, footer.ToArray());
        _deleteCharacter = Delete;
        Focus(_modalRows[0][0]);
    }
    private Action? _deleteCharacter;

    private void BrowseFolder(string folder, Action<string> selected, bool files = false, Action? back = null, int offset = 0)
    {
        var stack = BeginModal(files ? "Choose a File or Folder" : "Add Games", folder);
        stack.Spacing = 12;
        stack.Children.Insert(2, Text(files ? "Open a folder to look inside it, or choose one with the file manager." : "Open a folder to look inside it, then add the folder that holds your games.", 17, "#9AA1AD"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        void Leave() { if (back is not null) back(); else CloseModal(); }
        ModalButtons(stack,
            (files ? "Select This Folder" : "Add This Folder", () => { CloseModal(); selected(folder); }),
            ("File Manager…", () => PickWithFileManager(folder, files, selected, () => BrowseFolder(folder, selected, files, back, offset))),
            ("←  Parent Folder", () => BrowseFolder(Directory.GetParent(folder)?.FullName ?? folder, selected, files, back)),
            ("Home Folder", () => BrowseFolder(home, selected, files, back)),
            ("Cancel", Leave));
        var entries = new StackPanel { Spacing = 2 };
        Button Entry(string name, bool directory, Action action)
        {
            var row = Button(name, action, "psRow");
            var line = new Grid { ColumnDefinitions = new("56,*"), Margin = new(8, 0, 12, 0) };
            var icon = Text(directory ? "▸" : "", 20, "#C9CED8"); icon.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = VerticalAlignment.Center;
            var label = Text(name, 22, "#F5F6FA"); label.VerticalAlignment = VerticalAlignment.Center; label.TextTrimming = TextTrimming.CharacterEllipsis; Grid.SetColumn(label, 1);
            line.Children.Add(icon); line.Children.Add(label);
            row.Content = line; row.MinHeight = 62; entries.Children.Add(row); _modalRows.Add([row]);
            return row;
        }
        try
        {
            var directories = Directory.EnumerateDirectories(folder).Where(p => !System.IO.Path.GetFileName(p).StartsWith('.'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
            var paths = directories.Concat(Directory.EnumerateFiles(folder)
                .Where(p => files || GameArchive.IsGameFile(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            var page = paths.Skip(offset).Take(151).ToList();
            foreach (var path in page.Take(150))
            {
                var directory = Directory.Exists(path);
                Entry(System.IO.Path.GetFileName(path), directory, () =>
                {
                    if (directory) BrowseFolder(path, selected, files, back);
                    else { CloseModal(); selected(path); }
                });
            }
            if (page.Count == 0) entries.Children.Add(Text("This folder has no game files or subfolders.", 19, "#9AA1AD"));
            if (page.Count > 150) Entry("Next Page  →", false, () => BrowseFolder(folder, selected, files, back, offset + 150));
            if (offset > 0) Entry("←  Previous Page", false, () => BrowseFolder(folder, selected, files, back, Math.Max(0, offset - 150)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { entries.Children.Add(Text(e.Message, 19, "#9AA1AD")); }
        stack.Children.Add(new ScrollViewer { Content = entries, Height = 590 });
        _modalBack = Leave;
        Focus(_modalRows.ElementAtOrDefault(1)?.FirstOrDefault() ?? _modalRows[0][0]);
    }

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Any(dir => File.Exists(System.IO.Path.Combine(dir, tool)));

    /// <summary>Opens the desktop's own file chooser (KDE or GTK) and returns the folder or file picked there.</summary>
    private async void PickWithFileManager(string start, bool files, Action<string> selected, Action back)
    {
        var tool = new[] { "kdialog", "zenity", "qarma" }.FirstOrDefault(OnPath);
        if (tool is null) { Message("File Manager Unavailable", "No file chooser was found. Install kdialog or zenity, or use the folder list instead."); return; }
        var stack = BeginModal("File Manager Open", "Choose in the file manager window. This screen continues when you close it.");
        Process? process = null; var cancelled = false;
        void Cancel() { cancelled = true; try { process?.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        ModalButtons(stack, ("Cancel", Cancel)); _modalBack = Cancel; Focus(_modalRows[0][0]);
        var pending = _modal; string? picked = null;
        try
        {
            var info = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true };
            if (tool == "kdialog") { info.ArgumentList.Add(files ? "--getopenfilename" : "--getexistingdirectory"); info.ArgumentList.Add(start + "/"); }
            else
            {
                info.ArgumentList.Add("--file-selection"); if (!files) info.ArgumentList.Add("--directory");
                info.ArgumentList.Add("--filename=" + start + "/"); info.ArgumentList.Add(files ? "--title=Choose a file or folder" : "--title=Choose a games folder");
            }
            process = Process.Start(info);
            if (process is not null)
            {
                var output = await process.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync();
                if (process.ExitCode == 0 && !cancelled) picked = output.Trim();
                process.Dispose();
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (_modal == pending) Message("File Manager Unavailable", e.Message);
            return;
        }
        if (_modal != pending || _closing) return;
        if (!string.IsNullOrEmpty(picked) && (Directory.Exists(picked) || File.Exists(picked))) { CloseModal(); selected(picked); }
        else back();
    }

    private async void ShowActivities(Game game)
    {
        var loading = BeginModal("Launch activity", "Reading the game's activities…");
        var pending = _modal;
        ModalButtons(loading, ("Cancel", CloseModal));
        Focus(_modalRows[0][0]);
        string[] activities;
        try
        {
            activities = await KytyBridge.ListActivitiesAsync(game);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (_modal == pending && !_closing) Message("Could not read activities", e.Message);
            return;
        }
        if (_modal != pending || _closing) return;
        if (activities.Length == 0)
        {
            Message("Launch activity", "The game lists no activities.");
            return;
        }

        var stack = BeginModal("Launch activity", game.Name);
        ModalButtons(stack, ("Cancel", CloseModal));
        var entries = new StackPanel { Spacing = 8 };
        foreach (var id in activities)
        {
            var row = Button(id, () => { CloseModal(); Launch(game, id); });
            row.MinHeight = 55;
            entries.Children.Add(row);
            _modalRows.Add([row]);
        }
        stack.Children.Add(new ScrollViewer { Content = entries, Height = 535 });
        Focus(_modalRows[1][0]);
    }

    private void NavigateModal(PadAction action)
    {
        if (action == PadAction.Back) { _modalBack?.Invoke(); return; }
        if (_modalKey?.Invoke(action) == true) return;
        if (action == PadAction.Menu) { CloseModal(); return; }
        if (_editor is not null && action == PadAction.Previous) { _deleteCharacter?.Invoke(); return; }
        if (_editor is not null && action == PadAction.Next) { Focus(_modalRows[^1].Last()); return; }
        var focused = FocusManager?.GetFocusedElement() as Button;
        var y = _modalRows.FindIndex(row => row.Contains(focused!));
        if (y < 0) { Focus(_modalRows.FirstOrDefault()?.FirstOrDefault()); return; }
        var x = _modalRows[y].IndexOf(focused!);
        if (action == PadAction.Accept) { focused?.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); return; }
        if (action is PadAction.Left or PadAction.Right)
            Focus(_modalRows[y][Math.Clamp(x + (action == PadAction.Right ? 1 : -1), 0, _modalRows[y].Count - 1)]);
        else if (action is PadAction.Up or PadAction.Down)
        {
            var next = Math.Clamp(y + (action == PadAction.Down ? 1 : -1), 0, _modalRows.Count - 1);
            Focus(_modalRows[next][Math.Min(x, _modalRows[next].Count - 1)]);
        }
    }

    /// <summary>One card of the Control Centre: an icon tile, a title with a short grey line, and an arrow.</summary>
    private void MenuRow(StackPanel stack, string icon, string title, string description, Action action, bool warning = false, bool newGroup = false)
    {
        var row = Button(title, action, "ccRow");
        if (warning) row.Classes.Add("danger");
        var tile = new Border
        {
            Width = 52, Height = 52, CornerRadius = new(12), VerticalAlignment = VerticalAlignment.Center,
            Background = Brush(warning ? "#33FF8A7E" : "#2AFFFFFF"),
            Child = new TextBlock { Text = icon, FontSize = 24, Foreground = Brush(warning ? "#FFA79E" : "#DDE3EE"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(title, 24, warning ? "#FFA79E" : "#F5F6FA", FontWeight.Medium));
        text.Children.Add(Text(description, 15, "#9AA1AD"));
        var arrow = Text("›", 30, "#7E8794"); arrow.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 20, Margin = new(20, 12) };
        grid.Children.Add(tile); Grid.SetColumn(text, 1); grid.Children.Add(text); Grid.SetColumn(arrow, 2); grid.Children.Add(arrow);
        row.Content = grid; row.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (newGroup) row.Margin = new(0, 22, 0, 0);
        Avalonia.Automation.AutomationProperties.SetName(row, title);
        _modalRows.Add([row]); stack.Children.Add(row);
    }

    private void ShowSystem()
    {
        var stack = BeginModal("Control Centre", _gameProcess is null ? "" : "A game is running");
        // Centred panel: heading in the middle, cards grouped by purpose, power actions set apart at the bottom.
        stack.Spacing = 8; stack.Width = 760; stack.HorizontalAlignment = HorizontalAlignment.Center; stack.VerticalAlignment = VerticalAlignment.Center;
        if (stack.Children.Count > 1 && stack.Children[1] is TextBlock sub) sub.Margin = new(0, 0, 0, 10);
        MenuRow(stack, "⚙", "Default Settings", "Settings used by every game without its own profile", () => { CloseModal(); ShowSettings(null); });
        MenuRow(stack, "≡", "Session Log", "Output from the most recent game session", ShowLog);
        MenuRow(stack, ">_", "Open Terminal", "Open a Konsole window", () => { CloseModal(); StartTool("/usr/bin/konsole"); });
        var powerStart = _modalRows.Count;
        if (_gameProcess is not null)
            MenuRow(stack, "■", "Stop Game", "Close the running game", () => Confirm("Stop Game?", "Any unsaved progress will be lost.", "Stop Game", () => StopGame()), true);
        if (File.Exists((Environment.GetEnvironmentVariable("KYTYPS5_SESSION_CONTROL") ?? "/var/lib/kyty-beta-system/session/ps5-minimal-control")))
            MenuRow(stack, "⇦", "Return to Desktop Mode", "Close this session and open the desktop",
                () => Confirm("Return to Desktop Mode?", "Save your game first. This session will close and the desktop will open.", "Switch to Desktop", () => StartTool("/usr/bin/pkexec", (Environment.GetEnvironmentVariable("KYTYPS5_SESSION_CONTROL") ?? "/var/lib/kyty-beta-system/session/ps5-minimal-control"), "desktop")));
        MenuRow(stack, "✕", "Exit KytyPS5", "Close the launcher", () => Confirm("Exit KytyPS5?", _gameProcess is null ? "The launcher will close." : "The running game will be stopped, then the launcher will close.", "Exit", () => { StopGame(); _closing = true; Close(); }), true);
        _modalRows[powerStart][0].Margin = new(0, 22, 0, 0); // power and session actions sit apart from the tools above
        Focus(_modalRows[0][0]);
    }

    private void ShowLog()
    {
        var stack = BeginModal("Session Log", _logFile ?? "No game session has run yet.");
        var text = File.Exists(_logFile) ? string.Join('\n', File.ReadLines(_logFile!).TakeLast(150)) : "No log available.";
        var log = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = FontFamily.Parse("monospace"), FontSize = 16, Height = 560 };
        stack.Children.Add(log);
        ModalButtons(stack, ("Scroll Up", () => log.CaretIndex = Math.Max(0, log.CaretIndex - 800)),
            ("Scroll Down", () => log.CaretIndex = Math.Min(log.Text?.Length ?? 0, log.CaretIndex + 800)));
        _modalBack = ShowSystem;
        log.CaretIndex = text.Length; Focus(_modalRows[0][0]);
    }

    private async void StartTool(string tool, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(tool) { UseShellExecute = false };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is not null) { await process.WaitForExitAsync(); if (process.ExitCode != 0) Message("Action unavailable", $"{System.IO.Path.GetFileName(tool)} exited with code {process.ExitCode}."); }
        }
        catch (Exception e) { Message("Action unavailable", e.Message); }
    }
}
