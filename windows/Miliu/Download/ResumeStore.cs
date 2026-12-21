// ResumeStore.cs — 未完成下载的任务存档：保存在 %LOCALAPPDATA%\Rip\resume\<jobId>.json。
// 只记录重新发起下载所需的候选元数据；进度以磁盘上的已验证分片/部分文件为准，不虚报。
using System.IO;
using System.Text.Json;
using Miliu.Infra;

namespace Miliu.Download;

public sealed class ResumableJob
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string Referrer { get; set; } = "";
    public string SourcePageUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public string Kind { get; set; } = "Video";
    public string Ext { get; set; } = "";
    public List<string> Tiers { get; set; } = new();
    public string DestDir { get; set; } = "";
    public string SuggestedName { get; set; } = "";
    public int Connections { get; set; } = 8;
    /// HLS 断点目录的稳定键：页面刷新导致清单签名路径变化时，仍能找到原分片目录。
    public string? WorkKey { get; set; }
    public int Attempts { get; set; }
    public string State { get; set; } = "running";
    public string? LastError { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public static class ResumeStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    public static string Dir => Path.Combine(AppPaths.DataDir, "resume");

    public static void Save(ResumableJob job)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, job.Id + ".json");
            var tmp = path + ".tmp";
            job.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            File.WriteAllText(tmp, JsonSerializer.Serialize(job, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            try
            {
                var path = Path.Combine(Dir, id + ".json");
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
            }
            catch { }
        }
    }

    /// 用户重新点同一个目标：新的任务取代旧存档，避免下次启动重复续传同一文件。
    public static void RemoveForTarget(string destDir, string suggestedName, string exceptId)
    {
        lock (Gate)
        {
            foreach (var job in LoadAllUnlocked())
                if (job.Id != exceptId && string.Equals(job.DestDir, destDir, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(job.SuggestedName, suggestedName, StringComparison.OrdinalIgnoreCase))
                    Delete(job.Id);
        }
    }

    public static List<ResumableJob> LoadAll()
    {
        lock (Gate) return LoadAllUnlocked();
    }

    private static List<ResumableJob> LoadAllUnlocked()
    {
        var list = new List<ResumableJob>();
        try
        {
            if (!Directory.Exists(Dir)) return list;
            foreach (var file in Directory.EnumerateFiles(Dir, "*.json"))
            {
                try
                {
                    var job = JsonSerializer.Deserialize<ResumableJob>(File.ReadAllText(file));
                    if (job == null || string.IsNullOrWhiteSpace(job.Id) || string.IsNullOrWhiteSpace(job.Url)
                        || string.IsNullOrWhiteSpace(job.DestDir) || string.IsNullOrWhiteSpace(job.SuggestedName)) continue;
                    list.Add(job);
                }
                catch (Exception ex) { RdLog.Warn("resume", $"忽略损坏的任务存档 {Path.GetFileName(file)} :: {ex.Message}"); }
            }
        }
        catch (Exception ex) { RdLog.Warn("resume", "读取任务存档失败: " + ex.Message); }
        return list.OrderBy(j => j.UpdatedAt, StringComparer.Ordinal).ToList();
    }
}
