using System.IO;

namespace SteamHelper;

/// <summary>清除本程序保存的个人数据。只动 SteamHelper 自己的目录，绝不碰 Steam 本体。</summary>
public static class DataWipe
{
    public static string Describe()
        => string.Join("\n", new[]
        {
            "· 设置（含网页 Cookie、Web API Key）",
            "· 统计历史、价格历史、通知记录",
            "· 缓存（封面、标签、商店信息）",
            "· 内置浏览器的登录数据（webview 配置目录）",
            "· 备份（hosts / loginusers / localconfig 的历史副本）",
        });

    public static List<string> Targets()
    {
        var list = new List<string>
        {
            Path.Combine(AppPaths.Root, "settings.json"),
            Path.Combine(AppPaths.Root, "stats.json"),
            Path.Combine(AppPaths.Root, "price-history.json"),
            Path.Combine(AppPaths.Root, "notifications.json"),
            AppPaths.CacheDir,
            AppPaths.HostsBackupDir,
            Path.Combine(AppPaths.Root, "backup"),
            Path.Combine(AppPaths.Root, "collections-backup"),
            Path.Combine(AppContext.BaseDirectory, "webview"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamHelper"),
            Path.Combine(Path.GetTempPath(), "SteamHelperWebView"),
        };
        return list;
    }

    /// <summary>执行清理，返回删掉的条目数与失败项。</summary>
    public static (int removed, List<string> failed) Wipe()
    {
        var removed = 0;
        var failed = new List<string>();

        foreach (var path in Targets())
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                    removed++;
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                    removed++;
                }
            }
            catch (Exception ex)
            {
                failed.Add($"{path}: {ex.Message}");
            }
        }

        // 设置对象在内存里也清掉，避免刚删完又被写回去
        App.Settings.Reset();
        try { App.Settings.Save(); } catch { /* 目录可能已删，忽略 */ }

        return (removed, failed);
    }
}
