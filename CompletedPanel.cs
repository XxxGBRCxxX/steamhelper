using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 下载页的「已完成」区块：列出已安装且不在下载中的游戏，点「启动」用 Steam 直接开。
/// 纯代码实现（不新增 XAML），避免改动下载页既有布局结构。
/// </summary>
public class CompletedPanel : Border
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new();
    private bool _loaded;

    public CompletedPanel()
    {
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(16);
        Margin = new Thickness(0, 12, 0, 0);
        Background = (Brush)Application.Current.Resources["CardBg"];
        BorderBrush = (Brush)Application.Current.Resources["BorderSoft"];
        BorderThickness = new Thickness(1);

        var root = new StackPanel();

        var head = new Grid();
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock
        {
            Text = "已完成",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(title);

        var refresh = new Button
        {
            Content = "刷新",
            Style = (Style)Application.Current.Resources["GhostButton"],
            HorizontalAlignment = HorizontalAlignment.Right
        };
        refresh.Click += async (_, _) => await LoadAsync();
        head.Children.Add(refresh);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = "已安装且当前不在下载中的游戏（与 Steam 库同步）。点「启动」用 Steam 打开。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });

        root.Children.Add(_list);

        _status.FontSize = 11;
        _status.Margin = new Thickness(0, 6, 0, 0);
        _status.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        root.Children.Add(_status);

        Child = root;

        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await LoadAsync();
        };
    }

    private async Task LoadAsync()
    {
        _status.Text = "正在读取已安装游戏…";
        _list.Children.Clear();

        List<GameEntry> games;
        try
        {
            games = await Task.Run(() => LibraryService.LoadAll()
                .Where(g => g.Installed && g.StateFlags == 4)   // 4 = 完全安装
                .OrderByDescending(g => g.AddedAt)
                .Take(20)
                .ToList());
        }
        catch (Exception ex)
        {
            _status.Text = "读取失败：" + ex.Message;
            return;
        }

        if (games.Count == 0)
        {
            _status.Text = "没有已完成的安装记录。";
            return;
        }

        foreach (var g in games) _list.Children.Add(BuildRow(g));
        _status.Text = $"最近安装的 {games.Count} 个（共 {games.Count} 条记录）";
    }

    private Border BuildRow(GameEntry g)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(10),
            Margin = new Thickness(0, 8, 0, 0)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel();
        info.Children.Add(new TextBlock
        {
            Text = g.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        info.Children.Add(new TextBlock
        {
            Text = g.SizeOnDisk > 0 ? Format.Bytes(g.SizeOnDisk) : "已安装",
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        grid.Children.Add(info);

        var launch = new Button
        {
            Content = "启动",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(8, 0, 0, 0)
        };
        launch.Click += (_, _) =>
        {
            try { SteamContext.LaunchGame(g.AppId); }
            catch (Exception ex) { Toast.Show("启动失败：" + ex.Message, "error"); }
        };
        Grid.SetColumn(launch, 1);
        grid.Children.Add(launch);

        row.Child = grid;
        return row;
    }
}
