using System.Globalization;
using System.Text;
using System.Text.Json;
using LiteMonitor;
using LiteMonitor.src.Core;

// dotnet run --project tests/Traffic
// Only temporary, synthetic data. No sensor, driver or UI startup.
var directory = Directory.CreateTempSubdirectory("lite-traffic-");
var originalCulture = CultureInfo.CurrentCulture;
int passed = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("ok " + ++passed + " - " + label);
}
try
{
    var file = Path.Combine(directory.FullName, "TrafficHistory.json");
    var now = new DateTime(2026, 12, 31, 23, 59, 59);
    TrafficStore Open()
    {
        var instance = new TrafficStore(file, () => now);
        instance.Load();
        return instance;
    }
    static TrafficData Capture(TrafficStore store) => store.Snapshot(out _);
    const string valid = """{"History":{"2026-12-31":{"Upload":80,"Download":200}}}""";
    foreach (var bad in new[] { "null", "{}", """{"History":null}""", "{", """{"History":{"bad":null}}""" })
    {
        File.WriteAllText(file, bad);
        File.WriteAllText(file + ".bak", valid);
        var test = Open();
        Check(test.Today() == (80, 200) && test.Notice != "", "recover from " + bad);
        Check(test.Save() && Open().Today() == (80, 200) && File.ReadAllText(file + ".bak") == valid,
            "retain good backup during recovery");
    }
    Check(directory.GetFiles("*.invalid-*").Length == 5, "preserve damaged originals separately");

    File.WriteAllText(file, """{"History":{}}""");
    Check(!Capture(Open()).History.Any(), "empty history is an intentional clear");
    File.WriteAllText(file, """{"History":{"2026-12-30":{"Upload":9,"Download":5},"2026-12-31":null,"2026-12-32":{},"2026-10-05":{"Upload":-3,"Download":0}}}""");
    File.WriteAllText(file + ".bak", """{"History":{"2021-01-01":{"Upload":1,"Download":1},"2026-12-31":{"Upload":80,"Download":200}}}""");
    var store = Open();
    Check(Capture(store).History.Count == 2 && store.Today() == (80, 200), "repair only missing damaged rows");
    Check(Capture(store).History["2026-12-30"].Upload == 9, "keep clean primary rows");
    Check(store.Save(), "persist repaired rows");

    CultureInfo.CurrentCulture = new CultureInfo("th-TH");
    var stale = Capture(store);
    stale.History["2026-12-31"].Upload = 7;
    Check(store.Today().up == 80, "snapshot never aliases live history");
    store.Add(0, -5);
    store.Add(-1, 7);
    Check(store.Today() == (80, 207), "ignore negative deltas without discarding the other direction");
    now = now.AddSeconds(1);
    Check(store.Today() == (0, 0), "midnight without traffic");
    store.Add(13, 17);
    Check(Capture(store).History.ContainsKey("2027-01-01"), "Gregorian key despite display calendar");
    Check(store.Save() && Open().Today() == (13, 17), "save and reload");
    File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    var stamp = File.GetLastWriteTimeUtc(file);
    Check(store.Save() && File.GetLastWriteTimeUtc(file) == stamp, "idle maintenance does not rewrite");

    var snapshot = Capture(store);
    List<TrafficPeriod> Report(HistoryViewMode mode, int days = 0) => TrafficReport.Build(snapshot, mode, now, days);
    var week = Report(HistoryViewMode.Weekly);
    Check(week.Count == 1 && week[0].Label == "2026-W53" && week[0].RecordedDays == 3,
        "ISO week spans New Year");
    Check(Report(HistoryViewMode.Monthly).Select(r => r.Label).SequenceEqual(new[] {"2027-01", "2026-12"}),
        "calendar months sorted by date");
    Check(Report(HistoryViewMode.Quarterly)[0].Label == "2027-Q1", "quarter");
    Check(Report(HistoryViewMode.Yearly).Count == 2, "year");
    Check(Report(HistoryViewMode.Daily, 1).Single().Total == 30, "range is inclusive of today");
    Check(Report(HistoryViewMode.Weekly, 2)[0].Upload == 93, "clip days before aggregation");
    snapshot.History["not-a-date"] = null!;
    snapshot.History["2027-01-02"] = new DailyRecord { Upload = 8 };
    Check(Report(HistoryViewMode.Weekly, 7).Single().Total == 331, "ignore invalid and future rows in range");
    Check(!TrafficReport.Build(new TrafficData(), HistoryViewMode.Yearly, now, 90).Any(), "empty range");

    var extreme = new TrafficData();
    extreme.History["2020-02-29"] = new DailyRecord { Upload = long.MaxValue, Download = long.MaxValue };
    Check(TrafficReport.Build(extreme, HistoryViewMode.Daily, now, 0).Single().Total == 2m * long.MaxValue,
        "no signed overflow in combined totals");
    var csv = Path.Combine(directory.FullName, "result.csv");
    var rows = Report(HistoryViewMode.Weekly, 2);
    TrafficReport.Export(csv, rows);
    Check(File.ReadAllBytes(csv).Take(3).SequenceEqual(Encoding.UTF8.Preamble.ToArray()), "UTF-8 BOM for spreadsheets");
    var csvRows = File.ReadAllLines(csv);
    Check(csvRows.Length == 2 && csvRows[1] == "2026-W53,2026-12-31,2027-01-01,2,93,224,317",
        "CSV reflects exactly the selected days in invariant bytes");
    try { TrafficReport.Export(file, rows); throw new Exception("bad extension accepted"); }
    catch (ArgumentException) { Check(Open().Today() == (13, 17), "CSV cannot target the JSON store"); }
    static IEnumerable<TrafficPeriod> Broken(IEnumerable<TrafficPeriod> input)
    {
        yield return input.First();
        throw new IOException("synthetic");
    }
    try { TrafficReport.Export(csv, Broken(rows)); throw new Exception("expected interrupted export"); }
    catch (IOException) { Check(File.ReadAllLines(csv).SequenceEqual(csvRows), "failed export leaves previous CSV"); }

    using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        store = Open();
        store.Add(6, 5);
        Check(!store.Save() && store.Notice.Length > 0, "hold new increments after unreadable startup");
    }
    Check(store.Save() && Open().Today() == (19, 22), "retry reads original before adding pending deltas");

    Parallel.For(0, 8, worker =>
    {
        for (int i = 0; i < 3000; i++)
        {
            store.Add(1, 2);
            if (i % 250 == 0)
            {
                var copy = Capture(store).History["2027-01-01"];
                if ((copy.Upload - 19) * 2 != copy.Download - 22) throw new Exception("torn snapshot");
            }
            if (i % 750 == 0 && !store.Save()) throw new Exception("save failed");
        }
    });
    Check(store.Save() && Open().Today() == (24019, 48022), "24,000 increments during snapshots and saves");
    Check(!directory.GetFiles("*.tmp").Any(), "no partial saves remain");
    store.Remove("2026-12-30");
    Check(!Capture(Open()).History.ContainsKey("2026-12-30"), "remove remains effective after reload");
    store.Clear();
    Check(!Capture(Open()).History.Any(), "clear remains effective after reload");
    Console.WriteLine($"Passed {passed} traffic checks.");
}
finally
{
    CultureInfo.CurrentCulture = originalCulture;
    directory.Delete(recursive: true);
}
