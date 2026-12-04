// QueueWal.cs — 下载队列 WAL（同构移植自 RDQueueWAL.m，行格式与 Mac 版一致）
//   一行一条 JSON（enqueued/started/progress/terminal）；末尾半截行丢弃、其余全有效；
//   进度 5% 节流；终态即离开队列；>200 行或终态远超存活任务时原子压缩。
using System.IO;
using System.Text;
using System.Text.Json;

namespace Miliu.Download;

public static class QueueWalOps
{
    public const string Enqueued = "enqueued";
    public const string Started = "started";
    public const string Progress = "progress";
    public const string Terminal = "terminal";
    public const double ProgressStepPercent = 5.0;

    public static string EncodeLine(Dictionary<string, object?> record)
    {
        var line = JsonSerializer.Serialize(record, JsonOpts);
        return line.Replace("\n", " ").Replace("\r", " ");
    }

    public static List<Dictionary<string, JsonElement>> DecodeLines(string text)
    {
        var outList = new List<Dictionary<string, JsonElement>>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("op", out var op) &&
                    op.ValueKind == JsonValueKind.String)
                {
                    var dict = new Dictionary<string, JsonElement>();
                    foreach (var p in doc.RootElement.EnumerateObject()) dict[p.Name] = p.Value.Clone();
                    outList.Add(dict);
                }
                else
                {
                    // 只有文件末尾那行可能半截；中间坏行同样丢弃，绝不让一行坏数据废掉整条队列
                }
            }
            catch { /* bad line */ }
        }
        return outList;
    }

    /// 逐物理行独立解码：撕裂的 UTF-8 不得把整个文件（含先前全部有效记录）变成空日志。
    public static (List<Dictionary<string, JsonElement>> Records, int Discarded) DecodeData(byte[] data)
    {
        var records = new List<Dictionary<string, JsonElement>>();
        int bad = 0, start = 0;
        while (start < data.Length)
        {
            int end = Array.IndexOf(data, (byte)'\n', start);
            if (end < 0) end = data.Length;
            try
            {
                var line = Encoding.UTF8.GetString(data, start, end - start);
                var parsed = DecodeLines(line);
                records.AddRange(parsed);
            }
            catch
            {
                bad++;   // 撕裂/非法行
            }
            start = (end < data.Length) ? end + 1 : data.Length;
        }
        return (records, bad);
    }

    /// 重放：终态即离开队列（完成后不再占位）。
    public static List<Dictionary<string, JsonElement>> Replay(List<Dictionary<string, JsonElement>> records)
    {
        var live = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            var op = r.TryGetValue("op", out var opEl) && opEl.ValueKind == JsonValueKind.String ? opEl.GetString() : null;
            var id = r.TryGetValue("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            if (string.IsNullOrEmpty(op) || string.IsNullOrEmpty(id)) continue;
            switch (op)
            {
                case QueueWalOps.Enqueued:
                    var item = new Dictionary<string, JsonElement>(r);
                    item.Remove("op");
                    item["identifier"] = idEl.Clone();
                    if (!item.ContainsKey("percent") || item["percent"].ValueKind != JsonValueKind.Number)
                        item["percent"] = JsonSerializer.SerializeToElement(0);
                    if (!item.ContainsKey("wasRunning") || item["wasRunning"].ValueKind != JsonValueKind.True &&
                        !(item["wasRunning"].ValueKind == JsonValueKind.False))
                        item["wasRunning"] = JsonSerializer.SerializeToElement(false);
                    live[id!] = item;
                    break;
                case QueueWalOps.Started:
                    if (live.TryGetValue(id!, out var st)) st["wasRunning"] = JsonSerializer.SerializeToElement(true);
                    break;
                case QueueWalOps.Progress:
                    if (r.TryGetValue("percent", out var pct) && pct.ValueKind == JsonValueKind.Number &&
                        live.TryGetValue(id!, out var pr))
                        pr["percent"] = pct.Clone();
                    break;
                case QueueWalOps.Terminal:
                    live.Remove(id!);
                    break;
            }
        }
        return live.Values
            .OrderBy(it => it.TryGetValue("position", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0)
            .ThenBy(it => it.TryGetValue("identifier", out var i) ? i.GetString() : "")
            .ToList();
    }

    public static bool ShouldLogProgress(double lastLogged, double current)
    {
        if (!double.IsFinite(current)) return false;
        var clamped = Math.Clamp(current, 0.0, 100.0);
        if (!double.IsFinite(lastLogged) || lastLogged < 0) return clamped > 0.0;
        return Math.Abs(clamped - lastLogged) >= ProgressStepPercent;
    }

    public static bool CompactionNeeded(int lineCount, int liveCount)
    {
        // 200 行是小文件（约几十 KB），超过即有重放成本；
        // 终态记录多于存活任务 4 倍时即使行数不多也该收一次（大量短任务场景）。
        if (lineCount > 200) return true;
        return liveCount > 0 && lineCount > liveCount * 4 + 20;
    }

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };
}

public sealed class QueueWal
{
    private readonly string _file;
    private readonly object _gate = new();
    private readonly Dictionary<string, double> _lastLoggedPercent = new();

    public QueueWal(string file)
    {
        _file = file;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        if (!File.Exists(_file)) File.Create(_file).Dispose();
    }

    public void AppendRecord(Dictionary<string, object?> record)
    {
        var line = QueueWalOps.EncodeLine(record);
        lock (_gate)
        {
            using var fs = new FileStream(_file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            PrepareAppend(fs);
            fs.Seek(0, SeekOrigin.End);
            fs.Write(Encoding.UTF8.GetBytes(line + "\n"));
        }
    }

    /// 保留无换行结尾的完整最后一条记录（补 \n）；只丢弃非法未收尾后缀。
    /// 绝不把新记录接在撕裂行之后。
    private static void PrepareAppend(FileStream fs)
    {
        var end = fs.Length;
        if (end == 0) return;
        long cursor = end, tailStart = 0;
        bool found = false;
        var buf = new byte[4096];
        while (cursor > 0 && !found)
        {
            var len = (int)Math.Min(cursor, 4096);
            var offset = cursor - len;
            fs.Seek(offset, SeekOrigin.Begin);
            if (fs.Read(buf, 0, len) != len) return;   // 短读 fail closed
            for (int i = len; i > 0; i--)
                if (buf[i - 1] == (byte)'\n') { tailStart = offset + i; found = true; break; }
            cursor = offset;
        }
        if (tailStart == end) return;
        var tail = new byte[end - tailStart];
        fs.Seek(tailStart, SeekOrigin.Begin);
        if (fs.Read(tail, 0, tail.Length) != tail.Length) return;
        var (records, bad) = QueueWalOps.DecodeData(tail);
        if (bad == 0 && records.Count == 1)
        {
            fs.Seek(0, SeekOrigin.End);
            fs.Write(Encoding.UTF8.GetBytes("\n"));
        }
        else
        {
            fs.SetLength(tailStart);   // truncate 到最后一条完整记录之后
        }
    }

    public void AppendEnqueued(Dictionary<string, object?> record, int position)
    {
        var line = new Dictionary<string, object?>(record) { ["op"] = QueueWalOps.Enqueued, ["position"] = position };
        AppendRecord(line);
    }

    public void AppendStarted(string identifier)
    {
        if (string.IsNullOrEmpty(identifier)) return;
        AppendRecord(new() { ["op"] = QueueWalOps.Started, ["id"] = identifier });
    }

    public void AppendProgress(string identifier, double percent)
    {
        if (string.IsNullOrEmpty(identifier)) return;
        bool shouldLog;
        lock (_lastLoggedPercent)
        {
            shouldLog = QueueWalOps.ShouldLogProgress(
                _lastLoggedPercent.TryGetValue(identifier, out var last) ? last : -1.0, percent);
            if (shouldLog) _lastLoggedPercent[identifier] = Math.Clamp(percent, 0.0, 100.0);
        }
        if (!shouldLog) return;
        AppendRecord(new() { ["op"] = QueueWalOps.Progress, ["id"] = identifier, ["percent"] = Math.Clamp(percent, 0.0, 100.0) });
    }

    public void AppendTerminal(string identifier, int state)
    {
        if (string.IsNullOrEmpty(identifier)) return;
        lock (_lastLoggedPercent) { _lastLoggedPercent.Remove(identifier); }
        AppendRecord(new() { ["op"] = QueueWalOps.Terminal, ["id"] = identifier, ["state"] = state });
    }

    public List<Dictionary<string, JsonElement>> RecoveredItems()
    {
        lock (_gate)
        {
            byte[] data;
            try { data = File.ReadAllBytes(_file); } catch { return new(); }
            var (records, _) = QueueWalOps.DecodeData(data);
            return QueueWalOps.Replay(records);
        }
    }

    public void CompactIfNeeded()
    {
        lock (_gate)
        {
            byte[] data;
            try { data = File.ReadAllBytes(_file); } catch { return; }   // 读失败绝不覆盖现有日志
            var (records, bad) = QueueWalOps.DecodeData(data);
            var live = QueueWalOps.Replay(records);
            if (!QueueWalOps.CompactionNeeded(records.Count, live.Count) && bad == 0) return;
            var sb = new StringBuilder();
            foreach (var item in live)
            {
                var record = new Dictionary<string, object?>();
                foreach (var p in item)
                {
                    if (p.Key is "percent" or "wasRunning" or "identifier") continue;
                    record[p.Key] = p.Key == "id"
                        ? (p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : JsonSerializer.Serialize(p.Value))
                        : JsonSerializer.Deserialize<object>(p.Value.GetRawText());
                }
                record["id"] = item.TryGetValue("identifier", out var id) ? id.GetString() : null;
                record["op"] = QueueWalOps.Enqueued;
                var line = QueueWalOps.EncodeLine(record);
                sb.AppendLine(line);
                var pct = item.TryGetValue("percent", out var pe) && pe.ValueKind == JsonValueKind.Number ? pe.GetDouble() : 0;
                if (pct > 0)
                {
                    var progress = QueueWalOps.EncodeLine(new()
                        { ["op"] = QueueWalOps.Progress, ["id"] = item["identifier"].GetString(), ["percent"] = pct });
                    sb.AppendLine(progress);
                }
            }
            // 原子替换：先写临时文件再 replace，绝不出现「压缩了一半」的日志
            var tmp = _file + ".compact.tmp";
            File.WriteAllText(tmp, sb.ToString());
            File.Replace(tmp, _file, null);
        }
    }

    public void Truncate()
    {
        lock (_gate) { File.WriteAllText(_file, ""); }
        lock (_lastLoggedPercent) { _lastLoggedPercent.Clear(); }
    }
}
