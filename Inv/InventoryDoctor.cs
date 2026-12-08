using System.IO;

namespace SteamHelper.Inv;

public enum IssueLevel { Info, Warn }

public sealed class InventoryIssue
{
    public IssueLevel Level { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    /// <summary>点「打开」时要跳到的目录（空串表示不给按钮）。</summary>
    public string Path { get; init; } = "";
}

/// <summary>
/// 库存完整性检查：只报「能确定的问题」，不做任何自动删除。
///
/// 查三类：
///  ① 同一个 appid 在多个库里都有 appmanifest（搬过库但旧目录没清干净）—— 库页会去重只显示一条，
///     但磁盘上那份几百 MB 的残留不会自己消失，这里把位置指出来；
///  ② manifest 说装在 X，X 目录却不存在（Steam 里会显示「已安装」但点启动报错）；
///  ③ 已安装但在本地配置里读不到任何时长（不是错，但要提醒「时长来自 localconfig，可能登录了别的账号」）。
/// </summary>
public static class InventoryDoctor
{
    public static List<InventoryIssue> Check(IEnumerable<GameEntry> games)
    {
        var issues = new List<InventoryIssue>();
        var list = games.ToList();

        foreach (var dup in list.GroupBy(g => g.AppId).Where(g => g.Count() > 1))
        {
            var first = dup.First();
            issues.Add(new InventoryIssue
            {
                Level = IssueLevel.Warn,
                Title = $"重复安装：{first.Name}（AppID {dup.Key}）",
                Detail = "同一个游戏在多个库目录里都有 appmanifest，库页只显示一条；旧库里的那份可以在 Steam 里卸载清掉。",
                Path = first.LibraryRoot
            });
        }

        foreach (var g in list.Where(g => g.Installed))
        {
            var dir = string.IsNullOrEmpty(g.LibraryRoot) || string.IsNullOrEmpty(g.InstallDir)
                ? ""
                : Path.Combine(g.LibraryRoot, "steamapps", "common", g.InstallDir);

            if (dir.Length > 0 && !Directory.Exists(dir))
            {
                issues.Add(new InventoryIssue
                {
                    Level = IssueLevel.Warn,
                    Title = $"目录缺失：{g.Name}（AppID {g.AppId}）",
                    Detail = "appmanifest 说它装在这里，但目录不存在。Steam 里会显示「已安装」、点启动会报错，"
                           + "在 Steam 里「卸载」再「安装」一次即可修复。",
                    Path = Path.Combine(g.LibraryRoot, "steamapps", "common")
                });
                continue;
            }

            if (g.PlaytimeMinutes == 0)
            {
                issues.Add(new InventoryIssue
                {
                    Level = IssueLevel.Info,
                    Title = $"时长读不到：{g.Name}（AppID {g.AppId}）",
                    Detail = "已安装但 localconfig 里没有这个游戏的 Playtime（常见于换了账号、或用 Steam 家庭共享装的）。"
                           + "点上面的「刷新库存」会用官方接口补一次。",
                    Path = g.LibraryRoot
                });
            }
        }

        return issues
            .OrderBy(i => i.Level)
            .ThenBy(i => i.Title, StringComparer.CurrentCulture)
            .ToList();
    }
}
