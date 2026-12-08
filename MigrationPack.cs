using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace SteamHelper;

/// <summary>
/// 换机迁移包：把「本程序设置 + 收藏夹 + Steam 库文件夹清单 + 下载地区」打成一个 zip，
/// 新机器上导入就能少配一遍。刻意不含账号信息与 Cookie（那是凭证，不该随便搬）。
/// </summary>
public static class MigrationPack
{
    public static string DefaultPath =>
        Path.Combine(AppPaths.Root, $"SteamHelper-迁移包-{DateTime.Now:yyyyMMdd-HHmm}.zip");

    public sealed class Manifest
    {
        public string Version { get; set; } = "";
        public string SavedAt { get; set; } = "";
        public string SteamPath { get; set; } = "";
        public int CellId { get; set; }
        public int Collections { get; set; }
        public List<string> Included { get; set; } = new();
    }

    /// <summary>导出迁移包，返回（路径，清单）。</summary>
    public static (string? path, Manifest? manifest, string message) Export(string targetPath)
    {
        try
        {
            var manifest = new Manifest
            {
                Version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "",
                SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                SteamPath = SteamContext.SteamPath,
                CellId = DownloadSpeedLog.CurrentCellId(),
                Collections = 0
            };

            using (var zip = ZipFile.Open(targetPath, ZipArchiveMode.Create))
            {
                void AddFile(string? path, string entryName)
                {
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                    try
                    {
                        zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
                        manifest.Included.Add(entryName);
                    }
                    catch { }
                }

                AddFile(Path.Combine(AppPaths.Root, "settings.json"), "settings.json");

                var cloud = Path.Combine(SteamContext.SteamPath, "userdata",
                    SteamContext.SteamId64.ToString(), "config", "cloudstorage", "cloud-storage-namespace-1.json");
                AddFile(cloud, "cloud-storage-namespace-1.json");

                AddFile(Path.Combine(SteamContext.SteamPath, "steamapps", "libraryfolders.vdf"), "libraryfolders.vdf");
                AddFile(Path.Combine(AppPaths.Root, "tag-groups.json"), "tag-groups.json");
                AddFile(Path.Combine(AppPaths.Root, "game-states.json"), "game-states.json");

                try
                {
                    manifest.Collections = File.Exists(cloud)
                        ? CollectionsService.Load().Collections.Values.Count(c => !c.IsReadOnly)
                        : 0;
                }
                catch { }

                var entry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                using var stream = entry.Open();
                using var writer = new StreamWriter(stream);
                writer.Write(JsonSerializer.Serialize(manifest,
                    new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }

            return (targetPath, manifest, "导出成功");
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MigrationPack.Export");
            return (null, null, "导出失败：" + ex.Message);
        }
    }

    /// <summary>读清单（不落地），用于导入前展示。</summary>
    public static Manifest? ReadManifest(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry("manifest.json");
            if (entry == null) return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<Manifest>(reader.ReadToEnd());
        }
        catch { return null; }
    }

    /// <summary>
    /// 导入：settings.json 与收藏夹会覆盖本机；libraryfolders.vdf 只解到备份目录，
    /// 由用户自己决定要不要替换（路径和本机磁盘强相关，自动替换风险高）。
    /// </summary>
    public static (int restored, string message) Import(string zipPath)
    {
        try
        {
            var restored = 0;
            var note = new List<string>();

            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;

                switch (e.Name)
                {
                    case "settings.json":
                        // 先备份本机设置，再覆盖，最后把内存里的设置重新读一遍。
                        // 少了最后一步，下一次任何 Save() 都会用旧值把刚导入的设置写回去。
                        try
                        {
                            var settingsPath = Path.Combine(AppPaths.Root, "settings.json");
                            if (File.Exists(settingsPath))
                                File.Copy(settingsPath,
                                    Path.Combine(AppPaths.Root, $"settings-before-import-{DateTime.Now:yyyyMMdd-HHmmss}.json"),
                                    true);
                        }
                        catch { }

                        e.ExtractToFile(Path.Combine(AppPaths.Root, "settings.json"), true);
                        try
                        {
                            App.Settings.Reload();
                            ThemeManager.Apply(App.Settings.Data);
                        }
                        catch { }
                        restored++;
                        note.Add("设置");
                        break;

                    case "tag-groups.json":
                        e.ExtractToFile(Path.Combine(AppPaths.Root, "tag-groups.json"), true);
                        restored++;
                        note.Add("标签合并规则");
                        break;

                    case "game-states.json":
                        e.ExtractToFile(Path.Combine(AppPaths.Root, "game-states.json"), true);
                        restored++;
                        note.Add("游戏状态标记");
                        break;

                    case "cloud-storage-namespace-1.json":
                    {
                        var target = Path.Combine(SteamContext.SteamPath, "userdata",
                            SteamContext.SteamId64.ToString(), "config", "cloudstorage", "cloud-storage-namespace-1.json");
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        e.ExtractToFile(target, true);
                        restored++;
                        note.Add("收藏夹");
                        break;
                    }

                    case "libraryfolders.vdf":
                    {
                        // 不当场替换：先放到备份目录，让用户自己决定
                        var keep = Path.Combine(AppPaths.Root, "migrated-libraryfolders.vdf");
                        e.ExtractToFile(keep, true);
                        note.Add("库文件夹清单（已存为 migrated-libraryfolders.vdf，需要时自行替换）");
                        break;
                    }
                }
            }

            App.Note($"导入迁移包：恢复 {restored} 项");
            return (restored, note.Count == 0 ? "包里没有可恢复的项" : "已恢复：" + string.Join("、", note));
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MigrationPack.Import");
            return (0, "导入失败：" + ex.Message);
        }
    }
}
