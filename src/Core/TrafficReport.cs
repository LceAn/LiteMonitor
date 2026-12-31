using System.Globalization;
using System.Text;
using LiteMonitor.src.Core;

namespace LiteMonitor;

public enum HistoryViewMode { Daily, Weekly, Monthly, Quarterly, Yearly }

internal sealed record TrafficPeriod(
    string Label, DateTime FirstDay, DateTime LastDay, int RecordedDays, decimal Upload, decimal Download)
{
    public decimal Total => Upload + Download;
}

internal static class TrafficReport
{
    private static string Period(DateTime date, HistoryViewMode mode)
    {
        var inv = CultureInfo.InvariantCulture;
        return mode switch
        {
            HistoryViewMode.Daily => date.ToString("yyyy-MM-dd", inv),
            HistoryViewMode.Weekly => string.Create(inv, $"{ISOWeek.GetYear(date):0000}-W{ISOWeek.GetWeekOfYear(date):00}"),
            HistoryViewMode.Monthly => date.ToString("yyyy-MM", inv),
            HistoryViewMode.Quarterly => string.Create(inv, $"{date.Year:0000}-Q{(date.Month - 1) / 3 + 1}"),
            HistoryViewMode.Yearly => date.ToString("yyyy", inv),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    public static List<TrafficPeriod> Build(TrafficData snapshot, HistoryViewMode mode, DateTime today, int days)
    {
        if (days < 0) throw new ArgumentOutOfRangeException(nameof(days));
        var end = today.Date;
        var start = days == 0 ? DateTime.MinValue : end.AddDays(1 - days);
        var periods = new Dictionary<string, TrafficPeriod>(StringComparer.Ordinal);
        foreach (var (key, value) in snapshot.History)
        {
            if (value == null || value.Upload < 0 || value.Download < 0
                || !TrafficStore.ParseDate(key, out var day)) continue;
            // Clip before aggregation. A partial week contains only the selected days.
            if (days != 0 && (day < start || day > end)) continue;
            string label = Period(day, mode);
            if (!periods.TryGetValue(label, out var old))
                periods[label] = new TrafficPeriod(label, day, day, 1, value.Upload, value.Download);
            else
                periods[label] = new TrafficPeriod(label, day < old.FirstDay ? day : old.FirstDay,
                    day > old.LastDay ? day : old.LastDay, old.RecordedDays + 1,
                    old.Upload + value.Upload, old.Download + value.Download);
        }
        return periods.Values.OrderByDescending(p => p.LastDay).ToList();
    }

    // Labels are generated from validated dates. Byte counts are integral even
    // when summing both directions or many large days exceeds Int64.MaxValue.
    public static void WriteCsv(TextWriter writer, IEnumerable<TrafficPeriod> rows)
    {
        writer.WriteLine("Period,FirstDay,LastDay,RecordedDays,UploadBytes,DownloadBytes,TotalBytes");
        foreach (var r in rows)
            writer.WriteLine(FormattableString.Invariant($"{r.Label},{r.FirstDay:yyyy-MM-dd},{r.LastDay:yyyy-MM-dd},{r.RecordedDays},{r.Upload},{r.Download},{r.Total}"));
    }

    public static void Export(string destination, IEnumerable<TrafficPeriod> rows)
    {
        if (!string.Equals(Path.GetExtension(destination), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .csv 文件。", nameof(destination));
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, Path.GetRandomFileName());
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(true)))
                WriteCsv(writer, rows);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
