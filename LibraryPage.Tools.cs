using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>库页的两个小工具：随机挑一个、导出当前筛选结果。</summary>
public partial class LibraryPage
{
    /// <summary>当前筛选后、界面正在显示的那批游戏（和 _allView 一致）。</summary>
    private List<GameEntry> CurrentView() => _allView.ToList();

    private void PickRandom()
    {
        try
        {
            var pool = CurrentView();
            if (pool.Count == 0)
            {
                Toast.Show("当前筛选结果为空，先放宽条件再试", "warn", 4000);
                return;
            }

            // 默认优先「没玩过」的，其次全部；右键菜单可以只挑没玩过的
            var untouched = pool.Where(g => g.PlaytimeMinutes <= 0).ToList();
            var candidates = untouched.Count > 0 && App.Settings.Data.RandomPickUntouchedOnly ? untouched : pool;

            if (candidates.Count == 0) candidates = pool;

            var pick = candidates[Random.Shared.Next(candidates.Count)];

            var launch = MessageBox.Show(
                $"帮你挑了一个：{pick.Name}" + Environment.NewLine +
                (pick.PlaytimeMinutes > 0 ? $"已玩 {(pick.PlaytimeMinutes >= 60 ? $"{pick.PlaytimeMinutes / 60.0:F1} 小时" : pick.PlaytimeMinutes + " 分钟")}" : "还没玩过") +
                Environment.NewLine + Environment.NewLine + "现在启动它吗？",
                "随机挑一个", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (launch == MessageBoxResult.Yes && pick.Installed) GameLaunch.WithCloudCheck(pick.AppId, pick.Name);
            else if (launch == MessageBoxResult.Yes) Toast.Show("这个游戏没安装，先在 Steam 里装一下", "info", 5000);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.PickRandom");
            Toast.Show("随机挑选失败：" + ex.Message, "error", 5000);
        }
    }

    private void ExportCurrent()
    {
        try
        {
            var pool = CurrentView();
            if (pool.Count == 0)
            {
                Toast.Show("没有可导出的内容", "warn", 4000);
                return;
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出当前列表",
                Filter = "表格 (*.csv)|*.csv",
                FileName = $"SteamHelper-库-{DateTime.Now:yyyyMMdd-HHmm}.csv",
                InitialDirectory = AppPaths.Root
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var sb = new StringBuilder();
            sb.AppendLine("游戏名,AppID,游玩分钟,已安装,大小GB,状态,最近运行,入库时间");
            foreach (var g in pool)
            {
                sb.AppendLine(string.Join(",",
                    Csv(g.Name),
                    g.AppId,
                    g.PlaytimeMinutes,
                    g.Installed ? "是" : "否",
                    (g.SizeOnDisk / 1024.0 / 1024 / 1024).ToString("F2"),
                    Csv(GameStates.LabelOf(GameStates.Get(g.AppId))),
                    g.LastPlayedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(g.LastPlayedUnix).LocalDateTime.ToString("yyyy-MM-dd") : "",
                    g.AddedAt > DateTime.MinValue ? g.AddedAt.ToString("yyyy-MM-dd") : ""));
            }

            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));

            var rows = pool.Count;
            Toast.Show($"已导出 {rows} 个游戏", "ok", 5000);
            try { Shell.Open(dlg.FileName); } catch { }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.ExportCurrent");
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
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
