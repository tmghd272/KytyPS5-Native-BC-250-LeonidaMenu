using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private string? _profileInspection;
    private string _superkekaVariant = "main";
    private readonly Dictionary<Button, (int Card, int Action)> _profileGridActions = [];
    private static readonly string[] ComparisonProfiles =
        [ImplementationSettings.Consolidated, "mastag", "superkeka-main", "superkeka-dev", "compatibility"];

    private void RefreshSettingsFocus(string? name = null)
    {
        SetCategory(_category);
        Focus(_editRow ?? _rows.FirstOrDefault(b => name is not null && b.Name == name) ?? _rows.FirstOrDefault() ?? LeftFocus());
    }

    private Button ActionRow(StackPanel parent, string title, string state, string description, Action action, string? name = null)
    {
        var row = Setting(title, state, description);
        if (name is not null) row.Name = name;
        row.Click += (_, _) => action();
        parent.Children.Add(row);
        return row;
    }

    private bool UpdatePerformance(Action<Dictionary<string, string>> update)
    {
        return Commit(update);
    }

    private void AddPerformanceProfiles(StackPanel content)
    {
        if (_profileInspection is { } inspection) { AddProfileInspection(content, inspection); return; }
        var active = ImplementationSettings.Base(_values);

        var backend = _values.GetValueOrDefault(ImplementationSettings.Backend, ImplementationSettings.Consolidated);
        var customized = ImplementationSettings.HasOverrides(_values);
        content.Children.Add(Text("Active  ·  " + ImplementationSettings.ProfileName(active) +
            (customized ? "  ·  Custom overrides active" : ""), 20, "#BBDFFF", FontWeight.SemiBold));
        if (backend != ImplementationSettings.Consolidated || _values.GetValueOrDefault(ImplementationSettings.LegacyRenderer) == "fast")
            content.Children.Add(Note("A developer backend is selected. Profile availability follows that executable."));

        // One plain row per profile, like the rest of Settings. The side-by-side cards, the per-profile inspector and the comparison screen are gone.
        void Profile(string id, string title, string description)
        {
            ActionRow(content, title, active == id ? "Active" : "Apply", description, () => ApplyProfile(id, "Profile_" + id), "Profile_" + id);
        }
        Profile("dmoraza", "Dmorazasanchez  ·  Recommended", "The validated Beta 15/16 configuration: Helix, graphics, frame generation, KYL4 and native GPU memory.");
        Profile("mastag", "MastaG", "BC-250 memory and streaming strategies.");
        Profile("superkeka-main", "Superkeka  ·  Main", "Native emulator allocation, first fit.");
        Profile("superkeka-dev", "Superkeka  ·  Dev", "Native emulator allocation, block-aware best fit.");
        Profile("compatibility", "Compatibility", "Conservative unbind, virtual memory and APR settings.");
        Profile("custom", "Custom", "Start from the consolidated defaults and tune the strategies yourself.");
        ActionRow(content, "Restore profile defaults", "Restore", "Clear effective strategy overrides in this scope.", () =>
            Confirm("Restore profile defaults?", "This scope will use the selected base profile’s settings.",
                "Restore defaults", () =>
                {
                    if (UpdatePerformance(values =>
                    {
                        ImplementationSettings.ClearOverrides(values);
                        if (_settingsGame is not null) values[ImplementationSettings.DefaultsOnly] = "1";
                    })) RefreshSettingsFocus("RestorePerformance");
                }), "RestorePerformance");
        if (_settingsGame is not null)
            ActionRow(content, "Inherit global performance settings", "Use global",
                "Clear this game's base profile and strategy overrides.", () =>
                {
                    if (UpdatePerformance(values =>
                    {
                        values.Remove(ImplementationSettings.Preset);
                        values.Remove(ImplementationSettings.DefaultsOnly);
                        ImplementationSettings.ClearOverrides(values);
                    })) RefreshSettingsFocus("InheritPerformance");
                }, "InheritPerformance");

        // Per-game (or global default) zswap shrinker control + live host/helper status.
        content.Children.Add(Text("Memory", 24, "#C6DFFF", FontWeight.SemiBold));
        var zswapVal = ZswapShrinker.Normalize(_values.GetValueOrDefault(ZswapShrinker.OptionId, "auto"));
        var zswapRow = Setting("Zswap shrinker", ZswapShrinker.ChoiceLabel(zswapVal), Describe(ZswapShrinker.OptionId));
        zswapRow.Name = "ZswapShrinkerSetting";
        void AdjustZswap(int direction)
        {
            using var operation = _audio.Sounds.Operation();
            var current = ZswapShrinker.Normalize(_values.GetValueOrDefault(ZswapShrinker.OptionId, "auto"));
            var idx = Array.IndexOf(ZswapShrinker.Choices, current);
            var next = ZswapShrinker.Choices[(Math.Max(0, idx) + direction + ZswapShrinker.Choices.Length) % ZswapShrinker.Choices.Length];
            if (!SaveValue(ZswapShrinker.OptionId, next)) return;
            _audio.Sounds.Request(next == "enabled" ? UiSound.Enable : next == "disabled" ? UiSound.Disable : UiSound.Confirm);
            RefreshSettingsFocus("ZswapShrinkerSetting");
        }
        _adjust[zswapRow] = AdjustZswap;
        zswapRow.Click += (_, _) => AdjustZswap(1);
        content.Children.Add(zswapRow);

        void ApplyProfile(string id, string focus)
        {
            if (UpdatePerformance(values => values[ImplementationSettings.Preset] = id)) RefreshSettingsFocus(focus);
        }
    }

    private bool NavigateProfileGrid(Button focused, PadAction action)
    {
        if (!_profileGridActions.TryGetValue(focused, out var current)) return false;
        if (action is PadAction.Left or PadAction.Right)
        {
            var nextCard = current.Card + (action == PadAction.Right ? 1 : -1);
            var target = _profileGridActions.Where(p => p.Value.Card == nextCard)
                .OrderBy(p => Math.Abs(p.Value.Action - current.Action)).Select(p => p.Key).FirstOrDefault();
            if (target is not null) Focus(target);
            else if (action == PadAction.Left) Focus(LeftFocus());
            return true;
        }
        if (action is not (PadAction.Up or PadAction.Down)) return false;
        var neighbors = _profileGridActions.Where(p => p.Value.Card == current.Card);
        var next = action == PadAction.Up
            ? neighbors.Where(p => p.Value.Action < current.Action).OrderByDescending(p => p.Value.Action)
            : neighbors.Where(p => p.Value.Action > current.Action).OrderBy(p => p.Value.Action);
        Focus(next.Select(p => p.Key).FirstOrDefault() ??
            (action == PadAction.Up ? LeftFocus() : _rows.FirstOrDefault(b => !_profileGridActions.ContainsKey(b))));
        return true;
    }

    private void AddProfileInspection(StackPanel content, string profile)
    {
        ActionRow(content, profile == "compare" ? "Compare profiles" : ImplementationSettings.ProfileName(profile),
            "Back to profiles", profile == "compare" ? "Settings shared across profiles are omitted." :
            "Profile strategies for the consolidated emulator. The active selection and game overrides are shown separately.",
            () => { _profileInspection = null; RefreshSettingsFocus(profile == "compare" ? "CompareProfiles" : null); });
        var compare = profile == "compare";
        foreach (var flag in ImplementationSettings.Flags.Where(f => !f.Hidden))
        {
            var plans = ComparisonProfiles.Select(id => ImplementationSettings.Plan(flag, id)).ToArray();
            if (compare ? plans.Distinct().Count() == 1 : flag.Baseline is null && ImplementationSettings.Plan(flag, profile) is null)
                continue;
            var legend = compare
                ? string.Join("\n", ComparisonProfiles.Select((id, i) => (id, value: plans[i])).GroupBy(x => x.value)
                    .Select(gr => string.Join(" / ", gr.Select(x => ImplementationSettings.ProfileName(x.id))) + "   " + flag.Display(gr.Key)))
                : "Profile default  " + flag.Display(ImplementationSettings.Plan(flag, profile));
            if (!compare && profile == ImplementationSettings.Base(_values) && _values.TryGetValue(flag.Id, out var choice) && choice != "inherit")
                legend += "\nRequested override  " + flag.Display(choice);
            if (!flag.Backends.Contains(ImplementationSettings.Consolidated))
                legend += "\nReference backend only  ·  " + string.Join(", ", flag.Backends.Select(ImplementationSettings.ProfileName));
            else if (ImplementationSettings.IsTitleMeasured(flag))
                legend += "\nMastaG recommendation measured for PPSA38500";
            AddReadOnlyRow(content, flag.Label, "", legend);
        }
        if (profile != "compare")
            ActionRow(content, "Implementation details", "Open Developer Settings", "See supported values and kernel availability.",
                () => ReturnToSetting("Developer"));
    }

}
