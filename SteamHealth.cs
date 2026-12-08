using System.IO;

namespace SteamHelper;

/// <summary>
/// Steam 本地健康检查：库文件夹、磁盘空间、下载缓存、云存档冲突风险。
/// 只读 vdf/目录状态，不改任何东西；真正动手的入口在修复页。
/// </summary>
public static class SteamHealth
{
    public sealed class LibraryFolder
    {
        public string Path { get; init; } = "";
        public bool Exists { get; init; }
        public bool Writable { get; init; }
        public long FreeBytes { get; init; }
        public int AppCount { get; init; }

        public string Status => !Exists ? "路径不存在（可能换过硬盘）"
            : !Writable ? "存在但不可写"
            : FreeBytes < 5L * 1024 * 1024 * 1024 ? "空间不足 5 GB"
            : "正常";
    }

    /// <summary>读 libraryfolders.vdf，列出所有库文件夹及其健康状态。</summary>
    public static List<LibraryFolder> LibraryFolders()
    {
        var list = new List<LibraryFolder>();
        try
        {
            var vdf = System.IO.Path.Combine(SteamContext.SteamPath, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
            {
                // 很老的安装：只有 Steam 目录本身
                list.Add(Probe(SteamContext.SteamPath));
                return list;
            }

            var text = File.ReadAllText(vdf);
            foreach (var (_, value) in EnumeratePaths(text))
                list.Add(Probe(value));

            if (list.Count == 0) list.Add(Probe(SteamContext.SteamPath));
        }
        catch (Exception ex) { App.LogError(ex, "SteamHealth.LibraryFolders"); }
        return list;
    }

    private static IEnumerable<(string Key, string Path)> EnumeratePaths(string text)
    {
        // libraryfolders.vdf 的结构是 "path"  "D:\\SteamLibrary"
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            text, "\"path\"\\s+\"([^\"]+)\""))
        {
            var raw = m.Groups[1].Value.Replace("\\\\", "\\");
            if (!string.IsNullOrWhiteSpace(raw)) yield return ("path", raw);
        }
    }

    private static LibraryFolder Probe(string path)
    {
        var exists = false;
        var writable = false;
        long free = 0;
        var apps = 0;

        try
        {
            exists = Directory.Exists(path);
            if (exists)
            {
                // 用「能不能建一个临时文件」判断可写，比读 ACL 更直接
                try
                {
                    var probe = System.IO.Path.Combine(path, ".steamhelper-write-test");
                    File.WriteAllText(probe, "1");
                    File.Delete(probe);
                    writable = true;
                }
                catch { writable = false; }

                try
                {
                    var drive = new DriveInfo(System.IO.Path.GetPathRoot(path) ?? "C:\\");
                    free = drive.AvailableFreeSpace;
                }
                catch { }

                var appsDir = System.IO.Path.Combine(path, "steamapps");
                if (Directory.Exists(appsDir))
                {
                    try { apps = Directory.GetFiles(appsDir, "appmanifest_*.acf").Length; } catch { }
                }
            }
        }
        catch { }

        return new LibraryFolder
        {
            Path = path,
            Exists = exists,
            Writable = writable,
            FreeBytes = free,
            AppCount = apps
        };
    }

    /// <summary>下载缓存目录大小（steamapps\downloading + 各库的 downloading）。</summary>
    public static (long bytes, int folders) DownloadCacheSize()
    {
        long total = 0;
        var count = 0;
        try
        {
            foreach (var lib in LibraryFolders())
            {
                var dir = System.IO.Path.Combine(lib.Path, "steamapps", "downloading");
                if (!Directory.Exists(dir)) continue;
                count++;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
            }
        }
        catch { }
        return (total, count);
    }

    /// <summary>
    /// 云存档冲突风险：本地 remote 目录里有文件比 remotecache.vdf 记录的时间更新，
    /// 说明上次没同步成功（离线玩最常见）。返回有风险的 appid 列表。
    /// </summary>
    public static List<long> CloudConflictRisk()
    {
        var result = new List<long>();
        try
        {
            var userData = System.IO.Path.Combine(SteamContext.SteamPath, "userdata");
            if (!Directory.Exists(userData)) return result;

            foreach (var userDir in Directory.GetDirectories(userData))
            {
                foreach (var appDir in Directory.GetDirectories(userDir))
                {
                    var remote = System.IO.Path.Combine(appDir, "remote");
                    if (!Directory.Exists(remote)) continue;

                    var cacheFile = System.IO.Path.Combine(appDir, "remotecache.vdf");
                    if (!File.Exists(cacheFile)) continue;

                    DateTime cacheTime;
                    try { cacheTime = File.GetLastWriteTimeUtc(cacheFile); } catch { continue; }

                    var newestRemote = cacheTime;
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(remote, "*", SearchOption.AllDirectories))
                        {
                            var t = File.GetLastWriteTimeUtc(f);
                            if (t > newestRemote) newestRemote = t;
                        }
                    }
                    catch { }

                    // 本地文件比缓存记录新 30 分钟以上 → 大概率没同步上去
                    if ((newestRemote - cacheTime).TotalMinutes > 30 &&
                        long.TryParse(System.IO.Path.GetFileName(appDir), out var appId))
                        result.Add(appId);
                }
            }
        }
        catch (Exception ex) { App.LogError(ex, "SteamHealth.CloudConflictRisk"); }
        return result;
    }

    /// <summary>一键生成健康报告（给修复页的向导用）。</summary>
    public static string Report()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Steam 本地健康检查　" + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        sb.AppendLine();

        var libs = LibraryFolders();
        sb.AppendLine($"库文件夹：{libs.Count} 个");
        foreach (var l in libs)
            sb.AppendLine($"  · {l.Path}　{l.Status}　剩余 {CacheCleaner.Human(l.FreeBytes)}　{l.AppCount} 个游戏");

        var (bytes, folders) = DownloadCacheSize();
        sb.AppendLine();
        sb.AppendLine($"下载缓存：{CacheCleaner.Human(bytes)}（{folders} 个 downloading 目录）");

        var risk = CloudConflictRisk();
        sb.AppendLine($"云存档可疑（本地比记录新）：{risk.Count} 个" +
                      (risk.Count > 0 ? "　AppID：" + string.Join("、", risk.Take(10)) : ""));

        sb.AppendLine();
        sb.AppendLine("建议：");
        var bad = libs.Where(l => !l.Exists || !l.Writable || l.FreeBytes < 5L * 1024 * 1024 * 1024).ToList();
        if (bad.Count == 0) sb.AppendLine("  · 库文件夹都正常。");
        else foreach (var l in bad) sb.AppendLine($"  · 处理 {l.Path}：{l.Status}");

        if (bytes > 20L * 1024 * 1024 * 1024)
            sb.AppendLine($"  · 下载缓存超过 20 GB，可以清理（未下完的进度会丢）。");

        if (risk.Count > 0)
            sb.AppendLine("  · 有云存档没同步：先联网启动一次对应游戏，让 Steam 把本地传上去，别直接开新档。");

        return sb.ToString();
    }
}
