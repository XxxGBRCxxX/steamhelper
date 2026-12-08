using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>收藏面板的「体检」与「导出 CSV」按钮（挂在模板行下面）。</summary>
public partial class CollectionsPanel
{
    private FrameworkElement BuildDoctorRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var doctor = new Button
        {
            Content = "收藏夹体检…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "找出空收藏夹、同名重复、孤儿条目（库里没有且商店查不到）"
        };
        doctor.Click += (_, _) => RunDoctor();

        var csv = new Button
        {
            Content = "导出 CSV…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            ToolTip = "把「收藏夹 × 游戏」导成表格，Excel 直接打开"
        };
        csv.Click += (_, _) => ExportCsvFile();

        row.Children.Add(doctor);
        row.Children.Add(csv);
        return row;
    }

    private void RunDoctor()
    {
        try
        {
            var issues = CollectionDoctor.Check(_file, _games);
            if (issues.Count == 0)
            {
                MessageBox.Show("体检通过：没有空收藏夹、没有同名重复、没有孤儿条目。", "收藏夹体检");
                return;
            }

            var win = new Window
            {
                Title = "收藏夹体检",
                Width = 660,
                Height = 520,
                Owner = Window.GetWindow(this),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)Application.Current.Resources["AppBg"]
            };

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock
            {
                Text = $"发现 {issues.Count} 个问题（勾上要处理的，点「处理选中的」）",
                FontSize = 13,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                Margin = new Thickness(0, 0, 0, 10)
            });

            var boxes = new List<(CheckBox Box, CollectionDoctor.Issue Issue)>();
            var listPanel = new StackPanel();

            foreach (var issue in issues)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
                var cb = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
                var text = new TextBlock
                {
                    Text = $"[{issue.Kind}] {issue.Target}　{issue.Detail}",
                    FontSize = 12,
                    Margin = new Thickness(8, 0, 0, 0),
                    Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 540
                };
                line.Children.Add(cb);
                line.Children.Add(text);
                listPanel.Children.Add(line);
                boxes.Add((cb, issue));
            }

            panel.Children.Add(new ScrollViewer
            {
                Height = 340,
                Content = listPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };

            var apply = new Button
            {
                Content = "处理选中的",
                Style = (Style)Application.Current.Resources["PrimaryButton"],
                Height = 32
            };
            apply.Click += (_, _) =>
            {
                var n = 0;
                foreach (var (box, issue) in boxes)
                {
                    if (box.IsChecked != true) continue;
                    try { issue.Fix?.Invoke(); n++; } catch { }
                }

                _snapshot = _file;   // 允许撤销
                RenderCollections();
                win.Close();
                _status.Text = $"已处理 {n} 个问题（还没写盘，点「保存到 Steam」生效）";
                Toast.Show($"已处理 {n} 个收藏夹问题", "ok", 6000);
            };

            var cancel = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.Resources["GhostButton"],
                Height = 32,
                Margin = new Thickness(8, 0, 0, 0)
            };
            cancel.Click += (_, _) => win.Close();

            buttons.Children.Add(apply);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            win.Content = panel;
            win.ShowDialog();
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.RunDoctor");
            Toast.Show("体检失败：" + ex.Message, "error", 6000);
        }
    }

    private void ExportCsvFile()
    {
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出收藏夹 CSV",
                Filter = "表格 (*.csv)|*.csv",
                FileName = $"SteamHelper-收藏夹-{DateTime.Now:yyyyMMdd}.csv",
                InitialDirectory = BackupDir
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var result = CollectionDoctor.ExportCsv(dlg.FileName, _file, _games);
            _status.Text = "已导出 CSV：" + dlg.FileName + "（" + result + "）";
            Toast.Show("CSV 已导出（" + result + "）", "ok", 6000);
            try { Shell.Open(dlg.FileName); } catch { }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.ExportCsvFile");
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
        }
    }
}
