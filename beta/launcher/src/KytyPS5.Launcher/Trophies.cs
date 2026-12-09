using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KytyPS5;

/// <summary>One trophy. Grade is 1 platinum, 2 gold, 3 silver, 4 bronze.</summary>
internal sealed record TrophyEntry(int Id, int Grade, string Name, string Description, bool Hidden, byte[]? Icon, bool Progressive = false, long Target = 0, long StatId = -1);

/// <summary>A game's trophies and which of them have been earned.</summary>
internal sealed class TrophySet
{
    public string Title { get; init; } = "";
    public List<TrophyEntry> Trophies { get; init; } = [];
    public HashSet<int> Unlocked { get; init; } = [];
    public Dictionary<int, DateTimeOffset> EarnedAt { get; init; } = [];
    public Dictionary<int, long> Progress { get; init; } = [];
    public Dictionary<long, long> MaxStats { get; init; } = [];

    /// <summary>How far a progressive trophy has come, 0-100; null when the trophy is not progressive.</summary>
    public int? Percent(TrophyEntry trophy) => trophy.Progressive && trophy.Target > 0 ? (int)Math.Clamp(Current(trophy) * 100 / trophy.Target, 0, 100) : null;

    /// <summary>The value a progressive trophy has reached so far (its target once earned).</summary>
    public long Current(TrophyEntry trophy)
    {
        if (!trophy.Progressive || trophy.Target <= 0) return 0;
        if (Unlocked.Contains(trophy.Id)) return trophy.Target;
        long value = 0;
        if (trophy.StatId >= 0 && MaxStats.TryGetValue(trophy.StatId, out var stat)) value = stat;
        if (Progress.TryGetValue(trophy.Id, out var reported)) value = Math.Max(value, reported);
        return Math.Min(value, trophy.Target);
    }
    public int Total => Trophies.Count;
    public int Earned => Trophies.Count(t => Unlocked.Contains(t.Id));
    public int EarnedOf(int grade) => Trophies.Count(t => t.Grade == grade && Unlocked.Contains(t.Id));
    public int TotalOf(int grade) => Trophies.Count(t => t.Grade == grade);
    // The console's own weighting: platinum is not counted, gold 6, silver 2, bronze 1.
    public int Percentage
    {
        get
        {
            int Points(Func<TrophyEntry, bool> include) => Trophies.Where(include).Sum(t => t.Grade switch { 2 => 6, 3 => 2, 4 => 1, _ => 0 });
            var all = Points(_ => true);
            return all == 0 ? 0 : Points(t => Unlocked.Contains(t.Id)) * 100 / all;
        }
    }
}

/// <summary>Reads the trophy package a game ships (sce_sys/trophy2/trophyNN.ucp) and the unlocks the emulator records.</summary>
internal static class TrophyStore
{
    private const long UnixEpochMicroseconds = 62135596800000000;
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private static readonly Regex PackageName = new(@"^trophy(\d\d)\.ucp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, (long Stamp, string Title, List<TrophyEntry> Trophies)> Cache = [];

    private static IEnumerable<(string File, int Label)> Packages(Game game)
    {
        var directory = System.IO.Path.Combine(game.Folder, "sce_sys", "trophy2");
        if (!Directory.Exists(directory)) yield break;
        foreach (var file in Directory.EnumerateFiles(directory).OrderBy(f => f, StringComparer.Ordinal))
            if (PackageName.Match(System.IO.Path.GetFileName(file)) is { Success: true } match)
                yield return (file, int.Parse(match.Groups[1].Value));
    }

    public static bool Has(Game game)
    {
        try { return Packages(game).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The trophies with their earned state, or null when the game has none or they cannot be read.</summary>
    public static TrophySet? Load(Game game, string userId, bool icons)
    {
        try
        {
            var entries = new List<TrophyEntry>(); var title = ""; var unlocked = new HashSet<int>(); var earnedAt = new Dictionary<int, DateTimeOffset>(); var progress = new Dictionary<int, long>(); var stats = new Dictionary<long, long>();
            foreach (var (file, label) in Packages(game))
            {
                var info = new FileInfo(file);
                var key = file + "|" + icons;
                var stamp = info.Length ^ info.LastWriteTimeUtc.Ticks;
                if (!Cache.TryGetValue(key, out var cached) || cached.Stamp != stamp)
                {
                    var parsed = Parse(File.ReadAllBytes(file), icons);
                    if (parsed is null) continue;
                    cached = (stamp, parsed.Value.Title, parsed.Value.Trophies);
                    Cache[key] = cached;
                }
                if (title.Length == 0) title = cached.Title;
                entries.AddRange(cached.Trophies);
                ReadUnlocks(game, userId, label, unlocked, earnedAt, progress, stats);
            }
            return entries.Count == 0 ? null : new TrophySet { Title = title, Trophies = entries.OrderBy(t => t.Id).ToList(), Unlocked = unlocked, EarnedAt = earnedAt, Progress = progress, MaxStats = stats };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or FormatException)
        {
            Console.Error.WriteLine("[trophies] " + e.Message);
            return null;
        }
    }

    /// <summary>The emulator keeps _Trophies next to _SaveData in its working directory; the launcher runs it from the data folder's runtime directory (the desktop launcher uses the emulator's own folder).</summary>
    private static IEnumerable<string> UnlockRoots(Game game)
    {
        var data = Environment.GetEnvironmentVariable("KYTYPS5_DATA_ROOT");
        if (string.IsNullOrEmpty(data))
            data = System.IO.Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "KytyPS5-Beta");
        yield return System.IO.Path.Combine(data, "runtime");
        yield return data;
        var bundle = Environment.GetEnvironmentVariable("KYTYPS5_BUNDLE_ROOT");
        if (bundle is not null) yield return System.IO.Path.Combine(bundle, "emulator");
        yield return System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(KytyBridge.EmulatorPath)) ?? "";
        yield return Environment.CurrentDirectory;
    }

    private static void ReadUnlocks(Game game, string userId, int label, HashSet<int> unlocked, Dictionary<int, DateTimeOffset> earnedAt, Dictionary<int, long> progress, Dictionary<long, long> stats)
    {
        if (game.TitleId.Length == 0 || !game.TitleId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return;
        foreach (var root in UnlockRoots(game).Where(r => r.Length > 0).Distinct())
        {
            var path = System.IO.Path.Combine(root, "_Trophies", game.TitleId, $"trophies_{userId}_{label}.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) continue;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json) continue;
            if (json["unlockedTrophies"] is JsonArray list) foreach (var item in list) if (ReadId(item) is { } id and >= 0) unlocked.Add(id);
            if (json["unlockedAt"] is JsonObject times)
                foreach (var (key, value) in times)
                    if (int.TryParse(key, out var id) && ReadLong(value) is { } tick && tick >= UnixEpochMicroseconds)
                        earnedAt[id] = DateTimeOffset.FromUnixTimeMilliseconds((tick - UnixEpochMicroseconds) / 1000).ToLocalTime();
            if (json["progressValues"] is JsonObject values)
                foreach (var (key, value) in values)
                    if (int.TryParse(key, out var id) && ReadLong(value) is { } amount) progress[id] = amount;
            if (json["maxStats"] is JsonObject maxStats)
                foreach (var (key, value) in maxStats)
                    if (long.TryParse(key, out var id) && ReadLong(value) is { } amount) stats[id] = amount;
            return; // the first place that has this game's unlocks is the one the emulator used
        }
    }

    private static int? ReadId(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var number)) return number;
        if (value.TryGetValue<string>(out var text) && int.TryParse(text, out number)) return number;
        return null;
    }

    private static long? ReadLong(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<long>(out var number)) return number;
        if (value.TryGetValue<string>(out var text) && long.TryParse(text, out number)) return number;
        return null;
    }

    private static ulong BigEndian(byte[] data, long offset, int length)
    {
        ulong result = 0;
        for (var i = 0; i < length; i++) result = result << 8 | data[offset + i];
        return result;
    }

    private static Dictionary<string, (long Offset, long Length)>? ReadFiles(byte[] data)
    {
        if (data.Length < 0x40 || data.Length > MaxPackageBytes || BigEndian(data, 0, 4) != 0xb228c60a || BigEndian(data, 4, 4) != 1) return null;
        var size = BigEndian(data, 8, 8); var count = BigEndian(data, 0x10, 4); var toc = BigEndian(data, 0x14, 4);
        if (size < 0x40 || size > (ulong)data.Length || count > 4096 || toc > size || 0x20 + count * 0x40 > size - toc) return null;
        var files = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        for (ulong i = 0; i < count; i++)
        {
            var entry = (long)(toc + 0x20 + i * 0x40);
            var end = Array.IndexOf(data, (byte)0, (int)entry, 0x20);
            var nameLength = end >= 0 ? end - (int)entry : 0x20;
            var name = System.Text.Encoding.ASCII.GetString(data, (int)entry, nameLength);
            var offset = BigEndian(data, entry + 0x20, 8); var length = BigEndian(data, entry + 0x28, 8);
            if (offset > size || length > size - offset) return null;
            files[name] = ((long)offset, (long)length);
        }
        return files;
    }

    private static (string Title, List<TrophyEntry> Trophies)? Parse(byte[] data, bool icons)
    {
        if (ReadFiles(data) is not { } files) return null;
        JsonNode? Read(string name) => files.TryGetValue(name, out var span) ? JsonNode.Parse(new ReadOnlySpan<byte>(data, (int)span.Offset, (int)span.Length)) : null;
        if (Read("tropconf.json") is not JsonObject conf || conf["trophies"] is not JsonArray definitions || definitions.Count > 1000) return null;
        var language = conf["defaultLanguage"]?.GetValue<string>() ?? "en-US";
        var meta = Read("tropmeta_en-US.json") ?? Read($"tropmeta_{language}.json") ??
            Read(files.Keys.OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault(k => k.StartsWith("tropmeta_", StringComparison.Ordinal)) ?? "");
        if (meta?["metadata"] is not JsonObject texts) return null;
        var title = texts["titleMetadata"]?["name"]?.GetValue<string>() ?? "";
        var names = new Dictionary<int, (string Name, string Detail)>();
        if (texts["trophyMetadata"] is JsonArray metadata)
            foreach (var item in metadata)
                if (ReadId(item?["id"]) is { } id)
                    names[id] = (item?["name"]?.GetValue<string>() ?? "", item?["detail"]?.GetValue<string>() ?? "");
        var result = new List<TrophyEntry>();
        foreach (var definition in definitions)
        {
            if (ReadId(definition?["id"]) is not { } id || id < 0) continue;
            var grade = "PGSB".IndexOf(definition?["grade"]?.GetValue<string>() ?? "", StringComparison.Ordinal) + 1;
            if (grade <= 0) continue;
            byte[]? icon = null;
            if (icons && files.TryGetValue($"trop{id:0000}.png", out var span)) icon = data.AsSpan((int)span.Offset, (int)span.Length).ToArray();
            names.TryGetValue(id, out var text);
            var condition = definition?["unlockCondition"] as JsonObject;
            var progressive = condition?["progressive"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on && grade != 1;
            result.Add(new TrophyEntry(id, grade, text.Name ?? "", text.Detail ?? "", definition?["hidden"]?.GetValue<bool>() ?? false, icon,
                progressive, ReadLong(condition?["targetValue"]) ?? 0, ReadLong(condition?["udsStatId"]) ?? -1));
        }
        return (title, result);
    }
}
