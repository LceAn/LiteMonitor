using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.Json;

namespace LiteMonitor.src.Core
{
    // === 数据模型 ===
    public class TrafficData
    {
        // Key格式: "2023-10-27"
        public Dictionary<string, DailyRecord> History { get; set; } = new Dictionary<string, DailyRecord>();
    }

    public class DailyRecord
    {
        public long Upload { get; set; }
        public long Download { get; set; }
    }

    /// <summary>日流量只按公历键存储。UI 和磁盘各自读取独立快照。</summary>
    public static class TrafficLogger
    {
        private static readonly TrafficStore Store = new(Path.Combine(AppContext.BaseDirectory, "TrafficHistory.json"));
        public static TrafficData Data => Store.Snapshot(out _);
        public static TrafficData Snapshot(out long version) => Store.Snapshot(out version);
        public static long Version => Store.Version;
        public static string Notice => Store.Notice;
        public static void Load() => Store.Load();
        public static void Save() => Store.Save();
        public static void AddTraffic(long upBytes, long downBytes) => Store.Add(upBytes, downBytes);
        public static (long up, long down) GetTodayStats() => Store.Today();
        public static void RemoveRecord(string dateKey) => Store.Remove(dateKey);
        public static void ClearHistory() => Store.Clear();
    }

    internal sealed class TrafficStore
    {
        private readonly string _path;
        private readonly Func<DateTime> _clock;
        private readonly object _io = new();
        private readonly object _gate = new();
        private TrafficData _data = new();
        private DateTime _cachedDate;
        private string _key = "";
        private long _version;
        private long _saved;
        private string _recovery = "";
        private bool _writeFailed;
        private bool _loaded;
        private bool _retryLoad;
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        internal TrafficStore(string path, Func<DateTime>? clock = null)
        {
            _path = Path.GetFullPath(path);
            _clock = clock ?? (() => DateTime.Today);
        }

        internal long Version { get { lock (_gate) return _version; } }
        internal string Notice
        {
            get { lock (_gate) return _writeFailed ? "保存失败，数据暂存于内存中。请检查目录写入权限和可用空间。" : _recovery; }
        }

        internal TrafficData Snapshot(out long version)
        {
            lock (_gate)
            {
                version = _version;
                return new TrafficData
                {
                    History = _data.History.ToDictionary(p => p.Key,
                        p => new DailyRecord { Upload = p.Value.Upload, Download = p.Value.Download })
                };
            }
        }

        private string TodayKey()
        {
            var date = _clock().Date;
            if (date != _cachedDate || _key.Length == 0)
            {
                _cachedDate = date;
                _key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return _key;
        }

        internal (long up, long down) Today()
        {
            lock (_gate)
                return _data.History.TryGetValue(TodayKey(), out var record)
                    ? (record.Upload, record.Download) : (0, 0);
        }

        // Interface counters may reset. Do not turn a negative delta or an
        // overflow into negative history, and preserve the other direction.
        private static long Increment(long value, long delta) =>
            delta <= 0 ? value : value + Math.Min(delta, long.MaxValue - value);

        internal void Add(long up, long down)
        {
            if (up <= 0 && down <= 0) return;
            lock (_gate)
            {
                string key = TodayKey();
                if (!_data.History.TryGetValue(key, out var record))
                    _data.History[key] = record = new DailyRecord();
                record.Upload = Increment(record.Upload, up);
                record.Download = Increment(record.Download, down);
                _version++;
            }
        }

        internal void Remove(string key)
        {
            lock (_gate)
            {
                if (!_data.History.Remove(key)) return;
                _version++;
            }
            Save();
        }

        internal void Clear()
        {
            lock (_gate)
            {
                _data.History.Clear();
                _version++;
            }
            Save();
        }

        internal static bool ParseDate(string key, out DateTime date) =>
            DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

        private static bool Bytes(JsonElement row, string key, out long value)
        {
            value = 0;
            return row.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number
                && field.TryGetInt64(out value) && value >= 0;
        }

        // A valid empty History represents an intentional clear. A null
        // document, absent History or an entirely unreadable set does not.
        private static TrafficData? ReadFile(string path, out List<string> invalid)
        {
            invalid = new();
            if (!File.Exists(path)) return null;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("History", out var rows)
                    || rows.ValueKind != JsonValueKind.Object) return null;
                var result = new TrafficData();
                foreach (var row in rows.EnumerateObject())
                {
                    if (ParseDate(row.Name, out _) && row.Value.ValueKind == JsonValueKind.Object
                        && Bytes(row.Value, "Upload", out long up) && Bytes(row.Value, "Download", out long down))
                        result.History[row.Name] = new DailyRecord { Upload = up, Download = down };
                    else invalid.Add(row.Name);
                }
                return result.History.Count > 0 || invalid.Count == 0 ? result : null;
            }
            catch (JsonException) { return null; }
        }

        internal void Load()
        {
            lock (_io)
            {
                TrafficData? result = null;
                string message = "";
                bool repair = false;
                try
                {
                    result = ReadFile(_path, out var invalid);
                    if (result == null || invalid.Count > 0)
                    {
                        var backup = ReadFile(_path + ".bak", out var badBackup);
                        if (result == null)
                        {
                            result = backup;
                            repair = result != null;
                            if (repair)
                                message = badBackup.Count == 0 ? "已从备份恢复流量历史。" : "已从备份恢复部分流量历史。";
                            else if (File.Exists(_path) || File.Exists(_path + ".bak"))
                                message = "未找到可用的流量历史，原文件会保留。";
                        }
                        else
                        {
                            // Never resurrect days intentionally removed from the main file.
                            int restored = 0;
                            foreach (string day in invalid.Distinct())
                                if (backup != null && backup.History.TryGetValue(day, out var row)
                                    && result.History.TryAdd(day, row)) restored++;
                            message = $"发现 {invalid.Count} 条异常记录，从备份恢复 {restored} 天。";
                            repair = true;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A temporary read error must never turn into a destructive blank save.
                    lock (_gate)
                    {
                        _retryLoad = !_loaded;
                        _recovery = "流量历史暂时无法读取，解除文件占用后会在保存时重试。";
                    }
                    Debug.WriteLine(ex.Message);
                    return;
                }

                lock (_gate)
                {
                    result ??= new TrafficData();
                    // Startup can race a backup or an editor. Until the first
                    // successful read, in-memory records are new deltas only.
                    if (!_loaded && _version != _saved)
                    {
                        foreach (var (key, delta) in _data.History)
                        {
                            if (!result.History.TryGetValue(key, out var existing))
                                result.History[key] = existing = new DailyRecord();
                            existing.Upload = Increment(existing.Upload, delta.Upload);
                            existing.Download = Increment(existing.Download, delta.Download);
                        }
                        repair = true;
                    }
                    _loaded = true;
                    _retryLoad = false;
                    _data = result;
                    _recovery = message;
                    _version++;
                    _saved = repair ? _version - 1 : _version;
                    _writeFailed = false;
                }
            }
        }

        internal bool Save()
        {
            lock (_io)
            {
                if (_retryLoad)
                {
                    Load();
                    if (_retryLoad) return false;
                }
                lock (_gate) if (_version == _saved) return true;
                var snapshot = Snapshot(out long version);
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    string? backup = null;
                    if (File.Exists(_path))
                    {
                        var current = ReadFile(_path, out var invalid);
                        // Preserve unreadable originals separately. Never rotate a
                        // corrupt primary onto the last usable backup.
                        backup = current != null && invalid.Count == 0
                            ? _path + ".bak" : _path + ".invalid-" + Guid.NewGuid().ToString("N");
                    }
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(file, snapshot, JsonOptions);
                        file.Flush(flushToDisk: true);
                    }
                    if (backup == null) File.Move(temp, _path);
                    else File.Replace(temp, _path, backup);
                    // An Add during I/O has a later version and will be saved next time.
                    lock (_gate) { _saved = version; _writeFailed = false; }
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    lock (_gate) _writeFailed = true;
                    Debug.WriteLine($"[TrafficLogger] 保存失败: {ex.Message}");
                    return false;
                }
                finally
                {
                    try { File.Delete(temp); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
                }
            }
        }
    }
}
