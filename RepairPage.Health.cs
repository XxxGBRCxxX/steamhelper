using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>修复页的「本地健康检查」卡片（库文件夹 / 磁盘 / 下载缓存 / 云存档风险）。</summary>
public partial class RepairPage
{
    private Border BuildHealthCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            Margin = new Thickness(0, 0, 0, 12),
            Tag = "repair-health"
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "本地健康检查",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        stack.Children.Add(new TextBlock
        {
            Text = "库文件夹是否还在、磁盘够不够、下载缓存多大、有没有云存档没同步成功 —— 一次查完，DirectX/杀软这些猜不出来的问题多半在这里。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var result = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            MinHeight = 92,
            MaxHeight = 220,
            Margin = new Thickness(0, 10, 0, 0),
            Background = (Brush)Application.Current.Resources["AppBg"],
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        };

        var run = new Button
        {
            Content = "开始检查",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var cleanCache = new Button
        {
            Content = "清理下载缓存",
            Style = (Style)Application.Current.Resources["GhostButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(8, 10, 0, 0)
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(run);
        buttons.Children.Add(cleanCache);
        stack.Children.Add(buttons);
        stack.Children.Add(result);

        run.Click += (_, _) =>
        {
            try
            {
                result.Text = SteamHealth.Report();
            }
            catch (Exception ex)
            {
                result.Text = "检查失败：" + ex.Message;
                App.LogError(ex, "RepairPage.HealthRun");
            }
        };

        cleanCache.Click += (_, _) =>
        {
            try
            {
                var (bytes, folders) = SteamHealth.DownloadCacheSize();
                if (folders == 0)
                {
                    MessageBox.Show("没有找到 downloading 目录，说明现在没有未完成的下载。", "清理下载缓存");
                    return;
                }

                if (MessageBox.Show(
                        $"将删除 {folders} 个 downloading 目录里的内容（约 {CacheCleaner.Human(bytes)}）。\n\n" +
                        "已经下完的游戏不受影响；没下完的部分需要重新下。继续吗？",
                        "清理下载缓存", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                var removed = 0;
                foreach (var lib in SteamHealth.LibraryFolders())
                {
                    var dir = Path.Combine(lib.Path, "steamapps", "downloading");
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        foreach (var d in Directory.GetDirectories(dir))
                        {
                            try { Directory.Delete(d, true); removed++; } catch { }
                        }
                        foreach (var f in Directory.GetFiles(dir))
                        {
                            try { File.Delete(f); removed++; } catch { }
                        }
                    }
                    catch (Exception ex) { App.LogError(ex, "RepairPage.CleanDownloadCache"); }
                }

                result.Text = $"已清理 {removed} 项，约释放 {CacheCleaner.Human(bytes)}。";
                Toast.Show($"下载缓存已清理（{removed} 项）", "ok", 6000);
            }
            catch (Exception ex)
            {
                Toast.Show("清理失败：" + ex.Message, "error", 6000);
            }
        };

        card.Child = stack;
        return card;
    }
}
