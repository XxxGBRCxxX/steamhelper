using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// Ctrl+K 命令面板：输页面名直接跳转，输游戏名直接打开商店页。
/// 不依赖任何第三方库，纯 WPF 实现。
/// </summary>
public static class CommandPalette
{
    private static readonly (string Key, string Label, string[] Aliases)[] Pages =
    {
        ("download", "下载", new[] { "下载", "download", "下载页" }),
        ("deals",    "购买", new[] { "购买", "折扣", "商店", "buy", "deals" }),
        ("library",  "库",   new[] { "库", "游戏库", "library", "库页" }),
        ("stats",    "统计", new[] { "统计", "stats", "成就", "时长" }),
        ("mine",     "我的", new[] { "我的", "账号", "mine", "余额", "点数" }),
        ("repair",   "修复", new[] { "修复", "repair", "注册表", "hosts" }),
        ("logs",     "日志", new[] { "日志", "logs", "崩溃", "自检" }),
        ("settings", "设置", new[] { "设置", "settings", "缓存", "外观" }),
        ("about",    "关于", new[] { "关于", "about", "版本", "更新日志" }),
    };

    public static void Show(Window? owner, Action<string> goPage)
    {
        var win = new Window
        {
            Title = "快速跳转",
            Width = 620,
            Height = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };

        var root = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16)
        };

        var stack = new StackPanel();

        var box = new TextBox
        {
            Height = 38,
            FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x23, 0x2D)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 10, 0),
            CaretBrush = Brushes.White
        };
        stack.Children.Add(box);

        var hint = new TextBlock
        {
            Text = "输入页面名（库 / 设置 / 日志…）或游戏名；↑↓ 选择，Enter 打开，Esc 关闭",
            FontSize = 11,
            Margin = new Thickness(2, 8, 0, 6),
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA6))
        };
        stack.Children.Add(hint);

        var list = new ListBox
        {
            Height = 320,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White
        };
        stack.Children.Add(list);

        root.Child = stack;
        win.Content = root;

        var games = new List<GameEntry>();
        try { games = LibraryService.LoadAll(); } catch { }

        var results = new List<(string Title, string Sub, Action Run)>();

        void Rebuild(string q)
        {
            results.Clear();
            q = q.Trim();

            foreach (var (key, label, aliases) in Pages)
            {
                if (q.Length == 0 || aliases.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)) || label.Contains(q))
                    results.Add(("打开「" + label + "」", "页面", () => goPage(key)));
            }

            if (q.Length > 0)
            {
                foreach (var g in games.Where(g => g.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(12))
                    results.Add((g.Name, "游戏 · 打开商店页", () => Shell.Open($"https://store.steampowered.com/app/{g.AppId}/")));
            }
            else
            {
                foreach (var g in games.OrderByDescending(g => g.LastPlayedUnix).Take(6))
                    results.Add((g.Name, "最近玩过 · 打开商店页", () => Shell.Open($"https://store.steampowered.com/app/{g.AppId}/")));
            }

            list.Items.Clear();
            foreach (var r in results)
            {
                var item = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
                item.Children.Add(new TextBlock { Text = r.Title, FontSize = 13, Foreground = Brushes.White });
                item.Children.Add(new TextBlock
                {
                    Text = r.Sub,
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA6))
                });
                list.Items.Add(item);
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void RunSelected()
        {
            var i = list.SelectedIndex;
            if (i < 0 || i >= results.Count) return;
            var action = results[i].Run;
            win.Close();
            try { action(); } catch (Exception ex) { Toast.Show("跳转失败：" + ex.Message, "error", 5000); }
        }

        box.TextChanged += (_, _) => Rebuild(box.Text);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { RunSelected(); e.Handled = true; }
        };
        list.MouseDoubleClick += (_, _) => RunSelected();
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) win.Close();
            else if (e.Key == Key.Down) { if (list.SelectedIndex < list.Items.Count - 1) list.SelectedIndex++; e.Handled = true; }
            else if (e.Key == Key.Up) { if (list.SelectedIndex > 0) list.SelectedIndex--; e.Handled = true; }
        };

        Rebuild("");
        win.ShowDialog();
    }
}
