using System.IO;
using System.Text;

namespace SteamHelper;

/// <summary>
/// 一次性诊断快照：把「这台机器上 SteamHelper 到底看到了什么」写成两份纯文本，
/// 一份在 %APPDATA%\SteamHelper\logs\diagnostics.txt，另一份在系统临时目录
/// （%TEMP%\SteamHelper\_diagnostics.txt）—— 给协作排障用，不再写死开发者本机路径。
/// 里面不含 Cookie / API Key 原文，只有「有没有」。
/// </summary>
public static class Diagnostics
{
    private static string WorkspaceCopy => Path.Combine(Path.GetTempPath(), "SteamHelper", "_diagnostics.txt");

    public static void Dump(string stage)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"SteamHelper {typeof(Diagnostics).Assembly.GetName().Version}");
            sb.AppendLine($"生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}　（阶段：{stage}）");
            sb.AppendLine();

            sb.AppendLine("== 账号 ==");
            sb.AppendLine($"Steam 路径      : {(string.IsNullOrWhiteSpace(SteamContext.SteamPath) ? "(未找到)" : SteamContext.SteamPath)}");
            sb.AppendLine($"SteamId64       : {(SteamContext.SteamId64 > 0 ? SteamContext.SteamId64.ToString() : "(未读到)")}");
            sb.AppendLine($"昵称            : {(string.IsNullOrWhiteSpace(SteamContext.PersonaName) ? "(未读到)" : SteamContext.PersonaName)}");
            sb.AppendLine($"Cookie 已配置   : {(Session.HasCookie ? "是" : "否")}");
            sb.AppendLine($"API Key 已配置  : {(string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey) ? "否" : "是")}");
            sb.AppendLine();

            sb.AppendLine("== 库 ==");
            var games = LibraryService.LoadAll();
            sb.AppendLine($"LoadAll() 条目  : {games.Count}");
            sb.AppendLine($"  其中已安装    : {games.Count(g => g.Installed)}");
            sb.AppendLine($"已购缓存(_owned): {LibraryService.OwnedCount}");
            sb.AppendLine($"有标签的游戏    : {games.Count(g => StoreService.GetCachedTags(g.AppId).Count > 0)}");
            sb.AppendLine($"有成就数据的    : {AchievementStore.Count}");
            sb.AppendLine($"完美通关        : {games.Count(g => AchievementStore.IsPerfect(g.AppId))}");
            sb.AppendLine();

            sb.AppendLine("== 其它 ==");
            sb.AppendLine($"收藏(watchlist) : {Watchlist.Count}");
            var snaps = ValueHistory.All();
            sb.AppendLine($"总价快照        : {snaps.Count} 次" + (snaps.Count > 0 ? $"，最近 {snaps[^1].At:MM-dd HH:mm} ¥{snaps[^1].Cents / 100.0:F2}（{snaps[^1].Games} 个游戏）" : ""));
            sb.AppendLine($"后台补数据状态  : {StartupFetch.Status}");
            sb.AppendLine();

            sb.AppendLine("== 余额 / 点数（最近一次结果）==");
            sb.AppendLine($"余额            : {(CookieSync.Balance is { Length: > 0 } b ? b : "(空)")}");
            sb.AppendLine($"点数            : {(CookieSync.Points.HasValue ? CookieSync.Points.Value.ToString() : "(空)")}");
            sb.AppendLine($"好友数          : {(CookieSync.Friends.HasValue ? CookieSync.Friends.Value.ToString() : "(空)")}");
            sb.AppendLine();

            var text = sb.ToString();

            var dir = Path.Combine(AppPaths.Root, "logs");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), text, Encoding.UTF8);

            try
            {
                var wsDir = Path.GetDirectoryName(WorkspaceCopy);
                if (!string.IsNullOrEmpty(wsDir))
                {
                    Directory.CreateDirectory(wsDir);   // 临时目录下没有 SteamHelper 子目录，先建出来
                    File.WriteAllText(WorkspaceCopy, text, Encoding.UTF8);
                }
            }
            catch
            {
                // 临时目录不可写就只留 AppData 那份
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "Diagnostics.Dump");
        }
    }
}
