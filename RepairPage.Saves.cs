using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>修复页的「存档备份」卡片：一键备份 / 查看历史 / 恢复 / 打开目录。</summary>
public partial class RepairPage
{
    private Border BuildSaveBackupCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            Margin = new Thickness(0, 0, 0, 12),
            Tag = "repair-saves"
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "存档备份",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        stack.Children.Add(new TextBlock
        {
            Text = "把 userdata 里所有游戏的本地存档打包一份（只打 remote 目录，通常几十 MB）。只留最近 10 份；恢复到某个备份会覆盖同名文件，恢复前请先退出相关游戏。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var info = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        void RefreshInfo()
        {
            try
            {
                var list = SaveBackup.History();
                info.Text = list.Count == 0
                    ? "还没有备份。"
                    : $"共 {list.Count} 份备份，最近：{list[0].Name}（{CacheCleaner.Human(list[0].Length)}）";
            }
            catch { info.Text = ""; }
        }

        var backup = new Button
        {
            Content = "立即备份存档",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 10, 8, 0)
        };
        backup.Click += (_, _) =>
        {
            try
            {
                var (path, files, bytes) = SaveBackup.BackupAll();
                if (path == null)
                {
                    MessageBox.Show("没有找到可备份的存档（userdata 下没有 remote 目录）。", "存档备份");
                    return;
                }
                Toast.Show($"已备份 {files} 个存档文件（{CacheCleaner.Human(bytes)}）", "ok", 6000);
                RefreshInfo();
            }
            catch (Exception ex) { Toast.Show("备份失败：" + ex.Message, "error", 6000); }
        };

        var history = new Button
        {
            Content = "历史与恢复…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 10, 8, 0)
        };
        history.Click += (_, _) =>
        {
            try
            {
                var list = SaveBackup.History();
                if (list.Count == 0)
                {
                    MessageBox.Show("还没有备份，先点「立即备份存档」。", "存档备份");
                    return;
                }

                var win = new Window
                {
                    Title = "存档备份历史",
                    Width = 620,
                    Height = 440,
                    Owner = Window.GetWindow(this),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Background = (Brush)Application.Current.Resources["AppBg"]
                };

                var panel = new StackPanel { Margin = new Thickness(16) };
                var header = new TextBlock
                {
                    Text = "选一个备份恢复（会覆盖同名存档文件）",
                    FontSize = 13,
                    Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                    Margin = new Thickness(0, 0, 0, 10)
                };
                panel.Children.Add(header);

                var listBox = new ListBox { Height = 300, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
                foreach (var f in list)
                    listBox.Items.Add($"{f.LastWriteTime:yyyy-MM-dd HH:mm}　{CacheCleaner.Human(f.Length)}　{f.Name}");

                panel.Children.Add(listBox);

                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

                var restore = new Button
                {
                    Content = "恢复选中的备份",
                    Style = (Style)Application.Current.Resources["PrimaryButton"],
                    Height = 32
                };
                restore.Click += (_, _) =>
                {
                    var i = listBox.SelectedIndex;
                    if (i < 0 || i >= list.Count) { Toast.Show("先选一个备份", "warn", 4000); return; }
                    var picked = list[i];

                    if (MessageBox.Show(
                            $"恢复 {picked.Name}？\n\n会把压缩包里的存档写回 userdata，同名文件被覆盖。\n恢复前请先退出相关游戏。",
                            "恢复存档", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;

                    var n = SaveBackup.Restore(picked.FullName);
                    Toast.Show(n > 0 ? $"已恢复 {n} 个存档文件" : "恢复失败，详见 crash.log",
                        n > 0 ? "ok" : "error", 6000);
                    win.Close();
                };

                var del = new Button
                {
                    Content = "删除这份",
                    Style = (Style)Application.Current.Resources["GhostButton"],
                    Height = 32,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                del.Click += (_, _) =>
                {
                    var i = listBox.SelectedIndex;
                    if (i < 0 || i >= list.Count) return;
                    SaveBackup.Delete(list[i].FullName);
                    list.RemoveAt(i);
                    listBox.Items.RemoveAt(i);
                    RefreshInfo();
                };

                var openDir = new Button
                {
                    Content = "打开备份目录",
                    Style = (Style)Application.Current.Resources["GhostButton"],
                    Height = 32,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                openDir.Click += (_, _) => { try { SteamContext.OpenFolder(SaveBackup.Dir); } catch { } };

                row.Children.Add(restore);
                row.Children.Add(del);
                row.Children.Add(openDir);
                panel.Children.Add(row);

                win.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                win.ShowDialog();
                RefreshInfo();
            }
            catch (Exception ex) { Toast.Show("打开历史失败：" + ex.Message, "error", 6000); }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(backup);
        buttons.Children.Add(history);
        stack.Children.Add(buttons);
        stack.Children.Add(info);

        RefreshInfo();
        card.Child = stack;
        return card;
    }
}
