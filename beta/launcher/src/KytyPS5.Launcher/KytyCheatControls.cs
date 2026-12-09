// BC-250 Kyty: per-game cheat and patch selection.
// JSON cheat files keep the choice in each entry's "enabled"; PS Patch System XML files stay unchanged and keep
// the choice as names in <file>.enabled. Changes are staged for the next emulator launch.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KytyPS5;

internal sealed class KytyCheatControls
{
    private readonly string? _planPath;
    private readonly string? _selectionPath; // XML only: <file>.enabled
    private byte[]? _originalBytes;
    private readonly List<string> _keptNames = new(); // XML: names in .enabled that are not entries of the file
    private readonly List<(CheckBox Box, bool Original)> _options = new();
    private readonly Dictionary<string, string[]> _conflicts = new(StringComparer.Ordinal);
    private bool _syncing;
    public TabItem Tab { get; }

    /// <summary>How many cheats / patches the file has, and how many of them are on.</summary>
    public int Count => _options.Count;
    public int EnabledCount => _options.Count(item => item.Box.IsChecked == true);
    /// <summary>The file the choices are saved in; null when none could be loaded.</summary>
    public string? PlanPath => _planPath;

    public KytyCheatControls(string? titleId, string? gamePath, string? configuredPath)
    {
        var stack = new StackPanel { Spacing = 16, Margin = new Thickness(26) };
        stack.Children.Add(new TextBlock {
            Text = "Per-game cheats", FontSize = 26
        });
        stack.Children.Add(new TextBlock {
            Text = "Choose cheats for the NEXT launch. PS / F10 opens the same choices in-game. " +
                   "Multi-byte code hooks require a full game restart; active instructions are never rewritten.",
            TextWrapping = TextWrapping.Wrap, FontSize = 19
        });

        if (string.IsNullOrWhiteSpace(titleId) || string.IsNullOrWhiteSpace(gamePath))
        {
            stack.Children.Add(Message("Select a game to manage its cheats."));
        }
        else if (string.IsNullOrWhiteSpace(configuredPath))
        {
            stack.Children.Add(Message("No cheats or patches are available for this game (" + titleId + "). " +
                "Put a JSON or PS Patch System XML file that matches its title ID and version in " + KytyBridge.PatchWriteRoot() +
                ", or set its path under Patches."));
        }
        else if (!File.Exists(configuredPath))
        {
            stack.Children.Add(Message("The patch file was not found: " + configuredPath + "\n" +
                "Correct the path under Patches, or clear it so the launcher looks in " + KytyBridge.PatchWriteRoot() + " for this game."));
        }
        else if (!KytyBridge.PatchMatchesGame(configuredPath, gamePath, titleId))
        {
            stack.Children.Add(Message("The configured patch file does not match this game's " +
                "title ID or version. No cheats will be changed. Clear the path under Patches to look in the patches folder instead."));
        }
        else if (Path.GetExtension(configuredPath).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var names = KytyBridge.ReadXmlPatch(configuredPath).Descendants("Metadata")
                    .Select(x => ((string?)x.Attribute("Name") ?? "").Trim())
                    .Where(name => name.Length > 0 && name.IndexOfAny(['\r', '\n', '#']) < 0)
                    .Distinct(StringComparer.Ordinal).ToList();
                if (names.Count == 0) throw new InvalidDataException("No patches in this file.");
                var selection = configuredPath + ".enabled";
                var bytes = File.Exists(selection) ? File.ReadAllBytes(selection) : Array.Empty<byte>();
                var on = new HashSet<string>(ReadSelection(bytes), StringComparer.Ordinal);
                foreach (var name in names)
                {
                    var toggle = new CheckBox { Content = name, IsChecked = on.Contains(name), FontSize = 22, MinHeight = 48 };
                    stack.Children.Add(toggle);
                    _options.Add((toggle, on.Contains(name)));
                }
                _keptNames.AddRange(on.Where(name => !names.Contains(name)));
                _planPath = configuredPath;
                _selectionPath = selection;
                _originalBytes = bytes;
                AddQuickActions(stack, configuredPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Xml.XmlException or InvalidDataException)
            {
                _options.Clear();
                stack.Children.Add(Message("Could not load the patch choices: " + ex.Message));
            }
        }
        else
        {
            try
            {
                var bytes = File.ReadAllBytes(configuredPath);
                using var doc = JsonDocument.Parse(WithoutBom(bytes));
                var mods = doc.RootElement.GetProperty("mods");
                if (mods.ValueKind != JsonValueKind.Array || mods.GetArrayLength() == 0)
                    throw new InvalidDataException("No cheats in this plan.");

                foreach (var mod in mods.EnumerateArray())
                {
                    var name = mod.GetProperty("name").GetString();
                    if (string.IsNullOrWhiteSpace(name))
                        throw new InvalidDataException("Cheat has no name.");
                    var enabled = !mod.TryGetProperty("enabled", out var value) ||
                                  value.ValueKind == JsonValueKind.True;
                    if (mod.TryGetProperty("enabled", out value) &&
                        value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidDataException("Invalid cheat enabled state.");
                    // Entries that write the same bytes list each other: only one of them may be on.
                    if (mod.TryGetProperty("conflicts", out var conflicts) && conflicts.ValueKind == JsonValueKind.Array)
                        _conflicts[name] = conflicts.EnumerateArray().Select(c => c.GetString() ?? "")
                            .Where(c => c.Length > 0).ToArray();
                    var toggle = new CheckBox {
                        Content = name, IsChecked = enabled, FontSize = 22,
                        MinHeight = 48
                    };
                    toggle.IsCheckedChanged += (_, _) => TurnOffConflicts(toggle);
                    stack.Children.Add(toggle);
                    _options.Add((toggle, enabled));
                }
                _planPath = configuredPath;
                _originalBytes = bytes;
                AddQuickActions(stack, configuredPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       JsonException or InvalidDataException or KeyNotFoundException)
            {
                _options.Clear();
                stack.Children.Add(Message("Could not load cheat choices: " + ex.Message));
            }
        }
        Tab = new TabItem { Header = "Cheats", Content = new ScrollViewer { Content = stack } };
    }

    private void AddQuickActions(StackPanel stack, string configuredPath)
    {
        var quickActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var enableAll = new Button { Content = "Enable all", MinHeight = 48 };
        var disableAll = new Button { Content = "Disable all", MinHeight = 48 };
        enableAll.Click += (_, _) => SetAll(true);
        disableAll.Click += (_, _) => SetAll(false);
        quickActions.Children.Add(enableAll);
        quickActions.Children.Add(disableAll);
        stack.Children.Add(quickActions);
        stack.Children.Add(new TextBlock {
            Text = configuredPath, TextWrapping = TextWrapping.Wrap, FontSize = 14
        });
    }

    /// <summary>Turns every cheat on or off (not saved until Save). Turning all on skips entries that conflict
    /// with an earlier one, so the file never ends up with two entries writing the same bytes.</summary>
    public void SetAll(bool on)
    {
        _syncing = true;
        try
        {
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (box, _) in _options)
            {
                var name = box.Content?.ToString() ?? "";
                var allowed = !on || !_conflicts.TryGetValue(name, out var list) || !list.Any(chosen.Contains);
                box.IsChecked = on && allowed;
                if (box.IsChecked == true) chosen.Add(name);
            }
        }
        finally { _syncing = false; }
    }

    private void TurnOffConflicts(CheckBox changed)
    {
        if (_syncing || changed.IsChecked != true) return;
        var name = changed.Content?.ToString() ?? "";
        if (!_conflicts.TryGetValue(name, out var list)) return;
        _syncing = true;
        try
        {
            foreach (var (box, _) in _options)
                if (!ReferenceEquals(box, changed) && box.IsChecked == true && list.Contains(box.Content?.ToString() ?? ""))
                    box.IsChecked = false;
        }
        finally { _syncing = false; }
    }

    private static TextBlock Message(string text) => new() {
        Text = text, FontSize = 19, TextWrapping = TextWrapping.Wrap
    };

    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? bytes.AsMemory(3) : bytes;

    // The same format the emulator reads: one Name per line, '#' starts a comment.
    private static IEnumerable<string> ReadSelection(byte[] bytes)
    {
        foreach (var raw in Encoding.UTF8.GetString(WithoutBom(bytes).Span).Split('\n'))
        {
            var line = raw;
            var hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash];
            line = line.Trim();
            if (line.Length > 0) yield return line;
        }
    }

    public bool Save(out string error)
    {
        error = "";
        if (_planPath is null || _originalBytes is null || _options.Count == 0)
            return true;
        var selections = _options.Select(item => item.Box.IsChecked == true).ToArray();
        if (!selections.Where((value, index) => value != _options[index].Original).Any())
            return true;
        return _selectionPath is null ? SaveJson(selections, out error) : SaveXml(selections, out error);
    }

    private bool SaveXml(bool[] selections, out string error)
    {
        error = "";
        try
        {
            var path = _selectionPath!;
            var current = File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
            if (!_originalBytes!.SequenceEqual(current))
            {
                error = "The patch selection changed while this window was open. Close and reopen settings.";
                return false;
            }
            var text = new StringBuilder("# patches of " + Path.GetFileName(_planPath) + " that are on, one Name per line\n");
            for (var i = 0; i < selections.Length; i++)
                if (selections[i]) text.Append(_options[i].Box.Content).Append('\n');
            foreach (var name in _keptNames) text.Append(name).Append('\n');
            WriteAtomically(path, text.ToString());
            Saved(selections, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = "Unable to save patches: " + ex.Message;
            return false;
        }
    }

    private bool SaveJson(bool[] selections, out string error)
    {
        error = "";
        try
        {
            var current = File.ReadAllBytes(_planPath!);
            // An in-game PS-menu edit might have happened since this window opened.
            if (!_originalBytes!.SequenceEqual(current))
            {
                error = "Cheat file changed while this window was open. Close and reopen settings.";
                return false;
            }
            var root = JsonNode.Parse(WithoutBom(current).Span) as JsonObject ??
                       throw new InvalidDataException("Invalid cheat document.");
            var mods = root["mods"] as JsonArray ??
                       throw new InvalidDataException("Missing cheat list.");
            if (mods.Count != _options.Count)
                throw new InvalidDataException("Cheat list changed.");
            for (var i = 0; i < selections.Length; i++)
            {
                var mod = mods[i] as JsonObject ?? throw new InvalidDataException("Bad cheat entry.");
                if (mod["name"]?.GetValue<string>() != _options[i].Box.Content?.ToString())
                    throw new InvalidDataException("Cheat order changed.");
                mod["enabled"] = selections[i];
            }
            WriteAtomically(_planPath!, root.ToJsonString(new JsonSerializerOptions {
                WriteIndented = true
            }) + "\n");
            Saved(selections, _planPath!);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or InvalidDataException or InvalidOperationException or
                                   ArgumentException)
        {
            error = "Unable to save cheats: " + ex.Message;
            return false;
        }
    }

    // After a save this window's baseline is the saved file, so the next toggle can save again without reopening.
    private void Saved(bool[] selections, string path)
    {
        _originalBytes = File.ReadAllBytes(path);
        for (var i = 0; i < selections.Length; i++) _options[i] = (_options[i].Box, selections[i]);
    }

    private static void WriteAtomically(string path, string text)
    {
        var temp = path + ".kytyps5-cheats-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
