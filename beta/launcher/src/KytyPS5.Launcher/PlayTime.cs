using System.Globalization;

namespace KytyPS5;

/// <summary>Play time is read from the per-session log files (TITLEID-yyyyMMdd-HHmmss.log): a session lasts from its name's time to the log's last write.</summary>
internal static class PlayTime
{
    public static (TimeSpan Total, DateTime? Last) Read(string titleId)
    {
        var total = TimeSpan.Zero; DateTime? last = null;
        if (titleId.Length == 0) return (total, last);
        try
        {
            var directory = System.IO.Path.Combine(Environment.GetEnvironmentVariable("KYTYPS5_STATE_ROOT") ?? Preferences.Root, "logs");
            if (!Directory.Exists(directory)) return (total, last);
            foreach (var file in Directory.EnumerateFiles(directory, titleId + "-*.log"))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                if (!DateTime.TryParseExact(name[(titleId.Length + 1)..], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) continue;
                var length = File.GetLastWriteTime(file) - start;
                // Sessions that ended within a minute are failed starts, not play time.
                if (length < TimeSpan.FromMinutes(1) || length > TimeSpan.FromHours(24)) continue;
                total += length;
                if (last is null || start > last) last = start;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (total, last);
    }

    public static string Format(TimeSpan time) =>
        time.TotalMinutes < 1 ? "Less than a minute" : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min" : $"{(int)time.TotalHours} h {time.Minutes:00} min";

    public static string FormatShort(TimeSpan time) => time.TotalHours >= 1 ? $"{(int)time.TotalHours}h" : $"{Math.Max(1, (int)time.TotalMinutes)} min";

    public static string FormatLast(DateTime time) =>
        time.Date == DateTime.Today ? "Today" : time.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : time.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
}
