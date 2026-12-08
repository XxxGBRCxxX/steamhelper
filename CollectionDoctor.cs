using System.IO;
using System.Text;
using System.Windows;

namespace SteamHelper;

/// <summary>
/// 收藏夹体检：找出空收藏夹、同名重复、以及「指向已卸载且商店也查不到」的孤儿条目。
/// 只列问题 + 提供一键处理，不会自己乱删。
/// </summary>
public static class CollectionDoctor
{
    public sealed class Issue
    {
        public string Kind { get; init; } = "";
        public string Target { get; init; } = "";
        public string Detail { get; init; } = "";
        public Action? Fix { get; init; }
    }

    /// <summary>体检：返回问题列表（Fix 可直接执行）。</summary>
    public static List<Issue> Check(CollectionsFile file, List<GameEntry> games)
    {
        var issues = new List<Issue>();
        try
        {
            var known = new HashSet<long>(games.Select(g => g.AppId));

            // ① 空收藏夹
            foreach (var c in file.Collections.Values.Where(c => !c.IsReadOnly && c.Added.Count == 0))
            {
                var target = c;
                issues.Add(new Issue
                {
                    Kind = "空收藏夹",
                    Target = target.Name,
                    Detail = "没有任何游戏",
                    Fix = () => { file.Collections.Remove(target.Id); }
                });
            }

            // ② 同名重复（名字相同但 id 不同）：留成员多的那个
            foreach (var g in file.Collections.Values
                         .Where(c => !c.IsReadOnly)
                         .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                         .Where(g => g.Count() > 1))
            {
                var keep = g.OrderByDescending(c => c.Added.Count).First();
                foreach (var dup in g.Where(c => c.Id != keep.Id))
                {
                    var victim = dup;
                    issues.Add(new Issue
                    {
                        Kind = "同名重复",
                        Target = victim.Name,
                        Detail = $"{victim.Added.Count} 个游戏（保留 {keep.Added.Count} 个的那份）",
                        Fix = () => { file.Collections.Remove(victim.Id); }
                    });
                }
            }

            // ③ 孤儿条目：不在库里，且商店缓存也查不到名字
            foreach (var c in file.Collections.Values.Where(c => !c.IsReadOnly))
            {
                foreach (var id in c.Added.Where(id => !known.Contains(id))
                             .Where(id => string.IsNullOrWhiteSpace(StoreService.GetCached(id)?.Name)))
                {
                    var appId = id;
                    var target = c;
                    issues.Add(new Issue
                    {
                        Kind = "孤儿条目",
                        Target = $"AppID {appId}",
                        Detail = $"在「{target.Name}」里，但库里没有、商店也没缓存",
                        Fix = () => { target.Added.Remove(appId); }
                    });
                }
            }
        }
        catch (Exception ex) { App.LogError(ex, "CollectionDoctor.Check"); }
        return issues;
    }

    /// <summary>导出 CSV（收藏夹 × 游戏），给 Excel 用。</summary>
    public static string ExportCsv(string path, CollectionsFile file, List<GameEntry> games)
    {
        try
        {
            var byId = games.ToDictionary(g => g.AppId, g => g);
            var sb = new StringBuilder();
            sb.AppendLine("收藏夹,AppID,游戏名,游玩分钟,已安装,状态");

            foreach (var c in file.Collections.Values.Where(c => !c.IsReadOnly).OrderBy(c => c.Name))
            {
                foreach (var id in c.Added)
                {
                    var g = byId.TryGetValue(id, out var hit) ? hit : null;
                    var name = g?.Name ?? StoreService.GetCached(id)?.Name ?? "";
                    var minutes = g?.PlaytimeMinutes ?? 0;
                    var installed = g?.Installed == true ? "是" : "否";
                    var state = GameStates.LabelOf(GameStates.Get(id));
                    sb.AppendLine($"{Csv(c.Name)},{id},{Csv(name)},{minutes},{installed},{Csv(state)}");
                }
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));   // 带 BOM，Excel 直接认得中文
            return sb.ToString().Split('\n').Length + " 行";
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionDoctor.ExportCsv");
            return "导出失败：" + ex.Message;
        }
    }

    private static string Csv(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Contains(',') || s.Contains('"')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;
    }
}
