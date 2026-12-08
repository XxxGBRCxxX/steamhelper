using System.IO;
using System.IO.Compression;

namespace SteamHelper;

/// <summary>
/// 本地存档备份：把 userdata 里各游戏的 remote（存档）打包成 zip，可查看历史、可回滚。
/// 与云冲突检测配对 —— 检测到"本地比云新"时，先备份一份，再让用户决定要不要覆盖。
/// </summary>
public static class SaveBackup
{
    public static string Dir
    {
        get
        {
            var dir = Path.Combine(AppPaths.Root, "saves");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>备份全部游戏存档（只打 remote 目录，体积通常几十 MB）。返回 zip 路径与文件数。</summary>
    public static (string? path, int files, long bytes) BackupAll()
    {
        try
        {
            var userData = Path.Combine(SteamContext.SteamPath, "userdata");
            if (!Directory.Exists(userData)) return (null, 0, 0);

            var name = $"saves-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
            var target = Path.Combine(Dir, name);

            var count = 0;
            long total = 0;

            using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
            {
                foreach (var userDir in Directory.GetDirectories(userData))
                {
                    var userName = Path.GetFileName(userDir);
                    foreach (var appDir in Directory.GetDirectories(userDir))
                    {
                        var remote = Path.Combine(appDir, "remote");
                        if (!Directory.Exists(remote)) continue;

                        var appId = Path.GetFileName(appDir);
                        foreach (var f in Directory.EnumerateFiles(remote, "*", SearchOption.AllDirectories))
                        {
                            var rel = Path.GetRelativePath(remote, f).Replace('\\', '/');
                            try
                            {
                                zip.CreateEntryFromFile(f, $"{userName}/{appId}/{rel}", CompressionLevel.Optimal);
                                total += new FileInfo(f).Length;
                                count++;
                            }
                            catch { }
                        }
                    }
                }
            }

            if (count == 0)
            {
                try { File.Delete(target); } catch { }
                return (null, 0, 0);
            }

            Cleanup();
            return (target, count, total);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SaveBackup.BackupAll");
            return (null, 0, 0);
        }
    }

    /// <summary>历史备份（新→旧）。</summary>
    public static List<FileInfo> History()
    {
        try
        {
            return new DirectoryInfo(Dir).GetFiles("saves-*.zip")
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();
        }
        catch { return new List<FileInfo>(); }
    }

    /// <summary>恢复某个备份（会先确认；同名文件覆盖）。返回还原的文件数。</summary>
    public static int Restore(string zipPath)
    {
        try
        {
            var userData = Path.Combine(SteamContext.SteamPath, "userdata");
            var restored = 0;

            // 只允许恢复本程序自己产出的、位于备份目录里的 zip
            var backupRoot = Path.GetFullPath(Dir) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(zipPath).StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
                return 0;

            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;

                // 结构：<userId>/<appId>/<remote 内部路径>
                var parts = e.FullName.Split('/');
                if (parts.Length < 3) continue;

                // 防 Zip Slip：备份目录是普通用户可写的，别人放一个带 .. 或盘符的条目进来，
                // 恢复动作（跑在管理员进程里）就能往任意路径写文件。
                if (parts.Any(p => p == ".." || p.Contains(':') || p.Contains('\\'))) continue;

                var dest = Path.GetFullPath(Path.Combine(userData, parts[0], parts[1], "remote",
                    string.Join('/', parts.Skip(2))).Replace('/', '\\'));

                var root = Path.GetFullPath(userData) + Path.DirectorySeparatorChar;
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    e.ExtractToFile(dest, true);
                    restored++;
                }
                catch { }
            }

            App.Note($"恢复了存档备份 {Path.GetFileName(zipPath)}（{restored} 个文件）");
            return restored;
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SaveBackup.Restore");
            return 0;
        }
    }

    public static void Delete(string zipPath)
    {
        try { File.Delete(zipPath); } catch { }
    }

    /// <summary>只留最近 10 份，避免越攒越多。</summary>
    private static void Cleanup()
    {
        try
        {
            foreach (var f in History().Skip(10)) f.Delete();
        }
        catch { }
    }
}
