using System.Net.Sockets;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SteamHelper;

public partial class MainWindow : Window
{
    private DealsPage? _deals;
    private DownloadsPage? _downloads;
    private NetGuardPage? _netGuard;
    private LibraryPage? _library;
    private InventoryPage? _inventory;
    private IdlePage? _idle;
    private PerfPage? _perf;
    private WindowToolsPage? _windows;
    private StatsPage? _stats;
    private MinePage? _mine;
    private RepairPage? _repair;
    private BoostPage? _boost;
    private LogsPage? _logs;
    private SettingsPage? _settings;
    private AboutPage? _about;
    private UserControl? _currentPage;
    private NotificationsPage? _notifications;
    private readonly DispatcherTimer _statusTimer;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        // 启动后补数据：缺标签 / 分类 / 成就就后台慢慢抓，进度用 Toast 报一声
        _ = Task.Run(async () =>
{

        // Steam 报「注册表路径当前不可写」时（受限令牌写不进 HKCU/HKLM 的 Valve 键），开机顺手修一次
        _ = Task.Run(() =>
        {
            try
            {
                if (RegistryFix.IsWritable() && RegistryFix.RestrictedCanWrite()) return;
                var rc = RegistryFix.Apply();
                try { if (!App.IsShuttingDown) Dispatcher.BeginInvoke(() => { try { Toast.Show(rc == 0
                    ? "已修复 Steam 注册表写入权限：重启 Steam 后不会再弹「注册表路径当前不可写」"
                    : "Steam 注册表权限修复没完全成功（需要以管理员运行），可在「修复」页重试",
                    rc == 0 ? "ok" : "warn", 8000); } catch { } }); } catch { }
            }
            catch { /* 非管理员时直接跳过 */ }
        });
});

        StateChanged += (_, _) =>
        {
            MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            RootBorder.CornerRadius = WindowState == WindowState.Maximized ? new CornerRadius(0) : new CornerRadius(14);
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();

        Notifications.Changed += UpdateBell;
    }

    private void UpdateBell()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateBell);
            return;
        }
        var n = Notifications.UnreadCount;
        BellBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BellBadgeText.Text = n > 9 ? "9+" : n.ToString();
    }

    private FeedbackPage? _feedback;

    /// <summary>打开反馈页（右上角按钮与设置页都走这里）。</summary>
    public void GoFeedback()
    {
        NavDeals.IsChecked = false;
        NavDownload.IsChecked = false;
        NavNetGuard.IsChecked = false;
        NavLibrary.IsChecked = false;
        NavStats.IsChecked = false;
        NavMine.IsChecked = false;
        NavRepair.IsChecked = false;
        NavBoost.IsChecked = false;
        NavLogs.IsChecked = false;
        NavSettings.IsChecked = false;
        NavAbout.IsChecked = false;

        _feedback ??= new FeedbackPage();
        SetPage(_feedback);
    }

    private void Feedback_Click(object sender, RoutedEventArgs e) => GoFeedback();

    /// <summary>命令面板用：按 key 跳到对应页面。</summary>
    public void GoPageByKey(string key)
    {
        switch (key)
        {
            case "download": NavDownload.IsChecked = true; break;
            case "netguard": NavNetGuard.IsChecked = true; break;
            case "deals": NavDeals.IsChecked = true; break;
            case "library": NavLibrary.IsChecked = true; break;
            case "inventory": NavInventory.IsChecked = true; break;
            case "stats": NavStats.IsChecked = true; break;
            case "mine": NavMine.IsChecked = true; break;
            case "repair": NavRepair.IsChecked = true; break;
            case "boost": NavBoost.IsChecked = true; break;
            case "logs": NavLogs.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
            case "about": NavAbout.IsChecked = true; break;
            default: return;
        }
    }

    private void Bell_Click(object sender, RoutedEventArgs e)
    {
        NavDeals.IsChecked = false;
        NavDownload.IsChecked = false;
        NavNetGuard.IsChecked = false;
        NavLibrary.IsChecked = false;
        NavStats.IsChecked = false;
        NavMine.IsChecked = false;
        NavRepair.IsChecked = false;
        NavBoost.IsChecked = false;
        NavLogs.IsChecked = false;
        NavSettings.IsChecked = false;
        NavAbout.IsChecked = false;

        _notifications ??= new NotificationsPage();
        SetPage(_notifications);
        _notifications.Refresh();
        Notifications.MarkAllRead();
        UpdateBell();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var wa = SystemParameters.WorkArea;
        if (Left + ActualWidth < wa.Left + 120 || Left > wa.Right - 200 ||
            Top + ActualHeight < wa.Top + 80 || Top > wa.Bottom - 120)
        {
            Left = wa.Left + Math.Max(0, (wa.Width - ActualWidth) / 2);
            Top = wa.Top + Math.Max(0, (wa.Height - ActualHeight) / 2);
        }

        Toast.Attach(ToastPanel);
        CookieSync.Finished += OnCookieSynced;

        // 网络守护（9.7.2）：默认开，探测周期读设置。关掉时只探测一次，页面仍能显示状态。
        if (App.Settings.Data.NetGuardEnabled) NetGuard.Start();
        else _ = NetGuard.CheckNowAsync();

        // 已保存过 Cookie 的，启动后自动同步一次页面数据
        if (Session.HasCookie && App.Settings.Data.StartupSync)
        {
            _ = SyncCookieOnStartupAsync();
        }
        ApplyWindowLook();
        SteamContext.Reload();

        // 首次引导与「加入群聊」：不能在这里再挂 Loaded —— WPF 派发 Loaded 时对处理器列表取快照，
        // 本次新加的处理器不会执行，于是这两张弹窗永远不会出现（引导第③步宣传的 Ctrl+K 也一起失效）。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Onboarding.ShowIfFirstRun(this); } catch (Exception ex) { App.LogError(ex, "Onboarding"); }
            try { GroupInvite.ShowIfFirstRun(this); } catch (Exception ex) { App.LogError(ex, "GroupInvite"); }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try
        {
            var v = typeof(App).Assembly.GetName().Version;
            if (v != null) VersionBadge.Text = "v" + v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
        }
        catch { }

        RefreshStatus();
        ShowPage(NavDownload);
        _ = MeasureLatencyAsync();

        // 全局热键（Ctrl+Alt+S / R / C）：设置页承诺过，但过去全工程没有任何 Attach 调用。
        try { HotKeys.Attach(this); } catch (Exception ex) { App.LogError(ex, "HotKeys.Attach"); }

        // Ctrl+K 命令面板：新手引导第③步宣传过，过去 Show() 也没有调用点。
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        // 开机自动应用加速：只在 Hosts 已被别的程序冲掉、且上次有成功记录时重写一次
        if (App.Settings.Data.AutoBoost && !HostsService.HasBlock() && App.Settings.Data.BoostLines.Count > 0)
        {
            _ = Task.Run(() =>
            {
                var code = HostsService.RunElevated("apply", App.Settings.Data.BoostLines);
                Dispatcher.BeginInvoke(() =>
                    Toast.Show(code == 0 ? "已按上次记录自动应用加速" : "自动加速失败（UAC 被取消）",
                        code == 0 ? "ok" : "warn"));
            });
        }

        var pageArg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (pageArg != null)
        {
            switch (pageArg["--page=".Length..].ToLowerInvariant())
            {
                case "library": NavLibrary.IsChecked = true; break;
                case "inventory": NavInventory.IsChecked = true; break;
                case "idle": NavIdle.IsChecked = true; break;
                case "perf": NavPerf.IsChecked = true; break;
                case "windows": NavWindows.IsChecked = true; break;
                case "mine": NavMine.IsChecked = true; break;
                case "stats": NavStats.IsChecked = true; break;
                case "deals": NavDeals.IsChecked = true; break;
                case "repair": NavRepair.IsChecked = true; break;
                case "boost": NavBoost.IsChecked = true; break;
                case "logs": NavLogs.IsChecked = true; break;
                case "settings": NavSettings.IsChecked = true; break;
                case "about": NavAbout.IsChecked = true; break;
                case "notifications": Bell_Click(this, new RoutedEventArgs()); break;
            }
        }

        var dialogArg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--dialog=", StringComparison.OrdinalIgnoreCase));
        if (dialogArg != null)
        {
            var kind = dialogArg["--dialog=".Length..].ToLowerInvariant();
            Dispatcher.BeginInvoke(() =>
            {
                Window? w = kind switch
                {
                    "settings" => new SettingsWindow(),
                    "collections" => new CollectionsWindow(LibraryService.LoadAll()),
                    "cookie" => new CookieWindow(),
                    "activate" => new ActivationWindow(),
                    _ => null
                };
                if (w != null) { w.Owner = this; w.ShowDialog(); }
            });
        }
    }

    /// <summary>字体 / 背景图 / 托盘外观。</summary>
    public void ApplyWindowLook()
    {
        var s = App.Settings.Data;

        try
        {
            FontFamily = string.IsNullOrWhiteSpace(s.UiFont)
                ? new FontFamily("Microsoft YaHei UI, Segoe UI")
                : new FontFamily(s.UiFont);
        }
        catch
        {
            // 字体名不合法就用默认
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(s.BackgroundImage) && File.Exists(s.BackgroundImage))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(s.BackgroundImage);
                bmp.DecodePixelWidth = 1600;
                bmp.EndInit();
                bmp.Freeze();
                BgImage.Source = bmp;
                BgImage.Visibility = Visibility.Visible;
            }
            else
            {
                BgImage.Source = null;
                BgImage.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            BgImage.Visibility = Visibility.Collapsed;
        }

        Tray.Init(this);

        // 启动时把上次保存的窗口背景特效重新应用一遍。
        // 过去只有「设置页改下拉框」会调用 Apply，重启后特效就没了（用户会以为设置没保存）。
        try { WindowEffects.Apply(this); } catch (Exception ex) { App.LogError(ex, "WindowEffects.Apply"); }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => OnDrag(sender, e);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 状态栏定时器要先停：退出过程中它还会去刷延迟/进程状态，碰到已释放的控件只会增加异常
        try { _statusTimer.Stop(); } catch { }

        // 走统一出口时（App.ExitApp 已经清理过），这里只放行，不能再拦
        if (App.ForceExit)
        {
            base.OnClosing(e);
            return;
        }

        // 第一次关闭时问一次：最小化到托盘 / 直接退出
        if (App.Settings.Data.AskCloseOnce)
        {
            var (toTray, remember) = AskCloseChoice();
            if (remember)
            {
                App.Settings.Data.AskCloseOnce = false;
                App.Settings.Data.MinimizeToTray = toTray;
                App.Settings.Save();
            }

            if (toTray)
            {
                e.Cancel = true;
                Hide();
                Tray.Notify("SteamHelper 仍在运行", "已最小化到托盘，双击图标可重新打开。");
                return;
            }
        }
        else if (App.Settings.Data.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            Tray.Notify("SteamHelper 仍在运行", "已最小化到托盘，双击图标可重新打开。");
            return;
        }

        // 真退出：取消这次关闭，交给统一出口做完整清理（托盘 / 热键 / 无界面浏览器 / 使用时长 / hosts），
        // 清理完由它调用 Shutdown，窗口会再走一次 OnClosing 并被上面的 ForceExit 分支放行。
        // 这样「点 × 退出」与「卸载 / 清数据 / 以管理员重启」走的是同一条路，不会漏清理。
        e.Cancel = true;
        App.ExitApp();
    }

    /// <summary>「关闭时怎么办」的询问框。返回（是否到托盘, 是否记住）。</summary>
    /// <summary>「关闭时怎么办」的询问框：无系统标题栏、深色圆角、单选框。</summary>
    private (bool toTray, bool remember) AskCloseChoice()
    {
        var win = new Window
        {
            Title = "关闭 SteamHelper",
            Width = 430,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = (Brush)FindResource("PanelBg"),
            BorderBrush = (Brush)FindResource("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20)
        };
        card.MouseLeftButtonDown += (_, _) => { try { win.DragMove(); } catch { } };

        var root = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = "关闭 SteamHelper",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("TextPrimary")
        });
        var close = new Button
        {
            Content = "✕",
            Style = (Style)FindResource("GhostButton"),
            Width = 30,
            Height = 26,
            Padding = new Thickness(0)
        };
        close.Click += (_, _) => win.Close();
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = "要退出，还是留在托盘里继续跑？",
            FontSize = 12.5,
            Margin = new Thickness(0, 10, 0, 12),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextSecondary")
        });

        var trayOption = new RadioButton
        {
            Content = "隐藏到托盘（后台功能继续工作，双击图标可再打开）",
            GroupName = "closechoice",
            IsChecked = true,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 8),
            Foreground = (Brush)FindResource("TextPrimary")
        };
        var exitOption = new RadioButton
        {
            Content = "直接退出（下载加速、挂时长都会停）",
            GroupName = "closechoice",
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextPrimary")
        };
        root.Children.Add(trayOption);
        root.Children.Add(exitOption);

        var remember = new CheckBox
        {
            Content = "记住我的选择，以后不再询问",
            IsChecked = true,
            FontSize = 11.5,
            Margin = new Thickness(0, 14, 0, 16),
            Foreground = (Brush)FindResource("TextSecondary")
        };
        root.Children.Add(remember);

        var ok = new Button
        {
            Content = "确定",
            Style = (Style)FindResource("PrimaryButton"),
            MinWidth = 96,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ok.Click += (_, _) => win.Close();
        root.Children.Add(ok);

        card.Child = root;
        win.Content = card;

        win.ShowDialog();
        return (trayOption.IsChecked == true, remember.IsChecked == true);
    }


    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMax();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed && WindowState != WindowState.Maximized)
        {
            try { DragMove(); } catch { /* 拖动被打断无所谓 */ }
        }
    }

    /// <summary>Ctrl+K：打开命令面板（输页面名切页、输游戏名开商店页）。</summary>
    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        try { CommandPalette.Show(this, GoPageByKey); }
        catch (Exception ex) { App.LogError(ex, "CommandPalette"); }
    }

    /// <summary>启动后自动同步一次页面数据（延迟 800ms 等主窗显示完，失败只记日志）。</summary>
    private static async Task SyncCookieOnStartupAsync()
    {
        try
        {
            await Task.Delay(800);
            await CookieSync.RunAsync();
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CookieSync.Startup");
        }
    }

    private void RefreshStatus()
    {
        var running = SteamContext.IsRunning;
        SteamDot.Fill = running ? new SolidColorBrush(Color.FromRgb(0x59, 0xC4, 0x6A))
                                : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96));
        SteamStateText.Text = running ? "Steam 运行中" : "Steam 未运行";
        // 管理员状态：写 Steam 目录/注册表需要它，看不到这个标记就说明当前不是管理员
        if (App.IsAdmin)
            AccountText.ToolTip = "管理员权限：可写入 Steam 目录与注册表";
        else
            AccountText.ToolTip = "普通权限：保存收藏夹可能提示 Access denied";

        AccountText.Text = string.IsNullOrEmpty(SteamContext.PersonaName)
            ? "未找到登录账号"
            : $"{SteamContext.PersonaName}";
    }

    private async Task MeasureLatencyAsync()
    {
        while (true)
        {
            var (ms, label, host) = await NetworkLatency.MeasureAsync();
            if (ms >= 0)
            {
                LatencyText.Text = $"{label} {ms} ms";
                LatencyText.ToolTip = host;
                LatencyText.Foreground = ms < 80
                    ? new SolidColorBrush(Color.FromRgb(0x59, 0xC4, 0x6A))
                    : ms < 200 ? new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20))
                    : new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B));
            }
            else
            {
                LatencyText.Text = "延迟 —";
                LatencyText.ToolTip = "所有探测目标都连不上";
                LatencyText.Foreground = (Brush)FindResource("TextSecondary");
            }

            await Task.Delay(TimeSpan.FromSeconds(12));
        }
    }

    public void OpenSettingsPage() => NavSettings.IsChecked = true;

    public void GoDownloads() => NavDownload.IsChecked = true;

    /// <summary>托盘菜单用：按名字跳页。</summary>
    public void OpenPageByName(string page)
    {
        switch (page)
        {
            case "download": NavDownload.IsChecked = true; break;
            case "netguard": NavNetGuard.IsChecked = true; break;
            case "deals": NavDeals.IsChecked = true; break;
            case "library": NavLibrary.IsChecked = true; break;
            case "inventory": NavInventory.IsChecked = true; break;
            case "stats": NavStats.IsChecked = true; break;
            case "mine": NavMine.IsChecked = true; break;
            case "repair": NavRepair.IsChecked = true; break;
            case "boost": NavBoost.IsChecked = true; break;
            case "logs": NavLogs.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
            case "about": NavAbout.IsChecked = true; break;
        }
    }

    /// <summary>以管理员身份重启自己（会弹 UAC）。</summary>
    public void RestartAsAdmin()
    {
        if (Elevator.Start("--elevated"))
        {
            Toast.Show("已在申请管理员权限，确认 UAC 后会重新打开一个窗口。", "info", 5000);
            // 重启前也要走完整清理（否则旧实例的托盘/热键/WebView2 会拖住文件，新实例起不来）
            Dispatcher.BeginInvoke(() => App.ExitApp());
        }
        else
        {
            Toast.Show("提权被取消，或系统策略不允许。", "warn");
        }
    }

    /// <summary>把所有已经创建过的页面都刷新一遍（登录后同步全部页面数据）。</summary>
    private void RefreshAllPages()
    {
        foreach (var page in new object?[] { _deals, _library, _stats, _mine, _downloads, _netGuard, _inventory, _idle, _perf })
        {
            try { (page as IRefreshable)?.Refresh(); }
            catch { }
        }
    }
    private void OnCookieSynced(string summary)
    {
        Dispatcher.BeginInvoke(() =>
        {
            Toast.Show(summary, "ok", 7000);
            RefreshAllPages();
            (_currentPage as IRefreshable)?.Refresh();
        });
    }
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ShowPage(sender);
    }

    private void ShowPage(object nav)
    {
        UserControl page = nav == NavDeals ? (_deals ??= new DealsPage())
            : nav == NavLibrary ? (_library ??= new LibraryPage())
            : nav == NavInventory ? (_inventory ??= new InventoryPage())
            : nav == NavIdle ? (_idle ??= new IdlePage())
            : nav == NavPerf ? (_perf ??= new PerfPage())
            : nav == NavWindows ? (_windows ??= new WindowToolsPage())
            : nav == NavStats ? (_stats ??= new StatsPage())
            : nav == NavMine ? (_mine ??= new MinePage())
            : nav == NavRepair ? (_repair ??= new RepairPage())
            : nav == NavBoost ? (_boost ??= new BoostPage())
            : nav == NavLogs ? (_logs ??= new LogsPage())
            : nav == NavSettings ? (_settings ??= new SettingsPage())
            : nav == NavAbout ? (_about ??= new AboutPage())
            : nav == NavNetGuard ? (_netGuard ??= new NetGuardPage())
            : (_downloads ??= new DownloadsPage());

        SetPage(page);
        (page as IRefreshable)?.Refresh();
    }

    private void SetPage(UserControl page)
    {
        _currentPage = page;
        PageHost.Content = page;
        page.Opacity = 0;
        var transform = new TranslateTransform(0, 10);
        page.RenderTransform = transform;

        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings.Data;
        var dark = ThemeManager.IsDarkNow;
        s.ThemeMode = dark ? "Light" : "Dark";
        App.Settings.Save();
        ThemeManager.Apply(s);
        UpdateThemeGlyph();
    }

    private void UpdateThemeGlyph()
    {
        var dark = ThemeManager.IsDarkNow;
        ThemeGlyph.Text = dark ? "\uE708" : "\uE706";   // 太阳 / 月亮
        BtnTheme.ToolTip = dark ? "切换到日间模式" : "切换到夜间模式";
    }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow { Owner = this };
        if (win.ShowDialog() == true)
        {
            ThemeManager.Apply(App.Settings.Data);
            Opacity = App.Settings.Data.WindowOpacity;
            _downloads?.ApplyTheme();
            _library?.ReloadAll();
        }
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMax();

    private void ToggleMax()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ── 宣传图用：指定页面 + 自我截图（--shot 模式调用；正常使用不会走到） ──────────

    /// <summary>切到指定页（key 见 switch），并把侧边栏选中态同步过去。</summary>
    public void NavTo(string key)
    {
        object nav = (key ?? "").Trim().ToLowerInvariant() switch
        {
            "deals" => NavDeals,
            "download" => NavDownload,
            "netguard" => NavNetGuard,
            "library" => NavLibrary,
            "inventory" => NavInventory,
            "idle" => NavIdle,
            "perf" => NavPerf,
            "windows" => NavWindows,
            "stats" => NavStats,
            "mine" => NavMine,
            "repair" => NavRepair,
            "logs" => NavLogs,
            "settings" => NavSettings,
            "about" => NavAbout,
            _ => NavBoost
        };

        if (nav is RadioButton rb) rb.IsChecked = true;
        ShowPage(nav);
    }

    /// <summary>把当前窗口内容渲染成 PNG（含标题栏之外的整个客户区，按 DPI 放大）。</summary>
    public void CaptureTo(string path)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = Math.Max(1, (int)(ActualWidth * dpi.DpiScaleX));
        var h = Math.Max(1, (int)(ActualHeight * dpi.DpiScaleY));

        var rtb = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        rtb.Render(this);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}

public interface IRefreshable
{
    void Refresh();
}
