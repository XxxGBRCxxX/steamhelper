using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SteamHelper;

public class SteamAccount
{
    public long SteamId { get; set; }
    public string AccountName { get; set; } = "";
    public string PersonaName { get; set; } = "";
    public bool AutoLogin { get; set; }
    public string AvatarPath => Path.Combine(SteamContext.ConfigPath, "avatarcache", SteamId + ".png");
    public bool IsCurrent => AutoLogin;
    public string ShortId => SteamId > 0 ? SteamId.ToString() : "—";
}

public static class AccountService
{
    public static string LoginUsersPath => Path.Combine(SteamContext.ConfigPath, "loginusers.vdf");

    public static List<SteamAccount> Load()
    {
        var list = new List<SteamAccount>();
        try
        {
            if (!File.Exists(LoginUsersPath)) return list;
            var root = Vdf.ParseFile(LoginUsersPath);
            if (!root.TryGetValue("users", out var u) || u is not Dictionary<string, object> users) return list;

            foreach (var (key, value) in users)
            {
                if (value is not Dictionary<string, object> entry) continue;
                if (!long.TryParse(key, out var id)) continue;
                list.Add(new SteamAccount
                {
                    SteamId = id,
                    AccountName = Vdf.Str(entry, "AccountName"),
                    PersonaName = Vdf.Str(entry, "PersonaName"),
                    AutoLogin = Vdf.Str(entry, "AutoLogin") == "1"
                });
            }
        }
        catch
        {
            // 读不到就返回空列表
        }
        return list.OrderByDescending(a => a.AutoLogin).ThenBy(a => a.PersonaName).ToList();
    }

    public static bool ShutdownSteam(int timeoutMs = 15000)
    {
        try
        {
            var exe = Path.Combine(SteamContext.SteamPath, "steam.exe");
            if (File.Exists(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "-shutdown", UseShellExecute = false, CreateNoWindow = true });
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs && SteamContext.IsRunning) Thread.Sleep(300);
            return !SteamContext.IsRunning;
        }
        catch
        {
            return !SteamContext.IsRunning;
        }
    }

    /// <summary>异步版：UI 线程上不能 Sleep，否则窗口会「未响应」。</summary>
    public static async Task<bool> ShutdownSteamAsync(int timeoutMs = 15000)
    {
        try
        {
            var exe = Path.Combine(SteamContext.SteamPath, "steam.exe");
            if (File.Exists(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "-shutdown", UseShellExecute = false, CreateNoWindow = true });

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs && SteamContext.IsRunning)
                await Task.Delay(300);
            return !SteamContext.IsRunning;
        }
        catch
        {
            return !SteamContext.IsRunning;
        }
    }

    private static DateTime _lastStartAt = DateTime.MinValue;

    public static void StartSteam()
    {
        try
        {
            // Steam 已经在跑就别再拉一个：重复拉起会连弹好几个「注册表路径当前不可写」
            if (SteamContext.IsRunning) return;
            if (DateTime.Now - _lastStartAt < TimeSpan.FromSeconds(15)) return;
            _lastStartAt = DateTime.Now;

            var exe = Path.Combine(SteamContext.SteamPath, "steam.exe");
            if (File.Exists(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch
        {
            // 起不来就交给用户手动开
        }
    }

    public static (bool ok, string message) Switch(long steamId, bool restartSteam)
    {
        var current = Load().FirstOrDefault(a => a.AutoLogin);
        if (current != null && current.SteamId == steamId)
            return (true, "已经是这个账号了，没有改动。");

        if (SteamContext.IsRunning)
        {
            if (!ShutdownSteam())
                return (false, "没能关掉 Steam，请手动完全退出后再切换。");
        }

        try
        {
            var text = File.ReadAllText(LoginUsersPath);
            AppPaths.Ensure();
            var backupDir = Path.Combine(AppPaths.Root, "backup");
            Directory.CreateDirectory(backupDir);
            var backupFile = Path.Combine(backupDir, $"loginusers-{DateTime.Now:yyyyMMdd-HHmmss}.vdf");
            File.Copy(LoginUsersPath, backupFile, true);

            var before = Load().Count;
            var updated = SetAutoLogin(text, steamId);
            if (updated == null) return (false, "loginusers.vdf 结构不认识，没敢改。");
            File.WriteAllText(LoginUsersPath, updated, new UTF8Encoding(false));

            // 写完立刻回读校验：账号数不能变，目标账号必须是 AutoLogin=1
            var after = Load();
            var target = after.FirstOrDefault(a => a.SteamId == steamId);
            if (after.Count != before || target == null || !target.AutoLogin)
            {
                File.Copy(backupFile, LoginUsersPath, true);
                return (false, "写入后校验没通过，已回滚到修改前的文件。");
            }

            SteamContext.Reload();
            if (restartSteam) StartSteam();
            return (true, restartSteam ? "已切换，正在重新启动 Steam。" : "已写入，下次启动 Steam 会自动登录这个账号。");
        }
        catch (Exception ex)
        {
            return (false, "切换失败：" + ex.Message);
        }
    }

    /// <summary>把目标账号的 AutoLogin 设为 1，其余为 0；用块级定位，尽量少动原文件。</summary>
    public static string? ApplyAutoLogin(string text, long targetId) => SetAutoLogin(text, targetId);

    private static string? SetAutoLogin(string text, long targetId)
    {
        var blocks = new List<(int start, int end, long id)>();
        foreach (Match m in Regex.Matches(text, "\"(\\d{17})\"\\s*\\r?\\n\\s*\\{"))
        {
            if (!long.TryParse(m.Groups[1].Value, out var id)) continue;
            var braceIndex = text.IndexOf('{', m.Index);
            if (braceIndex < 0) continue;
            var close = MatchBrace(text, braceIndex);
            if (close < 0) return null;
            blocks.Add((m.Index, close, id));
        }

        if (blocks.Count == 0) return null;

        var sb = new StringBuilder(text);
        foreach (var (start, end, id) in blocks)
        {
            var segment = sb.ToString(start, end - start + 1);
            var replaced = Regex.Replace(segment, "(\"AutoLogin\"\\s*)\"[01]\"", m => m.Groups[1].Value + (id == targetId ? "\"1\"" : "\"0\""));
            sb.Remove(start, end - start + 1).Insert(start, replaced);
        }
        return sb.ToString();
    }

    private static int MatchBrace(string text, int openIndex)
    {
        int depth = 0;
        for (int i = openIndex; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static (string text, string kind) _statusCache = ("", "");
    private static DateTime _statusAt = DateTime.MinValue;
    private static readonly object StatusLock = new();

    /// <summary>
    /// 当前在玩什么：靠进程路径落在哪个游戏目录判断。
    /// 结果缓存 15 秒：界面是 4 秒刷一次，而全进程枚举 + 逐个读 MainModule 会开几百个句柄，
    /// 过去每 4 秒做一遍，界面会周期性卡顿、句柄数一直涨。
    /// </summary>
    public static (string text, string kind) DetectStatus(IReadOnlyList<GameEntry> games)
    {
        lock (StatusLock)
        {
            if ((DateTime.Now - _statusAt).TotalSeconds < 15 && _statusAt != DateTime.MinValue)
                return _statusCache;
        }

        var result = DetectStatusCore(games);

        lock (StatusLock)
        {
            _statusCache = result;
            _statusAt = DateTime.Now;
        }
        return result;
    }

    private static (string text, string kind) DetectStatusCore(IReadOnlyList<GameEntry> games)
    {
        if (!SteamContext.IsRunning) return ("Steam 未运行", "offline");

        var candidates = games.Where(g => g.Installed && !string.IsNullOrWhiteSpace(g.Path) && g.Path.Length > 3).ToList();
        if (candidates.Count == 0) return ("Steam 在线", "online");

        try
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string? path = null;
                    try { path = p.MainModule?.FileName; }
                    catch { continue; }
                    if (string.IsNullOrEmpty(path)) continue;

                    var hit = candidates.FirstOrDefault(g => path.StartsWith(g.Path, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) return ($"正在玩 {hit.Name}", "playing");
                }
            }
        }
        catch
        {
            // 进程枚举失败就只报在线
        }

        return ("Steam 在线，当前没在游戏里", "online");
    }
    /// <summary>账号数据的「最后修改时间」，用于判断界面要不要重建。</summary>
    public static DateTime Stamp()
    {
        try
        {
            var file = System.IO.Path.Combine(SteamContext.SteamPath, "config", "loginusers.vdf");
            return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
        }
        catch { return DateTime.MinValue; }
    }}
