using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>存储空间：按磁盘分组，顶部选盘 + 占用条 + 项目列表（封面/占用/最后运行），可勾选卸载。</summary>
public static class StorageManager
{
    private sealed class DiskGroup
    {
        public string Root = "";
        public List<GameEntry> Games = new();
        public Dictionary<long, long> Sizes = new();
        public long GameTotal;
        public long Free;
        public long Total;
    }

    private static readonly List<CheckBox> _checks = new();

    /// <summary>库页内嵌用：返回一块可直接塞进页面的内容（含标题栏与关闭回调）。</summary>
    public static FrameworkElement CreateContent(Action? onClose)
    {
        var root = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock
        {
            Text = "存储空间",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        if (onClose != null)
        {
            var back = new Button
            {
                Content = "返回库",
                Style = (Style)Application.Current.Resources["GhostButton"],
                Margin = new Thickness(16, 0, 0, 0)
            };
            back.Click += (_, _) => onClose();
            head.Children.Add(back);
        }
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var status = new TextBlock
        {
            Text = "正在统计…",
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        _ = LoadAsync(System.Windows.Threading.Dispatcher.CurrentDispatcher, body, status);
        return root;
    }

    public static void Show(Window? owner)
    {
        var win = new Window
        {
            Title = "存储空间",
            Width = 860,
            Height = 700,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)Application.Current.Resources["PanelBg"],
            ShowInTaskbar = false
        };

        var root = new DockPanel { Margin = new Thickness(18) };

        var title = new TextBlock
        {
            Text = "存储空间",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 12),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var status = new TextBlock
        {
            Text = "正在统计…",
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        win.Content = root;
        win.Show();

        _ = LoadAsync(win.Dispatcher, body, status);
    }

    private static async Task LoadAsync(System.Windows.Threading.Dispatcher disp, StackPanel body, TextBlock status)
    {
        List<GameEntry> games;
        try
        {
            games = await Task.Run(() => LibraryService.LoadAll().Where(g => g.Installed).ToList());
        }
        catch (Exception ex)
        {
            status.Text = "读取库失败：" + ex.Message;
            return;
        }

        var sizes = new Dictionary<long, long>();
        for (var i = 0; i < games.Count; i++)
        {
            var g = games[i];
            var idx = i;
            disp.BeginInvoke(() => status.Text = $"正在统计 {idx + 1}/{games.Count}：{g.Name}…");
            sizes[g.AppId] = await Task.Run(() => DirectorySize(g.Path));
        }

        var groups = new List<DiskGroup>();
        foreach (var grp in games.GroupBy(g => string.IsNullOrEmpty(g.LibraryRoot)
                     ? "未知"
                     : (Path.GetPathRoot(g.LibraryRoot) ?? "未知")))
        {
            var dg = new DiskGroup
            {
                Root = grp.Key,
                Games = grp.OrderByDescending(g => sizes.TryGetValue(g.AppId, out var s) ? s : 0).ToList(),
                Sizes = sizes,
                GameTotal = grp.Sum(g => sizes.TryGetValue(g.AppId, out var s) ? s : 0)
            };
            try
            {
                var di = new DriveInfo(dg.Root);
                if (di.IsReady) { dg.Free = di.TotalFreeSpace; dg.Total = di.TotalSize; }
            }
            catch { }
            groups.Add(dg);
        }

        groups = groups.OrderByDescending(g => g.GameTotal).ToList();

        disp.Invoke(() =>
        {
            body.Children.Clear();

            var picker = new ComboBox
            {
                Width = 320,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 12)
            };
            foreach (var g in groups) picker.Items.Add($"{g.Root}　共 {Format.Bytes(g.Total)}，可用 {Format.Bytes(g.Free)}");
            if (picker.Items.Count == 0) picker.Items.Add("没有已安装的游戏");
            picker.SelectedIndex = 0;
            body.Children.Add(picker);

            var content = new StackPanel();
            body.Children.Add(content);

            void Render(DiskGroup? dg)
            {
                content.Children.Clear();
                _checks.Clear();
                if (dg == null) return;

                content.Children.Add(BuildBar(dg));
                content.Children.Add(new TextBlock
                {
                    Text = $"项目 {dg.Games.Count}　按占用空间大小",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 16, 0, 8),
                    Foreground = (Brush)Application.Current.Resources["TextPrimary"]
                });

                foreach (var g in dg.Games)
                    content.Children.Add(BuildRow(g, dg.Sizes.TryGetValue(g.AppId, out var s) ? s : 0));

                var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
                var uninstall = new Button
                {
                    Content = "卸载选中的游戏",
                    Style = (Style)Application.Current.Resources["GhostButton"]
                };
                uninstall.Click += (_, _) =>
                {
                    var picked = _checks.Where(c => c.IsChecked == true && c.Tag is GameEntry).Select(c => (GameEntry)c.Tag!).ToList();
                    if (picked.Count == 0) { Toast.Show("先勾选要卸载的游戏", "warn"); return; }

                    var ok = MessageBox.Show(
                        $"将在 Steam 里卸载 {picked.Count} 个游戏：\n\n{string.Join("\n", picked.Take(8).Select(p => "· " + p.Name))}" +
                        (picked.Count > 8 ? "\n…" : "") + "\n\n由 Steam 自己删文件，本程序不直接删除。",
                        "卸载", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                    if (ok != MessageBoxResult.OK) return;

                    foreach (var p in picked) Shell.Open($"steam://uninstall/{p.AppId}");
                };
                foot.Children.Add(uninstall);
                content.Children.Add(foot);
            }

            picker.SelectionChanged += (_, _) =>
                Render(picker.SelectedIndex >= 0 && picker.SelectedIndex < groups.Count ? groups[picker.SelectedIndex] : null);

            Render(groups.FirstOrDefault());
            status.Text = $"{groups.Count} 个分区 · {games.Count} 个已安装游戏";
        });
    }

    /// <summary>分区占用条：游戏 / 其它 / 可用。</summary>
    private static Border BuildBar(DiskGroup dg)
    {
        var panel = new StackPanel();

        var bar = new Grid { Height = 14, Margin = new Thickness(0, 0, 0, 8) };
        var used = Math.Max(0, dg.Total - dg.Free);
        var other = Math.Max(0, used - dg.GameTotal);
        var total = Math.Max(1, dg.Total);

        void AddSegment(double value, Brush brush, int index)
        {
            var width = new ColumnDefinition { Width = new GridLength(value / total, GridUnitType.Star) };
            bar.ColumnDefinitions.Add(width);
            var b = new Border { Background = brush, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2, 0) };
            Grid.SetColumn(b, index);
            bar.Children.Add(b);
        }

        AddSegment(dg.GameTotal, new SolidColorBrush(Color.FromRgb(0x3F, 0x7D, 0xF6)), 0);
        AddSegment(other, new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20)), 1);
        AddSegment(dg.Free, new SolidColorBrush(Color.FromRgb(0x5A, 0x5F, 0x6A)), 2);
        panel.Children.Add(bar);

        var legend = new WrapPanel();
        void AddItem(string text, Brush brush)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
            item.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = brush,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            item.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"]
            });
            legend.Children.Add(item);
        }

        AddItem($"游戏 {Format.Bytes(dg.GameTotal)}", new SolidColorBrush(Color.FromRgb(0x3F, 0x7D, 0xF6)));
        AddItem($"其它 {Format.Bytes(other)}", new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20)));
        AddItem($"可用 {Format.Bytes(dg.Free)}", new SolidColorBrush(Color.FromRgb(0x5A, 0x5F, 0x6A)));
        panel.Children.Add(legend);

        panel.Children.Add(new TextBlock
        {
            Text = dg.Root,
            FontSize = 11,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(12),
            Child = panel
        };
    }

    private static Border BuildRow(GameEntry g, long size)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cover = new Image { Height = 44, Stretch = Stretch.UniformToFill };
        try { cover.Source = CoverLoader.Load(g.AppId); } catch { }
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Background = (Brush)Application.Current.Resources["AppBg"],
            Child = cover
        });

        var info = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = g.Name,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        info.Children.Add(new TextBlock
        {
            Text = g.LastPlayedUnix > 0
                ? "最后运行 " + DateTimeOffset.FromUnixTimeSeconds(g.LastPlayedUnix).LocalDateTime.ToString("yyyy年M月d日")
                : "还没有运行记录",
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var sizeText = new TextBlock
        {
            Text = Format.Bytes(size),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        Grid.SetColumn(sizeText, 2);
        grid.Children.Add(sizeText);

        var un = new Button
        {
            Content = "卸载",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        un.Click += (_, _) =>
        {
            var ok = MessageBox.Show(
                $"要在 Steam 里卸载「{g.Name}」吗？\n\n会调起 Steam 的卸载流程（steam://uninstall/{g.AppId}），由 Steam 自己删文件。",
                "卸载游戏", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (ok == MessageBoxResult.OK) Shell.Open($"steam://uninstall/{g.AppId}");
        };
        Grid.SetColumn(un, 3);
        grid.Children.Add(un);

        var check = new CheckBox
        {
            Tag = g,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _checks.Add(check);
        Grid.SetColumn(check, 4);
        grid.Children.Add(check);

        row.Child = grid;

        // 双击打开目录
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                try { SteamContext.OpenFolder(g.Path); } catch { }
            }
        };

        return row;
    }

    private static long DirectorySize(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return 0;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }
}
