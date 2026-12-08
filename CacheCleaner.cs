using System.IO;
using System.Text;

namespace SteamHelper;

/// <summary>
/// 清缓存：只删「可以重新抓回来」的东西 —— 封面、商店详情、标签、WebView2 的网页缓存。
/// 绝不碰：登录 Cookie（不然又要重新登录）、settings.json、owned.tsv、日志、备份。
/// </summary>
public static class CacheCleaner
{
    /// <summary>会被清理的项（名称 + 路径），只用于界面展示。</summary>
    public static List<(string Name, string Path)> Plan()
    {
        var list = new List<(string, string)>();
        try
        {
            // 去重：CoverCacheDirs() 返回的就是 CacheDir，过去这里会把它加两遍，
            // 于是「当前占用」把同一份缓存算成两倍大。
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string name, string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                if (!Directory.Exists(path)) return;
                if (!seen.Add(Path.GetFullPath(path))) return;
                list.Add((name, path));
            }

            Add("商店详情 / 标签缓存", AppPaths.CacheDir);

            foreach (var cover in CoverCacheDirs()) Add("封面缓存", cover);
            foreach (var web in WebCacheDirs()) Add("网页缓存（不含登录）", web);
        }
        catch { }
        return list;
    }

    private static IEnumerable<string> CoverCacheDirs()
    {
        yield return AppPaths.CacheDir;
    }

    /// <summary>WebView2 的纯缓存目录。刻意跳过 Cookies / Local Storage，登录态才不会丢。</summary>
    private static IEnumerable<string> WebCacheDirs()
    {
        string[] names = { "Cache", "Code Cache", "GPUCache", "Service Worker", "DawnGraphiteCache", "DawnWebGPUCache" };
        foreach (var baseDir in WebViewRoots())
        {
            foreach (var name in names)
            {
                yield return Path.Combine(baseDir, "EBWebView", "Default", name);
                yield return Path.Combine(baseDir, "EBWebView", "Default", "Network", name);
            }
        }
    }

    private static IEnumerable<string> WebViewRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "webview"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamHelper", "webview"),
            Path.Combine(Path.GetTempPath(), "SteamHelperWebView")
        };

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (!seen.Add(dir)) continue;
            yield return dir;
        }
    }

    /// <summary>执行清理，返回（释放字节数，逐条结果）。</summary>
    public static (long bytes, List<string> log) Clear()
    {
        long freed = 0;
        var log = new List<string>();

        void DeleteFileSafe(string path)
        {
            try
            {
                var len = new FileInfo(path).Length;
                File.Delete(path);
                freed += len;
            }
            catch { }
        }

        void ClearDirSafe(string dir, bool removeDir = true)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    DeleteFileSafe(file);

                if (removeDir)
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    try { Directory.Delete(sub, true); } catch { }
                }
            }
            catch { }
        }

        // ① 商店详情 / 标签缓存（含版本标记，删掉下次会自动重抓）
        try
        {
            if (Directory.Exists(AppPaths.CacheDir))
            {
                foreach (var file in Directory.GetFiles(AppPaths.CacheDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith("cover-", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("appdetails", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("tags", StringComparison.OrdinalIgnoreCase))
                    {
                        DeleteFileSafe(file);
                    }
                }
                log.Add("商店详情与标签缓存已清空");
            }
        }
        catch { }

        // ② WebView2 网页缓存（不删 Cookies，登录态保留）
        var clearedWeb = 0;
        foreach (var dir in WebCacheDirs())
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                ClearDirSafe(dir, removeDir: false);
                clearedWeb++;
            }
            catch { }
        }
        if (clearedWeb > 0) log.Add($"网页缓存已清理（{clearedWeb} 个目录，登录态保留）");

        // ③ 内存里的缓存也一起作废，否则界面还显示旧数据
        try { LibraryService.Invalidate(); log.Add("内存缓存已作废"); } catch { }

        log.Add("共释放 " + Human(freed));
        return (freed, log);
    }

    /// <summary>按 1024 进制给出好读的大小。</summary>
    public static string Human(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
    }

    /// <summary>当前缓存占用估算（用于按钮上显示大小）。</summary>
    public static long CurrentSize()
    {
        long total = 0;
        try
        {
            foreach (var (_, path) in Plan())
            {
                if (!Directory.Exists(path)) continue;
                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
            }
        }
        catch { }
        return total;
    }
}
