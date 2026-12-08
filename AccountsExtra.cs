using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamHelper;

/// <summary>
/// 账号管理的补充能力：删除 loginusers.vdf 里的账号条目、登记「Steam 还没记住」的账号。
/// 删除一定先备份 + 回读校验；登记只写本程序自己的文件，绝不伪造 Steam 的登录信息。
/// </summary>
public static class AccountsExtra
{
    private static string ExtraFile => Path.Combine(AppPaths.Root, "accounts-extra.json");

    public sealed class Extra
    {
        public string AccountName { get; set; } = "";
        public string PersonaName { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public static List<Extra> LoadExtra()
    {
        try
        {
            return File.Exists(ExtraFile)
                ? JsonSerializer.Deserialize<List<Extra>>(File.ReadAllText(ExtraFile)) ?? new()
                : new();
        }
        catch { return new(); }
    }

    private static void SaveExtra(List<Extra> list)
    {
        try
        {
            File.WriteAllText(ExtraFile, JsonSerializer.Serialize(list,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { App.LogError(ex, "AccountsExtra.SaveExtra"); }
    }

    /// <summary>登记一个账号（只在本程序里显示，等 Steam 登录过之后会自动并进正式列表）。</summary>
    public static (bool ok, string message) Register(string accountName, string personaName)
    {
        accountName = accountName.Trim();
        if (accountName.Length < 2) return (false, "账号名太短。");

        // 已经在 loginusers.vdf 里就提示去扫描，不用登记
        if (AccountService.Load().Any(a => string.Equals(a.AccountName, accountName, StringComparison.OrdinalIgnoreCase)))
            return (false, "这个账号 Steam 已经记住了，直接在列表里点它就能切换。");

        var list = LoadExtra();
        if (list.Any(x => string.Equals(x.AccountName, accountName, StringComparison.OrdinalIgnoreCase)))
            return (false, "这个账号已经登记过了。");

        list.Add(new Extra
        {
            AccountName = accountName,
            PersonaName = personaName.Trim(),
            Note = "等待 Steam 登录一次"
        });
        SaveExtra(list);
        return (true, $"已登记「{accountName}」。第一次登录请在 Steam 客户端完成，之后它会自动出现在正式列表里。");
    }

    public static void Unregister(string accountName)
    {
        var list = LoadExtra();
        list.RemoveAll(x => string.Equals(x.AccountName, accountName, StringComparison.OrdinalIgnoreCase));
        SaveExtra(list);
    }

    /// <summary>
    /// 从 loginusers.vdf 删除一个账号条目（Steam 不再记住它）。
    /// 当前自动登录的账号不允许删，避免 Steam 起不来。
    /// </summary>
    public static (bool ok, string message) Forget(long steamId)
    {
        try
        {
            var accounts = AccountService.Load();
            var target = accounts.FirstOrDefault(a => a.SteamId == steamId);
            if (target == null) return (false, "列表里没有这个账号。");

            if (target.AutoLogin || steamId == SteamContext.SteamId64)
                return (false, "这是当前账号，不能删。先切换到别的账号再来删。");

            var path = AccountService.LoginUsersPath;
            if (!File.Exists(path)) return (false, "找不到 loginusers.vdf。");

            var text = File.ReadAllText(path);
            var updated = RemoveBlock(text, steamId);
            if (updated == null) return (false, "loginusers.vdf 结构不认识，没敢改。");

            AppPaths.Ensure();
            var backupDir = Path.Combine(AppPaths.Root, "backup");
            Directory.CreateDirectory(backupDir);
            var backup = Path.Combine(backupDir, $"loginusers-{DateTime.Now:yyyyMMdd-HHmmss}.vdf");
            File.Copy(path, backup, true);

            var before = accounts.Count;
            File.WriteAllText(path, updated, new UTF8Encoding(false));

            // 回读校验：条数必须少 1，且目标确实没了
            var after = AccountService.Load();
            if (after.Count != before - 1 || after.Any(a => a.SteamId == steamId))
            {
                File.Copy(backup, path, true);
                return (false, "写入后校验没通过，已回滚。");
            }

            SteamContext.Reload();
            return (true, $"已让 Steam 忘掉「{target.PersonaName}」。备份在 backup\\{Path.GetFileName(backup)}");
        }
        catch (Exception ex)
        {
            App.LogError(ex, "AccountsExtra.Forget");
            return (false, "删除失败：" + ex.Message);
        }
    }

    /// <summary>从 VDF 文本里摘掉 "&lt;steamid&gt;" { ... } 这一段（按大括号配平）。</summary>
    private static string? RemoveBlock(string text, long steamId)
    {
        var key = "\"" + steamId + "\"";
        var at = text.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return null;

        var brace = text.IndexOf('{', at);
        if (brace < 0) return null;

        var depth = 0;
        var end = -1;
        for (var i = brace; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) { end = i; break; }
            }
        }
        if (end < 0) return null;

        // 连带这一行前面的空白一起吃掉，避免留下空行
        var start = at;
        while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t')) start--;
        if (start > 0 && (text[start - 1] == '\n' || text[start - 1] == '\r')) start--;

        var tail = end + 1;
        while (tail < text.Length && (text[tail] == '\r' || text[tail] == '\n')) tail++;

        return text[..start] + text[tail..];
    }
}
