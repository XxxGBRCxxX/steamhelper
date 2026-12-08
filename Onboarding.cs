using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 首次使用引导（4 步）：主题 → API Key → 登录抓 Cookie → 功能导览。
/// 也可以从「关于 → 重新查看新手引导」再打开一次（force: true）。
/// </summary>
public static class Onboarding
{
    public static void ShowIfFirstRun(Window owner)
    {
        if (App.Settings.Data.Onboarded) return;
        Show(owner, force: false);
    }

    public static void Show(Window owner, bool force)
    {
        if (!force && App.Settings.Data.Onboarded) return;

        var win = new Window
        {
            Title = "SteamHelper · 新手引导",
            Width = 620,
            Height = 620,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)Application.Current.Resources["PanelBg"],
            ShowInTaskbar = false
        };

        var root = new StackPanel { Margin = new Thickness(26) };

        // 顶部：标题 + 步数标识
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new StackPanel();
        title.Children.Add(new TextBlock
        {
            Text = "欢迎使用 SteamHelper",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        title.Children.Add(new TextBlock
        {
            Text = "四步准备。除了第 2、3 步是可选的「数据来源」，其余都可以之后在设置里改。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        head.Children.Add(title);

        var stepBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["AccentSoft"],
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = "1 / 4",
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"]
            }
        };
        Grid.SetColumn(stepBadge, 1);
        head.Children.Add(stepBadge);
        root.Children.Add(head);

        root.Children.Add(new Separator
        {
            Margin = new Thickness(0, 14, 0, 14),
            Background = (Brush)Application.Current.Resources["BorderSoft"]
        });

        // ① 主题
        root.Children.Add(Step("① 选择主题"));
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 18) };
        var light = new Button { Content = "日间（浅色）", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0) };
        var dark = new Button { Content = "夜间（深色）", Style = (Style)Application.Current.Resources["GhostButton"] };
        light.Click += (_, _) => { App.Settings.Data.ThemeMode = "Light"; ThemeManager.Apply(App.Settings.Data); App.Settings.Save(); Toast.Show("已切换为日间模式", "ok"); };
        dark.Click += (_, _) => { App.Settings.Data.ThemeMode = "Dark"; ThemeManager.Apply(App.Settings.Data); App.Settings.Save(); Toast.Show("已切换为夜间模式", "ok"); };
        themeRow.Children.Add(light);
        themeRow.Children.Add(dark);
        root.Children.Add(themeRow);

        // ② 一次性配置（登录 + API Key）
        root.Children.Add(Step("② 一次性配置：登录 + API Key"));
        root.Children.Add(Hint("下面这个向导会把两件事一起做完：内置浏览器登录 Steam（自动抓 Cookie），再打开 API Key 页面，" +
                               "填任意域名（localhost 就行）→ 注册 → 程序自动读出 32 位 Key 并保存。全程不用手抄。"));
        var wizard = new Button
        {
            Content = "打开配置向导",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 6)
        };
        var wizardHint = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        };
        void RefreshHint()
        {
            var hasCookie = !string.IsNullOrWhiteSpace(App.Settings.Data.Cookie);
            var hasKey = !string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey);
            wizardHint.Text = (hasCookie ? "✅ Cookie 已就绪　" : "○ Cookie 未配置　") + (hasKey ? "✅ API Key 已就绪" : "○ API Key 未配置");
            wizardHint.Foreground = (Brush)Application.Current.Resources[hasCookie && hasKey ? "AccentBrush" : "TextSecondary"];
        }
        wizard.Click += (_, _) =>
        {
            try
            {
                new SetupWizardWindow { Owner = win }.ShowDialog();
                RefreshHint();
            }
            catch (Exception ex) { Toast.Show("打开向导失败：" + ex.Message, "error", 5000); }
        };
        RefreshHint();
        root.Children.Add(wizard);
        root.Children.Add(wizardHint);

        // ③ 功能导览
        root.Children.Add(Step("③ 值得先试的功能"));
        var tour = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Tour(string name, string desc)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            row.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = (Brush)Application.Current.Resources["AccentBrush"],
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 8, 0)
            });
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"]
            });
            text.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 470,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"]
            });
            row.Children.Add(text);
            tour.Children.Add(row);
        }

        Tour("分类与收藏：拖拽合并 / 自动整理", "把收藏夹互相拖动即可合并，游戏拖进夹子就是加入；自动整理能按分类、标签、时长一次生成，先看预览再应用。");
        Tour("库：随机一个 + 导出列表", "在工具栏点「随机一个」，只在当前筛选结果里挑（默认优先没玩过的），一键启动。");
        Tour("购买：隐藏已拥有 + 按标签筛", "默认隐藏库里已有的游戏；可用社区标签精确检索全站折扣，并可记录愿望单史低。");
        Tour("修复：本地健康检查 + 存档备份", "查库文件夹是否还在、磁盘够不够、有没有云存档没同步；一键把存档打包，出问题可回滚。");
        Tour("Ctrl+K 快速跳转", "任何时候按 Ctrl+K：输页面名直接切页，输游戏名直接开商店页。");
        root.Children.Add(tour);

        // 底部
        var foot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var skip = new Button { Content = "跳过", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0) };
        var done = new Button { Content = "开始使用", Style = (Style)Application.Current.Resources["PrimaryButton"], MinWidth = 110 };
        skip.Click += (_, _) => Close(win);
        done.Click += (_, _) => Close(win);
        foot.Children.Add(skip);
        foot.Children.Add(done);
        root.Children.Add(foot);

        win.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        win.ShowDialog();
    }

    private static void Close(Window win)
    {
        App.Settings.Data.Onboarded = true;
        App.Settings.Save();
        win.Close();
    }

    private static TextBlock Step(string text) => new()
    {
        Text = text,
        FontSize = 14.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)Application.Current.Resources["TextPrimary"]
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0),
        Foreground = (Brush)Application.Current.Resources["TextSecondary"]
    };
}
