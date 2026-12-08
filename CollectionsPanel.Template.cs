using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 收藏夹模板 + 整库导出：
/// · 套用模板：一键建出玩家常用的几个收藏夹，并按规则填（未玩 / 已通关 / 多人…）
/// · 导出 HTML：把整个库导成一张可离线打开的长图式网页，方便发社区求建议
/// </summary>
public partial class CollectionsPanel
{
    /// <summary>模板按钮行（挂在备份行下面）。</summary>
    private FrameworkElement BuildTemplateRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var template = new Button
        {
            Content = "套用常用模板…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "一键建出「未玩 / 在玩 / 已通关 / 多人」这几个常用收藏夹"
        };
        template.Click += (_, _) => ApplyCollectionTemplate();

        var export = new Button
        {
            Content = "导出整库 HTML…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            ToolTip = "把当前所有收藏夹与游戏导成一个可在浏览器打开的网页"
        };
        export.Click += (_, _) => ExportHtml();

        row.Children.Add(template);
        row.Children.Add(export);
        return row;
    }

    /// <summary>标准四件套：未玩（0 分钟）/ 在玩（有存档但不到 2 小时）/ 已通关（成就 100%）/ 多人。</summary>
    private void ApplyCollectionTemplate()
    {
        try
        {
            if (MessageBox.Show(
                    "将新建（或补上成员）这几个收藏夹：" + Environment.NewLine +
                    "· 未玩　（游玩时长 0 分钟）" + Environment.NewLine +
                    "· 在玩　（0 < 时长 ≤ 2 小时）" + Environment.NewLine +
                    "· 已通关（成就 100%）" + Environment.NewLine +
                    "· 多人　（分类含多人 / 在线合作）" + Environment.NewLine + Environment.NewLine +
                    "只改编辑区，点「保存到 Steam」才写盘。继续吗？",
                    "套用常用模板", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _snapshot = _file;

            var untouched = _games.Where(g => g.PlaytimeMinutes <= 0).Select(g => g.AppId).ToList();
            var playing = _games.Where(g => g.PlaytimeMinutes > 0 && g.PlaytimeMinutes <= 120).Select(g => g.AppId).ToList();
            var cleared = _games.Where(g => AchievementStore.IsPerfect(g.AppId))
                .Select(g => g.AppId).ToList();
            var multi = _games.Where(g =>
            {
                var tags = StoreService.GetCachedTags(g.AppId);
                return tags.Any(t => t.Contains("多人", StringComparison.OrdinalIgnoreCase) ||
                                     t.Contains("在线合作", StringComparison.OrdinalIgnoreCase) ||
                                     t.Contains("合作", StringComparison.OrdinalIgnoreCase));
            }).Select(g => g.AppId).ToList();

            var plans = new (string Name, List<long> Ids)[]
            {
                ("未玩", untouched),
                ("在玩", playing),
                ("已通关", cleared),
                ("多人", multi)
            };

            var created = 0;
            foreach (var (name, ids) in plans)
            {
                if (ids.Count == 0) continue;
                var target = CollectionsService.GetOrCreate(_file, name);
                if (target == null || target.IsReadOnly) continue;
                foreach (var id in ids) if (!target.Added.Contains(id)) target.Added.Add(id);
                created++;
            }

            RenderCollections();
            _status.Text = $"已套用模板：{created} 个收藏夹（还没写盘，点「保存到 Steam」生效）";
            Toast.Show($"模板已套用（{created} 个收藏夹）", "ok", 6000);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.ApplyTemplate");
            Toast.Show("套用模板失败：" + ex.Message, "error", 6000);
        }
    }

    /// <summary>导出 HTML：离线可开，卡片式排列，按收藏夹分组。</summary>
    private void ExportHtml()
    {
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出整库",
                Filter = "网页 (*.html)|*.html",
                FileName = $"SteamHelper-库-{DateTime.Now:yyyyMMdd-HHmm}.html",
                InitialDirectory = BackupDir
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var nameOf = _games.ToDictionary(g => g.AppId, g => g.Name);
            var minutes = _games.ToDictionary(g => g.AppId, g => g.PlaytimeMinutes);

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.AppendLine($"<title>SteamHelper 库导出 {DateTime.Now:yyyy-MM-dd}</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{background:#141821;color:#e8edf6;font-family:'Microsoft YaHei',sans-serif;margin:0;padding:28px}");
            sb.AppendLine("h1{font-size:26px;margin:0 0 6px}h2{font-size:17px;margin:26px 0 10px;color:#7fb6ff}");
            sb.AppendLine(".meta{color:#8a94a6;font-size:12px;margin-bottom:18px}");
            sb.AppendLine(".grid{display:flex;flex-wrap:wrap;gap:8px}");
            sb.AppendLine(".card{width:210px;background:#1c212b;border-radius:10px;padding:10px 12px}");
            sb.AppendLine(".card b{font-size:13px;display:block;margin-bottom:4px}");
            sb.AppendLine(".card span{font-size:11px;color:#8a94a6}");
            sb.AppendLine(".tag{display:inline-block;background:#252b37;border-radius:6px;padding:1px 6px;margin:2px 4px 0 0;font-size:10px;color:#a8b2c4}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine($"<h1>我的 Steam 库</h1><div class=\"meta\">导出于 {DateTime.Now:yyyy-MM-dd HH:mm}　·　{_games.Count} 个游戏　·　{_file.Collections.Values.Count(c => !c.IsReadOnly)} 个收藏夹</div>");

            foreach (var c in _file.Collections.Values.Where(x => !x.IsReadOnly).OrderBy(x => x.Name, StringComparer.CurrentCulture))
            {
                if (c.Added.Count == 0) continue;
                sb.AppendLine($"<h2>{Escape(c.Name)}（{c.Added.Count}）</h2><div class=\"grid\">");
                foreach (var id in c.Added.OrderByDescending(id => minutes.TryGetValue(id, out var m) ? m : 0).Take(80))
                {
                    var name = nameOf.TryGetValue(id, out var n) && !string.IsNullOrWhiteSpace(n) ? n : "AppID " + id;
                    var h = minutes.TryGetValue(id, out var mm) && mm > 0 ? $"{mm / 60.0:F1} 小时" : "未玩过";
                    var tags = string.Join("", StoreService.GetCachedTags(id).Take(3)
                        .Select(t => $"<i class=\"tag\">{Escape(t)}</i>"));
                    sb.AppendLine($"<div class=\"card\"><b>{Escape(name)}</b><span>{h}　·　AppID {id}</span><div>{tags}</div></div>");
                }
                sb.AppendLine("</div>");
            }

            sb.AppendLine("<div class=\"meta\" style=\"margin-top:26px\">由 SteamHelper 导出</div></body></html>");
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(false));

            _status.Text = "已导出整库：" + dlg.FileName;
            Toast.Show("已导出整库 HTML", "ok", 6000);

            try { Shell.Open(dlg.FileName); } catch { }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.ExportHtml");
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
        }
    }

    private static string Escape(string s) => (s ?? "")
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
