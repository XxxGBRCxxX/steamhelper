using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SteamHelper;

/// <summary>
/// 「导出诊断包」：把版本、环境、日志、设置（脱敏）打成一个 zip，方便反馈问题时一次说清。
/// 刻意不打包账号密码、Cookie 与 maFile —— 只收诊断需要的。
/// </summary>
public static class DiagnosticPack
{
    public static string DefaultName => $"SteamHelper-诊断-{DateTime.Now:yyyyMMdd-HHmm}.zip";

    public static (string? path, string message) Build(string targetPath)
    {
        try
        {
            var logDir = Path.Combine(AppPaths.Root, "logs");
            var included = new List<string>();

            using (var zip = ZipFile.Open(targetPath, ZipArchiveMode.Create))
            {
                void AddText(string entryName, string content)
                {
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    writer.Write(content);
                    included.Add(entryName);
                }

                void AddFile(string? path, string entryName)
                {
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                    try
                    {
                        zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
                        included.Add(entryName);
                    }
                    catch { }
                }

                // ① 环境与版本
                var sb = new StringBuilder();
                sb.AppendLine("SteamHelper 诊断包");
                sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("版本：" + (typeof(DiagnosticPack).Assembly.GetName().Version?.ToString(3) ?? "?"));
                sb.AppendLine("系统：" + Environment.OSVersion);
                sb.AppendLine("64 位系统：" + Environment.Is64BitOperatingSystem);
                sb.AppendLine("管理员：" + App.IsAdmin);
                sb.AppendLine("数据目录：" + AppPaths.Root);
                sb.AppendLine("Steam 目录：" + SteamContext.SteamPath);
                sb.AppendLine("账号数：" + AccountService.Load().Count);
                sb.AppendLine("最后操作：" + App.LastAction);
                AddText("环境.txt", sb.ToString());

                // ② 日志（全收，日志不大）
                if (Directory.Exists(logDir))
                {
                    foreach (var f in Directory.GetFiles(logDir))
                    {
                        var name = Path.GetFileName(f);
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.Length > 4 * 1024 * 1024) continue;   // 单个日志超过 4MB 就不带
                            AddFile(f, "logs/" + name);
                        }
                        catch { }
                    }
                }

                // ③ 设置（脱敏：去掉可能含隐私的字段）
                try
                {
                    var settings = Path.Combine(AppPaths.Root, "settings.json");
                    if (File.Exists(settings))
                    {
                        var text = File.ReadAllText(settings);
                        foreach (var key in new[] { "ApiKey", "Cookie", "WebApiKey" })
                        {
                            text = System.Text.RegularExpressions.Regex.Replace(text,
                                $"(\"{key}\"\\s*:\\s*)\"[^\"]*\"", "$1\"(已脱敏)\"");
                        }
                        AddText("settings.json", text);
                    }
                }
                catch { }

                // ④ 清单
                AddText("包含文件.txt", string.Join(Environment.NewLine, included));
            }

            return (targetPath, $"已打包 {included.Count} 个文件");
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DiagnosticPack.Build");
            return (null, "打包失败：" + ex.Message);
        }
    }
}
