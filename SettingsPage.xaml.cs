using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SteamHelper;

public partial class SettingsPage : UserControl, IRefreshable
{
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        CookieSync.Progress += (done, total, label) => Dispatcher.BeginInvoke(() =>
        {
            try { CookieState.Text = $"同步中 {done}/{total}：{label}…"; } catch { }
        });
        LoadFromSettings();
        // 挪到 Loaded 里再画二维码：构造期间控件可能还没准备好，也不该让整页因它崩掉
        Loaded += (_, _) => BuildMobileQr();
        _loading = false;
        try { SettingsTab_Checked(this, new RoutedEventArgs()); }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.Tab"); }
        Loaded += (_, _) => AddPageSizeControl();
        BuildSectionNav();
        BuildMigrationCard();
        BuildFeedbackCard();
        BuildCacheCard();
        BuildDangerZone();
    }

    /// <summary>顶部「分区导航」：把页面里已有的卡片按顺序列成可点的快捷入口（不搬动控件，只滚动定位）。</summary>
    private void BuildSectionNav()
    {
        try
        {
            StackPanel? host = null;
            void Walk(DependencyObject node)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is StackPanel sp && host == null) host = sp;
                    Walk(child);
                }
            }
            Walk(this);
            if (host == null) return;

            var cards = host.Children.OfType<Border>().ToList();
            if (cards.Count < 2) return;

            var nav = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            var labels = new[] { "外观", "行为", "数据缓存", "AI 整理", "危险区域" };

            for (var i = 0; i < cards.Count && i < labels.Length; i++)
            {
                var target = cards[i];
                var chip = new Button
                {
                    Content = labels[i],
                    Style = (Style)FindResource("GhostButton"),
                    Margin = new Thickness(0, 0, 8, 6),
                    Height = 30,
                    Padding = new Thickness(12, 0, 12, 0)
                };
                chip.Click += (_, _) =>
                {
                    try { target.BringIntoView(); } catch { }
                };
                nav.Children.Add(chip);
            }

            host.Children.Insert(0, nav);
        }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.BuildSectionNav"); }
    }
    /// <summary>「换机迁移」卡片：导出/导入迁移包（不含账号与 Cookie）。</summary>
    private void BuildMigrationCard()
    {
        try
        {
            var card = new Border
            {
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 12, 0, 0),
                Tag = "migration-card"
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "换机迁移",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            stack.Children.Add(new TextBlock
            {
                Text = "把设置、收藏夹、标签合并规则、游戏状态、库文件夹清单打成一个包。\n不含账号与 Cookie（凭证不该跟着包走）。",
                Style = (Style)FindResource("SubText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

            var export = new Button
            {
                Content = "导出迁移包…",
                Style = (Style)FindResource("PrimaryButton"),
                Height = 32,
                Margin = new Thickness(0, 0, 8, 0)
            };
            export.Click += (_, _) =>
            {
                try
                {
                    var dlg = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = "导出迁移包",
                        Filter = "迁移包 (*.zip)|*.zip",
                        FileName = Path.GetFileName(MigrationPack.DefaultPath),
                        InitialDirectory = AppPaths.Root
                    };
                    if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

                    var (path, manifest, message) = MigrationPack.Export(dlg.FileName);
                    if (path == null) { Toast.Show(message, "error", 6000); return; }

                    Toast.Show($"迁移包已导出（{manifest?.Included.Count ?? 0} 个文件）", "ok", 6000);
                }
                catch (Exception ex) { Toast.Show("导出失败：" + ex.Message, "error", 6000); }
            };

            var import = new Button
            {
                Content = "导入迁移包…",
                Style = (Style)FindResource("GhostButton"),
                Height = 32
            };
            import.Click += (_, _) =>
            {
                try
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = "选择迁移包",
                        Filter = "迁移包 (*.zip)|*.zip|所有文件 (*.*)|*.*"
                    };
                    if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

                    var manifest = MigrationPack.ReadManifest(dlg.FileName);
                    var desc = manifest == null
                        ? "这个包没有清单，仍要导入吗？（设置与收藏夹会被覆盖）"
                        : $"来自 v{manifest.Version}（{manifest.SavedAt}）" + Environment.NewLine +
                          $"收藏夹 {manifest.Collections} 个　Steam：{manifest.SteamPath}" + Environment.NewLine + Environment.NewLine +
                          "导入会覆盖本机的设置与收藏夹，继续吗？";

                    if (MessageBox.Show(desc, "导入迁移包", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;

                    var (n, message) = MigrationPack.Import(dlg.FileName);
                    Toast.Show(message, n > 0 ? "ok" : "warn", 8000);
                    if (n > 0)
                        MessageBox.Show(message + Environment.NewLine + Environment.NewLine +
                                        "重启程序后所有改动生效。", "导入完成");
                }
                catch (Exception ex) { Toast.Show("导入失败：" + ex.Message, "error", 6000); }
            };

            row.Children.Add(export);
            row.Children.Add(import);
            stack.Children.Add(row);

            card.Child = stack;

            Panel? host = null;
            void Walk(DependencyObject node)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is StackPanel sp && host == null) host = sp;
                    Walk(child);
                }
            }
            Walk(this);
            host?.Children.Add(card);
        }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.BuildMigrationCard"); }
    }
    /// <summary>「反馈」卡片：入口只有一个按钮，点了跳反馈页（二维码与环境信息都在那）。</summary>
    private void BuildFeedbackCard()
    {
        try
        {
            var card = new Border
            {
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 12, 0, 0),
                Tag = "feedback-card"
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "反馈与联系",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            stack.Children.Add(new TextBlock
            {
                Text = "发现问题、想加功能、或者只是想聊聊，都可以找我。反馈页里有 QQ 与微信二维码，还有一键复制的环境信息。",
                Style = (Style)FindResource("SubText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });

            var btn = new Button
            {
                Content = "打开反馈页…",
                Style = (Style)FindResource("PrimaryButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0)
            };
            btn.Click += (_, _) =>
            {
                try
                {
                    if (Window.GetWindow(this) is MainWindow w) w.GoFeedback();
                }
                catch (Exception ex) { App.LogError(ex, "SettingsPage.OpenFeedback"); }
            };
            stack.Children.Add(btn);

            card.Child = stack;

            Panel? host = null;
            void Walk(DependencyObject node)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is StackPanel sp && host == null) host = sp;
                    Walk(child);
                }
            }
            Walk(this);
            host?.Children.Add(card);
        }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.BuildFeedbackCard"); }
    }
    /// <summary>「清除缓存」卡片：只删能重新抓回来的东西，登录态与配置都保留。</summary>
    private void BuildCacheCard()
    {
        try
        {
            var card = new Border
            {
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 12, 0, 0),
                Tag = "cache-card"
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "缓存",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });

            var hint = new TextBlock
            {
                Text = "会清掉：封面、商店详情、社区标签、WebView2 的网页缓存（都会自动重新抓）。\n不会动：登录态（Cookie）、设置、已购列表、日志、备份。",
                Style = (Style)FindResource("SubText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            };
            stack.Children.Add(hint);

            var sizeText = new TextBlock
            {
                Style = (Style)FindResource("SubText"),
                Margin = new Thickness(0, 6, 0, 0)
            };
            stack.Children.Add(sizeText);

            var btn = new Button
            {
                Content = "清除缓存",
                Style = (Style)FindResource("GhostButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0)
            };

            void RefreshSize()
            {
                try
                {
                    var size = CacheCleaner.CurrentSize();
                    sizeText.Text = size <= 0 ? "当前没有缓存。" : "当前占用约 " + CacheCleaner.Human(size) + "。";
                }
                catch { sizeText.Text = ""; }
            }

            btn.Click += (_, _) =>
            {
                try
                {
                    var before = CacheCleaner.CurrentSize();
                    if (before <= 0)
                    {
                        Toast.Show("没有可清理的缓存。", "ok", 4000);
                        RefreshSize();
                        return;
                    }

                    if (MessageBox.Show(
                            $"将清理约 {CacheCleaner.Human(before)} 的缓存（封面 / 商店详情 / 标签 / 网页缓存）。\n\n" +
                            "登录态与设置都会保留。继续吗？",
                            "清除缓存", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return;

                    var (bytes, log) = CacheCleaner.Clear();
                    Toast.Show("已清理 " + CacheCleaner.Human(bytes), "ok", 6000);
                    MessageBox.Show("清理完成。" + Environment.NewLine + Environment.NewLine +
                                    string.Join(Environment.NewLine + "· ", log),
                        "清除缓存", MessageBoxButton.OK, MessageBoxImage.Information);
                    RefreshSize();
                }
                catch (Exception ex)
                {
                    App.LogError(ex, "SettingsPage.ClearCache");
                    Toast.Show("清理失败：" + ex.Message, "error", 6000);
                }
            };

            stack.Children.Add(btn);
            card.Child = stack;

            // 挂在最外层 StackPanel 上，位置在「危险区域」之前
            Panel? host = null;
            void Walk(DependencyObject node)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is StackPanel sp && host == null) host = sp;
                    Walk(child);
                }
            }
            Walk(this);
            host?.Children.Add(card);
            RefreshSize();
        }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.BuildCacheCard"); }
    }

    /// <summary>设置页底部「危险区域」：彻底卸载（连配置、缓存、注册表、计划任务一起清）。</summary>
    private void BuildDangerZone()
    {
        try
        {
            var card = new Border
            {
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 12, 0, 12),
                Tag = "danger-zone"
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "危险区域",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            stack.Children.Add(new TextBlock
            {
                Text = "「彻底卸载」会删除：计划任务、注册表项、自启项、全部配置与缓存（settings.json / owned.tsv / 日志 / 备份 / WebView2 数据），以及程序目录本身。删除后无法恢复。",
                Style = (Style)FindResource("SubText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
            var btn = new Button
            {
                Content = "彻底卸载 SteamHelper…",
                Style = (Style)FindResource("GhostButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B))
            };
            btn.Click += PurgeAll_Click;
            stack.Children.Add(btn);
            card.Child = stack;

            // 挂到本页最外层的 StackPanel 末尾
            Panel? host = null;
            void Walk(DependencyObject node)
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is StackPanel sp && host == null) host = sp;
                    Walk(child);
                }
            }
            Walk(this);
            host?.Children.Add(card);
        }
        catch { }
    }

    private void CacheInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.DataCacheMinutes = CacheIntervalCombo.SelectedIndex switch
        {
            0 => 5, 1 => 15, 3 => 60, 4 => 180, 5 => 0, _ => 30
        };
        App.Settings.Save();
        LibraryService.Invalidate();   // 改了间隔立即按新策略重算
        Toast.Show(CacheIntervalCombo.SelectedIndex == 5 ? "已设置：每次都重新读数据" : $"缓存已更新：{App.Settings.Data.DataCacheMinutes} 分钟", "ok", 4000);
    }

    private void RefreshData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            LibraryService.Invalidate();
            Toast.Show("已清空缓存，下次进入库页会重新读取", "ok", 5000);
        }
        catch (Exception ex)
        {
            Toast.Show("刷新失败：" + ex.Message, "error", 5000);
        }
    }

    private void Effect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var i = EffectCombo.SelectedIndex;
        if (i < 0 || i >= WindowEffects.Options.Length) return;
        App.Settings.Data.BackgroundEffect = WindowEffects.Options[i].Key;
        App.Settings.Save();
        WindowEffects.Apply(Window.GetWindow(this));
        Toast.Show("背景特效：" + WindowEffects.Options[i].Label, "ok", 4000);
    }

    private void PriceAlert_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var percent = PriceAlertCombo.SelectedIndex switch { 0 => 20, 1 => 30, 2 => 50, 3 => 70, _ => 50 };
        App.Settings.Data.PriceAlertPercent = percent;
        App.Settings.Save();
        Toast.Show($"降价提醒阈值已设为 {percent}%", "ok", 4000);
    }

    private void HotKeys_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.HotKeysEnabled = HotKeysCheck.IsChecked == true;
        App.Settings.Save();
        Toast.Show("热键设置已保存，重启程序后生效", "ok", 5000);
    }

    private void AutoSyncAccount_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.AutoSyncAccount = AutoSyncAccountCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void PurgeAll_Click(object sender, RoutedEventArgs e)
    {
        var plan = string.Join(Environment.NewLine + "· ", Uninstaller.Plan());
        if (MessageBox.Show("将删除以下内容，且无法恢复：" + Environment.NewLine + Environment.NewLine + "· " + plan +
                Environment.NewLine + Environment.NewLine + "确定要彻底卸载吗？", "彻底卸载",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var log = Uninstaller.Purge();
        Uninstaller.ScheduleSelfDelete();

        MessageBox.Show("已清理以下内容：" + Environment.NewLine + string.Join(Environment.NewLine, log) +
            Environment.NewLine + Environment.NewLine + "程序退出后会删除安装目录。", "卸载完成",
            MessageBoxButton.OK, MessageBoxImage.Information);

        // 统一退出：托盘 / 热键 / 无界面浏览器 / 使用时长 / hosts 还原都要做，
        // 过去这里只调 Shutdown()，会被主窗口「关闭到托盘」分支截住，目录被删而进程还在。
        App.ExitApp();
    }

    public void Refresh() => LoadFromSettings();

    private void LoadFromSettings()
    {
        _loading = true;
        var s = App.Settings.Data;

        ThemeCombo.SelectedIndex = s.ThemeMode switch { "Light" => 1, "Dark" => 2, _ => 0 };
        AccentBox.Text = s.Accent;
        BgBox.Text = s.Background;
        OpacitySlider.Value = Math.Clamp(s.WindowOpacity, 0.6, 1);
        OpacityText.Text = $"{s.WindowOpacity * 100:F0}%";
        AcrylicCheck.IsChecked = s.Acrylic;
        KeepAwakeCheck.IsChecked = s.KeepAwake;
        HeadlessBalanceCheck.IsChecked = App.Settings.Data.HeadlessBalance;   // 回显保存值
        AutoSyncAccountCheck.IsChecked = App.Settings.Data.AutoSyncAccount;
        HotKeysCheck.IsChecked = App.Settings.Data.HotKeysEnabled;
        EffectCombo.Items.Clear();
        foreach (var (key, label) in WindowEffects.Options) EffectCombo.Items.Add(label);
        EffectCombo.SelectedIndex = Math.Max(0, Array.FindIndex(WindowEffects.Options, o => o.Key == (App.Settings.Data.BackgroundEffect ?? "None")));

        PriceAlertCombo.SelectedIndex = App.Settings.Data.PriceAlertPercent switch { <= 20 => 0, <= 30 => 1, <= 50 => 2, _ => 3 };
        CacheIntervalCombo.SelectedIndex = App.Settings.Data.DataCacheMinutes switch
        {
            5 => 0, 15 => 1, 60 => 3, 180 => 4, 0 => 5, _ => 2
        };
        // 自启状态要查计划任务（schtasks 查询最坏 6 秒）。以前在 LoadFromSettings 的同步路径里
        // 连调两次 IsEnabled() + 一次 CurrentMethod()，首次进设置页会冻结十几秒。
        _ = RefreshAutoStartStateAsync();
        ApiBox.Text = s.ApiKey;
        ApiState.Text = string.IsNullOrWhiteSpace(s.ApiKey) ? "还没填 Key。" : "已保存。";
        _cookieValue = s.Cookie;
        ShowCookieMasked();
        CookieState.Text = string.IsNullOrWhiteSpace(s.Cookie) ? "未设置（余额 / 点数 / 评论会显示为空）。" : "已保存（风险凭证，用完请清除）。";

        BuildPresets(AccentPresets, AccentBox, new[] { "#3F7DF6", "#7C5CFF", "#00A884", "#E5534B", "#F0A020", "#E45FA0" });
        BuildPresets(BgPresets, BgBox, new[] { "", "#0F1115", "#161A21", "#1E1B2E", "#F6F6FA" });
        AdminState.Text = (IsAdmin() ? "当前：管理员权限" : "当前：普通权限（需要时可以「以管理员身份重启」）")
            + (App.KilledOld > 0 ? $" · 启动时结束了 {App.KilledOld} 个旧实例" : " · 单实例运行中")
            + $" · 第 {App.Settings.Data.Launches} 次启动 · 累计使用 {App.Settings.Data.UsageMinutes / 60} 小时 {App.Settings.Data.UsageMinutes % 60} 分";
        try { LoadMore(s); }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.LoadMore"); Toast.Show("设置页加载出错：" + ex.Message, "error", 6000); }
        LoadMusic(s);
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        AboutText.Text = $"SteamHelper v{version} · .NET 10 WPF · 不保存你的 Steam 密码。";
        _loading = false;
        try { SettingsTab_Checked(this, new RoutedEventArgs()); }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.Tab"); }
    }

    private void BuildPresets(Panel host, TextBox target, string[] colors)
    {
        host.Children.Clear();
        foreach (var c in colors)
        {
            var brush = string.IsNullOrEmpty(c)
                ? (Brush)Application.Current.Resources["HoverBg"]
                : new SolidColorBrush(ThemeManager.ParseColor(c, Colors.Gray));

            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(0, 0, 7, 0),
                Background = brush,
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = string.IsNullOrEmpty(c) ? "跟随主题" : c
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                target.Text = c;
                ApplyLive();
            };
            host.Children.Add(swatch);
        }
    }

    private void ApplyLive()
    {
        if (_loading) return;
        var s = App.Settings.Data;
        s.ThemeMode = ThemeCombo.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
        s.Accent = string.IsNullOrWhiteSpace(AccentBox.Text) ? "#3F7DF6" : AccentBox.Text.Trim();
        s.Background = BgBox.Text.Trim();
        s.Acrylic = AcrylicCheck.IsChecked == true;
        s.KeepAwake = KeepAwakeCheck.IsChecked == true;
        s.WindowOpacity = OpacitySlider.Value;

        ThemeManager.Apply(s);
        if (Window.GetWindow(this) is { } win) win.Opacity = s.WindowOpacity;
        App.Settings.Save();
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e) => ApplyLive();

    private void Accent_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        // 输入到合法 hex 才应用，避免打到一半整窗变灰
        var t = AccentBox.Text.Trim().TrimStart('#');
        if (t.Length == 6 && int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out _)) ApplyLive();
    }

    private void Bg_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var t = BgBox.Text.Trim().TrimStart('#');
        if (BgBox.Text.Trim() == "" || (t.Length == 6 && int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out _))) ApplyLive();
    }

    private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        OpacityText.Text = $"{OpacitySlider.Value * 100:F0}%";
        ApplyLive();
    }

    private void Acrylic_Changed(object sender, RoutedEventArgs e) => ApplyLive();

    private void KeepAwake_Changed(object sender, RoutedEventArgs e) => ApplyLive();

    private async void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var want = AutoStartCheck.IsChecked == true;
        AutoState.Text = "正在写入…";
        var (ok, message) = await Task.Run(() => AutoStart.Set(want));
        App.Settings.Data.AutoStart = ok && want;
        App.Settings.Save();

        if (!ok)
        {
            _ = RefreshAutoStartStateAsync();
        }
        Toast.Show(message, ok ? "ok" : "error", 5200);
        _ = RefreshAutoStartStateAsync();
    }

    /// <summary>后台查一次「开机自启到底开没开」，查完再回 UI 写控件（查询本身要起进程，很慢）。</summary>
    private async Task RefreshAutoStartStateAsync()
    {
        bool enabled;
        string method;
        try
        {
            (enabled, method) = await Task.Run(() =>
            {
                var on = AutoStart.IsEnabled();
                return (on, on ? AutoStart.CurrentMethod() : "");
            });
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SettingsPage.AutoStartState");
            enabled = false;
            method = "";
        }

        _loading = true;
        try
        {
            AutoStartCheck.IsChecked = enabled;
            AutoState.Text = enabled ? "当前：" + method : "当前：未开启";
        }
        finally
        {
            _loading = false;
        }
    }

    private void SaveApi_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.ApiKey = ApiBox.Text.Trim();
        App.Settings.Save();
        ApiState.Text = string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey)
            ? "已清空。"
            : "已保存。愿望单 / 等级 / 好友会在对应页面刷新时生效。";
        Toast.Show("API Key 已保存", "ok");
    }

    private void OpenApiPage_Click(object sender, RoutedEventArgs e)
    {
        Shell.Open("https://steamcommunity.com/dev/apikey");
        Toast.Show("已在浏览器打开申请页面；登录 Steam 后填个域名就能拿到 Key。", "info", 5000);
    }

    private string _cookieValue = "";
    private bool _cookieHidden = true;

    private void ShowCookieMasked()
    {
        _cookieHidden = true;
        CookieBox.IsReadOnly = true;
        CookieBox.Text = string.IsNullOrEmpty(_cookieValue) ? "" : new string('●', 28);
        if (RevealButton != null) RevealButton.Content = "显示";
    }

    private void ShowCookiePlain()
    {
        _cookieHidden = false;
        CookieBox.IsReadOnly = false;
        CookieBox.Text = _cookieValue;
        if (RevealButton != null) RevealButton.Content = "隐藏";
    }

    private string CurrentCookie() => _cookieHidden ? _cookieValue : CookieBox.Text.Trim();

    private void ToggleCookie_Click(object sender, RoutedEventArgs e)
    {
        if (_cookieHidden) ShowCookiePlain();
        else
        {
            _cookieValue = CookieBox.Text.Trim();
            ShowCookieMasked();
        }
    }

    private void OpenWebLogin_Click(object sender, RoutedEventArgs e)
    {
        // 抓完直接保存并自动同步，不用再手动点保存
        var captured = CookieLogin.ShowAndSave(Window.GetWindow(this)) ? App.Settings.Data.Cookie : null;
        if (!string.IsNullOrEmpty(captured))
        if (!string.IsNullOrEmpty(captured))
        {
            _cookieValue = captured;
            ShowCookieMasked();
            Toast.Show("已保存 Cookie，正在同步登录态数据…", "ok", 5000);
        }
    }

    private void PasteCookie_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                Toast.Show("剪贴板是空的", "warn");
                return;
            }
            _cookieValue = text.Trim();
            ShowCookieMasked();
            Toast.Show("已从剪贴板读取", "ok");
        }
        catch (Exception ex)
        {
            Toast.Show("读剪贴板失败：" + ex.Message, "error");
        }
    }

    private void SaveCookie_Click(object sender, RoutedEventArgs e)
    {
        var value = CurrentCookie();
        if (string.IsNullOrWhiteSpace(value))
        {
            Toast.Show("没有内容可保存", "warn");
            return;
        }

        var ok = MessageBox.Show(
            "这是一项风险操作。\n\n" +
            "steamLoginSecure 等同于你的登录凭证：任何拿到它的人都能在不输入密码的情况下操作你的账号（改密码、卖库存、发消息）。\n\n" +
            "本程序只会把它存在本机 %APPDATA%\\SteamHelper\\settings.json 里，仅用于读余额 / 点数 / 评论，不会上传到任何服务器。\n\n" +
            "确认保存？",
            "风险确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.OK) return;

        App.Settings.Data.Cookie = value;
        App.Settings.Save();
        _ = CookieSync.RunAsync();
        _cookieValue = value;
        ShowCookieMasked();
        CookieState.Text = "已保存。用完记得清理。";
        CookieState.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20));
        Toast.Show("Cookie 已保存（仅本机）", "warn");
    }

    private async void SyncCookieData_Click(object sender, RoutedEventArgs e)
    {
        if (!Session.HasCookie)
        {
            Toast.Show("还没保存 Cookie，先点「登录并自动抓取」。", "warn");
            return;
        }

        Toast.Show("正在同步登录态数据…", "info", 3000);
        await CookieSync.RunAsync();
    }
    private void ClearCookie_Click(object sender, RoutedEventArgs e)
    {
        _cookieValue = "";
        ShowCookieMasked();
        App.Settings.Data.Cookie = "";
        App.Settings.Save();
        CookieState.Text = "已清除。";
        CookieState.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        Toast.Show("Cookie 已清除", "ok");
    }

    private const string MobileUrl = "https://store.steampowered.com/mobile";

    private void BuildMobileQr()
    {
        try
        {
            if (MobileLink != null) MobileLink.Text = MobileUrl;
            using var gen = new QRCoder.QRCodeGenerator();
            var data = gen.CreateQrCode(MobileUrl, QRCoder.QRCodeGenerator.ECCLevel.Q);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            using var ms = new MemoryStream(png);
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            if (MobileQr != null) MobileQr.Source = bmp;
        }
        catch
        {
            // 二维码生成失败不影响其它设置
        }
    }

    private void CopyMobile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(MobileUrl);
            Toast.Show("链接已复制", "ok");
        }
        catch (Exception ex)
        {
            Toast.Show("复制失败：" + ex.Message, "error");
        }
    }

    private void OpenMobile_Click(object sender, RoutedEventArgs e) => Shell.Open(MobileUrl);

    private static bool IsAdmin()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (IsAdmin())
        {
            Toast.Show("当前已经是管理员权限。", "info");
            return;
        }
        if (Window.GetWindow(this) is MainWindow w) w.RestartAsAdmin();
    }

    private void CreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        var (ok, message) = AppShortcuts.CreateDesktop();
        Toast.Show(message, ok ? "ok" : "error", 5000);
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var first = MessageBox.Show(
            "卸载会：\n\n" +
            "· 取消开机自启\n" +
            "· 删除桌面快捷方式\n" +
            "· 关闭本程序后删除程序目录（含 exe 与依赖）\n\n" +
            "不会删除任何 Steam 文件、游戏、账号或云存档。\n\n继续？",
            "卸载 SteamHelper", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (first != MessageBoxResult.OK) return;

        var wipe = MessageBox.Show(
            "要不要同时清除个人数据？\n\n" +
            "是：Cookie、API Key、统计、缓存、备份一并删除（推荐，彻底）\n" +
            "否：只删程序，个人数据留在 %APPDATA%\\SteamHelper",
            "个人数据", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (wipe == MessageBoxResult.Cancel) return;

        var (ok, message) = AppShortcuts.Uninstall(wipe == MessageBoxResult.Yes);
        if (!ok)
        {
            MessageBox.Show(message, "卸载失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Notifications.Add("已卸载 SteamHelper", "程序目录会在本窗口关闭后删除。", "warn");
        MessageBox.Show("程序即将退出，目录随后会被删除。\n\n如果几秒后目录还在，说明有文件被占用，手动删掉即可。",
            "卸载", MessageBoxButton.OK, MessageBoxImage.Information);
        App.ExitApp();
    }

    private async void CookieDiag_Click(object sender, RoutedEventArgs e)
    {
        if (!Session.HasCookie)
        {
            Toast.Show("还没保存 Cookie。", "warn");
            return;
        }

        var lines = new List<string>();
        var sid = Session.CookieSteamId;
        lines.Add("解析出的 SteamID：" + (sid > 0 ? sid.ToString() : "失败（Cookie 里没有账号 ID）"));

        var probes = new (string name, string url)[]
        {
            ("动态商店 userdata", $"https://store.steampowered.com/dynamicstore/userdata/?id={sid}&cc=cn&l=schinese"),
            ("账户页（余额）", "https://store.steampowered.com/account/"),
            ("点数商店", "https://store.steampowered.com/points/shop/"),
            ("个人资料", "https://steamcommunity.com/profiles/" + sid),
        };

        foreach (var (name, url) in probes)
        {
            try
            {
                var text = await Session.GetAsync(url);
                var len = text?.Length ?? 0;
                var head = (text ?? "").TrimStart();
                var looksJson = head.StartsWith("{") || head.StartsWith("[");
                var looksLogin = head.Contains("g_steamID = false") || head.Contains("steamLoginSecure") || head.Contains("<title>登录 Steam</title>") || head.Contains("Sign In");
                var verdict = text == null ? "无响应（网络/反代失败）" : (looksLogin && len < 20000 ? "疑似未登录" : "OK");
                lines.Add($"{name}：{len} 字符{(looksJson ? "，JSON" : "")} · {verdict}");
            }
            catch (Exception ex)
            {
                lines.Add($"{name}：异常 {ex.GetType().Name}");
            }
        }

        // 把原始响应落到 logs\debug 里，方便直接看 Steam 到底回了什么
        var dir = Path.Combine(AppPaths.Root, "logs", "debug", "cookie-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var saved = 0;
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var kv in Session.RawResponses)
            {
                var name = new string(kv.Key.Where(char.IsLetterOrDigit).ToArray());
                if (name.Length > 60) name = name[^60..];
                File.WriteAllText(Path.Combine(dir, name + ".txt"), kv.Value ?? "(null)");
                saved++;
            }
        }
        catch { /* 保存失败不影响诊断结果 */ }

        if (saved > 0)
        {
            lines.Add("");
            lines.Add($"原始响应已保存 {saved} 份到：{dir}");
        }

        MessageBox.Show(string.Join("\n", lines), "Cookie 诊断", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private void Wipe_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "将删除本程序保存的这些数据：\n\n" + DataWipe.Describe() +
            "\n\n不会删除任何 Steam 文件、游戏、账号或云端数据。删除后无法恢复。继续？",
            "清除个人数据", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        var again = MessageBox.Show("确认清除？这是最后一步。", "再次确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (again != MessageBoxResult.OK) return;

        var (removed, failed) = DataWipe.Wipe();
        CookieBox.Text = "";
        _cookieValue = "";
        ApiBox.Text = "";
        ShowCookieMasked();

        if (failed.Count == 0)
        {
            Toast.Show($"已清除 {removed} 项个人数据", "ok", 5000);
            MessageBox.Show("已清除。建议重启 SteamHelper 让所有页面回到初始状态。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show($"清除了 {removed} 项，以下没删掉（可能被占用）：\n\n" + string.Join("\n", failed),
                "部分失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void LoadMore(AppSettings s)
    {
        AccentFollowCheck.IsChecked = s.AccentFollowSystem;
        BgOpacitySlider.Value = Math.Clamp(s.BackgroundOpacity, 0.35, 1);
        BgOpacityText.Text = $"{s.BackgroundOpacity * 100:F0}%";
        CloseCombo.SelectedIndex = s.MinimizeToTray ? 0 : 1;
        SysNotifyCheck.IsChecked = s.SystemNotifications;
        RunAsAdminCheck.IsChecked = s.RunAsAdmin;
        AiBaseBox.Text = s.AiBaseUrl;
        AiKeyBox.Text = s.AiKey;
        if (!string.IsNullOrWhiteSpace(s.AiModel)) AiModelCombo.Items.Add(s.AiModel);
        AiModelCombo.Text = s.AiModel;
        AiState.Text = AiClient.IsConfigured ? "已配置" : "还没填完整";
        BlockUpdateCheck.IsChecked = SteamConfig.IsAutoUpdateBlocked();
        LaunchArgsBox.Text = s.SteamLaunchArgs;

        if (FontCombo.Items.Count == 0)
        {
            FontCombo.Items.Add("默认");
            foreach (var f in System.Windows.Media.Fonts.SystemFontFamilies
                         .Select(f => f.Source)
                         .OrderBy(x => x, StringComparer.CurrentCulture)
                         .Take(80))
                FontCombo.Items.Add(f);
        }

        FontCombo.SelectedItem = string.IsNullOrWhiteSpace(s.UiFont) ? "默认" : s.UiFont;
        if (FontCombo.SelectedIndex < 0) FontCombo.SelectedIndex = 0;
    }

    private void ApplyAll()
    {
        App.Settings.Save();
        ThemeManager.Apply(App.Settings.Data);
        if (Window.GetWindow(this) is MainWindow w)
        {
            w.ApplyWindowLook();
            w.Opacity = App.Settings.Data.WindowOpacity;
        }
    }

    private void AccentFollow_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.AccentFollowSystem = AccentFollowCheck.IsChecked == true;
        ApplyAll();
    }

    private void Font_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var value = FontCombo.SelectedItem as string;
        App.Settings.Data.UiFont = value == "默认" ? "" : value ?? "";
        ApplyAll();
    }

    private void BgOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        BgOpacityText.Text = $"{BgOpacitySlider.Value * 100:F0}%";
        App.Settings.Data.BackgroundOpacity = BgOpacitySlider.Value;
        ApplyAll();
    }

    private void PickBg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Directory.CreateDirectory(AppPaths.CacheDir);
            var target = Path.Combine(AppPaths.CacheDir, "background" + Path.GetExtension(dlg.FileName));
            File.Copy(dlg.FileName, target, true);
            App.Settings.Data.BackgroundImage = target;
            ApplyAll();
            Toast.Show("背景图已应用", "ok");
        }
        catch (Exception ex)
        {
            Toast.Show("设置背景图失败：" + ex.Message, "error");
        }
    }

    private void ClearBg_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.BackgroundImage = "";
        ApplyAll();
        Toast.Show("已清除背景图", "ok");
    }

    private void Close_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var toTray = CloseCombo.SelectedIndex == 0;
        App.Settings.Data.MinimizeToTray = toTray;
        // 用户在这里明确选了，就别再问「关闭时怎么办」
        App.Settings.Data.AskCloseOnce = false;
        App.Settings.Save();
        Toast.Show(toTray ? "关闭窗口时：隐藏到托盘（后台继续工作）" : "关闭窗口时：直接退出", "ok", 4000);
    }

    private void RunAsAdmin_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.RunAsAdmin = RunAsAdminCheck.IsChecked == true;
        App.Settings.Save();
        Toast.Show(App.Settings.Data.RunAsAdmin ? "下次启动会以管理员身份打开" : "下次启动用普通权限", "ok", 4000);
    }

    private void SysNotify_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.SystemNotifications = SysNotifyCheck.IsChecked == true;
        App.Settings.Save();
        if (App.Settings.Data.SystemNotifications) Tray.Notify("系统通知已开启", "以后关键事件会用托盘气泡提醒。");
    }

    private void BlockUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var wanted = BlockUpdateCheck.IsChecked == true;
        var (ok, message) = SteamConfig.SetAutoUpdateBlocked(wanted);
        if (!ok)
        {
            _loading = true;
            BlockUpdateCheck.IsChecked = SteamConfig.IsAutoUpdateBlocked();
            _loading = false;
        try { SettingsTab_Checked(this, new RoutedEventArgs()); }
        catch (Exception ex) { App.LogError(ex, "SettingsPage.Tab"); }
        }
        App.Settings.Data.BlockSteamAutoUpdate = ok && wanted;
        App.Settings.Save();
        Toast.Show(message, ok ? "ok" : "error", 5200);
    }

    private void SaveArgs_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.SteamLaunchArgs = LaunchArgsBox.Text.Trim();
        App.Settings.Save();
        Toast.Show("启动参数已保存", "ok");
    }

    private void RestartWithArgs_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.SteamLaunchArgs = LaunchArgsBox.Text.Trim();
        App.Settings.Save();
        var (ok, message) = SteamConfig.RestartWithArgs(App.Settings.Data.SteamLaunchArgs);
        Toast.Show(message, ok ? "ok" : "error", 5200);
    }

    private void LoadMusic(AppSettings s)
    {
        MusicEnableCheck.IsChecked = s.BgMusicEnabled;
        MusicVolumeSlider.Value = Math.Clamp(s.MusicVolume, 0, 1);
        MusicModeCombo.SelectedIndex = s.MusicMode == "随机" ? 1 : 0;
        RefreshMusicList();
    }

    private void RefreshMusicList()
    {
        MusicList.Items.Clear();
        foreach (var f in App.Settings.Data.MusicFiles)
            MusicList.Items.Add(System.IO.Path.GetFileName(f));
        MusicState.Text = App.Settings.Data.MusicFiles.Count == 0
            ? "还没有添加音乐文件。"
            : $"共 {App.Settings.Data.MusicFiles.Count} 首" + (MusicPlayer.IsPlaying ? " · 正在播放：" + MusicPlayer.CurrentName : "");
    }

    private void Music_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.BgMusicEnabled = MusicEnableCheck.IsChecked == true;
        App.Settings.Save();
        MusicPlayer.ApplySettings();
        RefreshMusicList();
    }

    private void AddMusic_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "音频|*.mp3;*.wav;*.m4a;*.wma;*.aac;*.flac|所有文件|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        foreach (var f in dlg.FileNames)
            if (!App.Settings.Data.MusicFiles.Contains(f))
                App.Settings.Data.MusicFiles.Add(f);

        App.Settings.Save();
        MusicPlayer.Load();
        MusicPlayer.ApplySettings();
        RefreshMusicList();
        Toast.Show($"已添加 {dlg.FileNames.Length} 首", "ok");
    }

    private void RemoveMusic_Click(object sender, RoutedEventArgs e)
    {
        var index = MusicList.SelectedIndex;
        if (index < 0 || index >= App.Settings.Data.MusicFiles.Count) return;

        App.Settings.Data.MusicFiles.RemoveAt(index);
        App.Settings.Save();
        MusicPlayer.Load();
        MusicPlayer.ApplySettings();
        RefreshMusicList();
    }

    private void ClearMusic_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.MusicFiles.Clear();
        App.Settings.Data.MusicIndex = 0;
        App.Settings.Save();
        MusicPlayer.Stop();
        MusicPlayer.Load();
        RefreshMusicList();
    }

    private void ToggleMusic_Click(object sender, RoutedEventArgs e)
    {
        if (MusicPlayer.IsPlaying) MusicPlayer.Pause();
        else MusicPlayer.Play();
        RefreshMusicList();
    }

    private void NextMusic_Click(object sender, RoutedEventArgs e)
    {
        MusicPlayer.Next();
        RefreshMusicList();
    }

    private void PrevMusic_Click(object sender, RoutedEventArgs e)
    {
        MusicPlayer.Prev();
        RefreshMusicList();
    }

    private void MusicVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        App.Settings.Data.MusicVolume = MusicVolumeSlider.Value;
        MusicPlayer.SetVolume(MusicVolumeSlider.Value);
        App.Settings.Save();
    }

    private void MusicMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.MusicMode = MusicModeCombo.SelectedIndex == 1 ? "随机" : "顺序";
        App.Settings.Save();
    }


    /// <summary>每页显示数量：插到「行为」分页的启动卡上面，纯代码构建。</summary>
    private void AddPageSizeControl()
    {
        try
        {
            if (CardStartup?.Parent is not Panel host) return;
            if (host.Children.OfType<Border>().Any(b => (b.Tag as string) == "pagesize-card")) return;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = "库每页显示数量",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            panel.Children.Add(new TextBlock
            {
                Text = "不限 = 一次全部渲染（400+ 游戏会更吃内存，但不用翻页）。",
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 8),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextSecondary")
            });

            var combo = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var (label, value) in new (string, int)[] { ("25 个", 25), ("50 个", 50), ("100 个", 100), ("不限（不分页）", 0) })
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });

            var current = App.Settings.Data.LibraryPageSize;
            var index = 0;
            for (var i = 0; i < combo.Items.Count; i++)
                if (combo.Items[i] is ComboBoxItem it && it.Tag is int v && v == current) index = i;
            combo.SelectedIndex = index;

            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem it && it.Tag is int v)
                {
                    App.Settings.Data.LibraryPageSize = v;
                    App.Settings.Save();
                    Toast.Show(v == 0 ? "库改为不分页，重新打开库生效" : $"库每页 {v} 个，重新打开库生效", "ok", 4000);
                }
            };
            panel.Children.Add(combo);

            var restore = new CheckBox
            {
                Content = "退出时还原 hosts（只去掉本程序写的段）",
                IsChecked = App.Settings.Data.RestoreHostsOnExit,
                Margin = new Thickness(0, 14, 0, 0),
                FontSize = 12,
                Foreground = (Brush)FindResource("TextPrimary")
            };
            restore.Checked += (_, _) => { App.Settings.Data.RestoreHostsOnExit = true; App.Settings.Save(); };
            restore.Unchecked += (_, _) => { App.Settings.Data.RestoreHostsOnExit = false; App.Settings.Save(); };
            panel.Children.Add(restore);

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = (Brush)FindResource("CardBg"),
                BorderBrush = (Brush)FindResource("BorderSoft"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 12),
                Tag = "pagesize-card",
                Child = panel
            };

            var idx = host.Children.IndexOf(CardStartup);
            host.Children.Insert(Math.Max(0, idx), card);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SettingsPage.AddPageSizeControl");
        }
    }
    private void SettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (CardLook == null) return;

        var look = TabLook.IsChecked == true;
        var behavior = TabBehavior.IsChecked == true;
        var steam = TabSteam.IsChecked == true;
        var data = !look && !behavior && !steam;

        CardLook.Visibility = look ? Visibility.Visible : Visibility.Collapsed;
        // 「外观（更多）」同时出现在外观与行为两页：字体/背景/关闭方式/系统通知都在这一张卡里\n        CardLookMore.Visibility = (look || behavior) ? Visibility.Visible : Visibility.Collapsed;
        CardMusic.Visibility = behavior ? Visibility.Visible : Visibility.Collapsed;
        CardStartup.Visibility = behavior ? Visibility.Visible : Visibility.Collapsed;
        if (CardAi != null) CardAi.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;   // AI 也属于接口配置，放 Steam 页
        CardSteamClient.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;
        CardApi.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;
        CardCookie.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;
        CardMobile.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;
        CardData.Visibility = data ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Ai_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Data.AiBaseUrl = AiBaseBox.Text.Trim();
        App.Settings.Data.AiKey = AiKeyBox.Text.Trim();
        App.Settings.Save();
        AiState.Text = AiClient.IsConfigured ? "已配置（点「获取模型」验证 Key）" : "还没填完整";
    }

    private void AiModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var value = (AiModelCombo.SelectedItem as string) ?? AiModelCombo.Text;
        if (string.IsNullOrWhiteSpace(value)) return;
        App.Settings.Data.AiModel = value.Trim();
        App.Settings.Save();
    }

    private async void AiModels_Click(object sender, RoutedEventArgs e)
    {
        AiState.Text = "正在获取模型列表…";
        var (models, error) = await AiClient.ListModelsAsync();
        if (models.Count == 0)
        {
            AiState.Text = "获取失败：" + error;
            return;
        }

        _loading = true;
        AiModelCombo.Items.Clear();
        foreach (var m in models) AiModelCombo.Items.Add(m);
        AiModelCombo.SelectedItem = models.Contains(App.Settings.Data.AiModel) ? App.Settings.Data.AiModel : models[0];
        _loading = false;
        AiState.Text = $"共 {models.Count} 个模型";
    }

    private void OpenDeepSeek_Click(object sender, RoutedEventArgs e) =>
        Shell.Open("https://platform.deepseek.com/api_keys");

    private void OpenDoubao_Click(object sender, RoutedEventArgs e) =>
        Shell.Open("https://console.volcengine.com/ark");
    private void OpenConfig_Click(object sender, RoutedEventArgs e) => SteamContext.OpenFolder(AppPaths.Root);    private void OpenBackup_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.Root, "backup");
        Directory.CreateDirectory(dir);
        SteamContext.OpenFolder(dir);
    }

    // 余额 / 点数要不要用无界面浏览器去读：关掉就只走纯 HTTP，读不到直接显示提示。
    private void HeadlessBalance_Changed(object sender, RoutedEventArgs e)
    {
        try
        {
            App.Settings.Data.HeadlessBalance = HeadlessBalanceCheck.IsChecked == true;
            App.Settings.Save();
        }
        catch { }
    }
}
