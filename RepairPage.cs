using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>Steam 修复页：常见问题的一键处理（代码构建界面，省掉一份 XAML）。</summary>
public partial class RepairPage : UserControl, IRefreshable
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _diag = new();
    private readonly TextBlock _status = new();

    public RepairPage()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new StackPanel { Margin = new Thickness(0, 4, 10, 0), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = "修复",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        root.Children.Add(new TextBlock
        {
            Text = "Steam 常见的「下不动 / 连不上 / 库不见了」逐个处理，每一步都会先确认再动手。",
            FontSize = 12,
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(0, 6, 0, 14),
            TextWrapping = TextWrapping.Wrap
        });

        // 顶部状态卡：一眼看清当前环境（管理员 / 注册表可写 / Steam 运行 / WebView2）
        root.Children.Add(BuildStatusCard());
        root.Children.Add(BuildHealthCard());
        root.Children.Add(BuildSaveBackupCard());

        // 下面这些卡片改成两列排布（窄屏时 WPF 会按 2 列压缩，宽屏更省纵向空间）
        var cardGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(cardGrid);

        // 一键修复放最上面：最常用的动作不该埋在卡片里
        cardGrid.Children.Add(Card("一键修复 Steam", new (string, string, Action)[]
        {
            ("自动排查 + 修复（约 20 秒）", "依次检查注册表写权限、结束卡住的 steamwebhelper、清 UI 缓存，最后用兼容参数重启 Steam。", OneClickFix),
        }));

        root.Children.Add(BuildRegistryCard());

        cardGrid.Children.Add(Card("Steam 故障", new (string, string, Action)[]
        {
            ("修复 Steam Web Helper 出错", "商店白屏 / \"steamwebhelper 已停止工作\"：关闭 Steam，清掉网页缓存与 CEF 缓存，再启动。", FixWebHelper),
            ("以兼容模式重启 Steam", "针对「steamwebhelper 未响应」：关掉 Steam，再用 -cef-disable-gpu -cef-disable-sandbox 启动，绕开 GPU 加速与沙箱导致的 UI 卡死。", CompatRestart),
            ("创建兼容模式快捷方式", "在桌面生成「Steam (兼容模式)」快捷方式，以后从它启动就带上面那两个参数。", CreateCompatShortcut),
            ("重置 Steam 配置（flushconfig）", "让 Steam 自己重写一遍配置，客户端设置异常时用。", () => Shell.Open("steam://flushconfig")),
        }));

        cardGrid.Children.Add(Card("网络与下载", new (string, string, Action)[]
        {
            ("修复下载链路（Hosts）", "探测当前节点的 CDN，把死 IP 钉掉。失败就说明是节点问题而不是你网络的问题。", () =>
            {
                if (Window.GetWindow(this) is MainWindow w) w.GoDownloads();
            }),
            ("清理下载缓存", "删除 steamapps\\downloading 里的半成品。已下完的游戏不受影响，但要重新下没下完的部分。", CleanDownloads),
            ("打开 Steam 网页下载页", "在浏览器里看商店与下载说明。", () => Shell.Open("https://store.steampowered.com/")),
        }));

        cardGrid.Children.Add(Card("客户端", new (string, string, Action)[]
        {
            ("重启 Steam", "完全退出再启动。改完 hosts、换账号、收藏夹保存后都需要这一步。", () =>
            {
                _ = RestartSteamAsync();
            }),
            ("清理客户端网页缓存", "删 appcache\\httpcache 与 htmlcache。商店页白屏、图片不加载时用。", CleanWebCache),
            ("校验游戏文件", "选一个已安装游戏，交给 Steam 自己校验（会重下缺失分片）。", ValidateGame),
        }));

        cardGrid.Children.Add(Card("目录", new (string, string, Action)[]
        {
            ("打开 Steam 目录", SteamContext.SteamPath, () => SteamContext.OpenFolder(SteamContext.SteamPath)),
            ("打开日志目录", "排查「无法连接到内容服务器」看这里。", () => SteamContext.OpenFolder(Path.Combine(SteamContext.SteamPath, "logs"))),
            ("打开 Hosts 备份", "本程序每次改 hosts 前的原件都在这里。", () =>
            {
                Directory.CreateDirectory(AppPaths.HostsBackupDir);
                SteamContext.OpenFolder(AppPaths.HostsBackupDir);
            }),
        }));

        _status.Text = "";
        _status.FontSize = 11.5;
        _status.Foreground = Res("TextSecondary");
        _status.Margin = new Thickness(0, 10, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_status);

        var diagCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var diagStack = new StackPanel();
        diagStack.Children.Add(new TextBlock
        {
            Text = "连通性自检",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        var run = new Button
        {
            Content = "开始检测",
            Style = (Style)Application.Current.Resources["GhostButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0)
        };
        run.Click += async (_, _) => await DiagnoseAsync();
        diagStack.Children.Add(run);

        _diag.FontSize = 12;
        _diag.Margin = new Thickness(0, 10, 0, 0);
        _diag.Foreground = Res("TextSecondary");
        _diag.FontFamily = new FontFamily("Consolas");
        diagStack.Children.Add(_diag);
        diagCard.Child = diagStack;
        root.Children.Add(diagCard);

        scroll.Content = root;
        Content = scroll;
    }

    public void Refresh() => _status.Text = HostsService.HasBlock() ? "当前状态：Hosts 已修复。" : "当前状态：Hosts 未修改。";

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private Border Card(string title, (string name, string desc, Action action)[] items)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });

        foreach (var (name, desc, action) in items)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = name, FontSize = 12.5, Foreground = Res("TextPrimary") });
            texts.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11,
                Foreground = Res("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 12, 0)
            });
            row.Children.Add(texts);

            var btn = new Button
            {
                Content = "执行",
                Style = (Style)Application.Current.Resources["GhostButton"],
                VerticalAlignment = VerticalAlignment.Center
            };
            btn.Click += (_, _) => action();
            Grid.SetColumn(btn, 1);
            row.Children.Add(btn);
            stack.Children.Add(row);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack
        };
    }

    private readonly TextBlock _regStatus = new();

    private Border BuildRegistryCard()
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "Steam 注册表权限",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Steam 弹「注册表路径当前不可写，可能导致 Steam 功能与游戏运行的问题」时用这个。" +
                   "原因是 steamwebhelper 这类受限进程只能拿到 NT AUTHORITY\\RESTRICTED 的权限，而 Steam 键通常只给了它只读。",
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        _regStatus.FontSize = 11.5;
        _regStatus.Margin = new Thickness(0, 8, 0, 0);
        _regStatus.Text = RegistryFix.Diagnosis();
        _regStatus.Foreground = RegistryFix.RestrictedCanWrite()
            ? new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x7D))
            : new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20));
        stack.Children.Add(_regStatus);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var fix = new Button
        {
            Content = "一键修复注册表权限",
            Style = (Style)Application.Current.Resources["PrimaryButton"]
        };
        fix.Click += async (_, _) => await FixRegistryAsync();
        row.Children.Add(fix);

        var recheck = new Button
        {
            Content = "重新检测",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(8, 0, 0, 0)
        };
        recheck.Click += (_, _) => RefreshRegistryStatus();
        row.Children.Add(recheck);

        var admin = new Button
        {
            Content = "以管理员身份重启",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(8, 0, 0, 0)
        };
        admin.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is MainWindow w) w.RestartAsAdmin();
        };
        row.Children.Add(admin);
        stack.Children.Add(row);

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack
        };
    }

    private void RefreshRegistryStatus()
    {
        _regStatus.Text = RegistryFix.Diagnosis();
        _regStatus.Foreground = RegistryFix.RestrictedCanWrite()
            ? new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x7D))
            : new SolidColorBrush(Color.FromRgb(0xE5, 0xA0, 0x20));
    }

    private async Task FixRegistryAsync()
    {
        if (RegistryFix.RestrictedCanWrite())
        {
            MessageBox.Show("当前已经是正常状态（NT AUTHORITY\\RESTRICTED 可写），不需要修复。\n\n" +
                            "如果 Steam 仍然弹这个框，重启一次 Steam 让它重新读权限即可。",
                "无需修复", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            "会修改这些注册表键的权限（属主改回当前用户，并给 NT AUTHORITY\\RESTRICTED 写权限）：\n\n" +
            "HKCU\\Software\\Valve\\Steam 及其 ActiveProcess / Apps / steamglobal 子键\n\n" +
            "不删除任何 Steam 数据。修完需要重启 Steam。继续？",
            "修复 Steam 注册表权限", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        await AccountService.ShutdownSteamAsync();
        var code = await Task.Run(() => RegistryFix.ApplyElevated());        RefreshRegistryStatus();

        // 判据用「受限进程可写」：本进程能否直接写取决于当前令牌（沙箱/策略下会一直是 false），不能当成败标准
        if (RegistryFix.RestrictedCanWrite())
        {
            Notifications.Add("Steam 注册表权限已修复", "已给 RESTRICTED 写权限，重启 Steam 生效。", "ok");
            if (MessageBox.Show("权限已修复。现在重启 Steam 吗？", "完成", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                AccountService.StartSteam();
                Toast.Show("已重启 Steam", "ok");
            }
        }
        else
        {
            var msg = "修复没有生效（UAC 被取消，或键被安全软件锁住）。\n当前状态：" + RegistryFix.Diagnosis();
            if (code == -1) msg += "\n\n可以点上面的「以管理员身份重启」再试一次。";
            MessageBox.Show(msg, "未修复", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Activations()
    {
        var win = new ActivationWindow { Owner = Window.GetWindow(this) };
        win.ShowDialog();
    }

    private const string CompatFlags = "-cef-disable-gpu -cef-disable-sandbox -no-cef-sandbox";

    private async void CompatRestart()
    {
        _status.Text = "正在退出 Steam…";
        await AccountService.ShutdownSteamAsync();

        foreach (var p in Process.GetProcessesByName("steamwebhelper"))
        {
            try { p.Kill(); } catch { /* 忽略 */ }
        }

        try
        {
            var exe = Path.Combine(SteamContext.SteamPath, "steam.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = CompatFlags,
                UseShellExecute = true
            });
            _status.Text = "已用兼容模式启动 Steam（禁用 GPU 加速与 CEF 沙箱）。";
            Notifications.Add("兼容模式启动 Steam", CompatFlags, "ok");
            Toast.Show("已用兼容模式重启 Steam", "ok", 5000);
        }
        catch (Exception ex)
        {
            _status.Text = "启动失败：" + ex.Message;
        }
    }

    private void CreateCompatShortcut()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var path = Path.Combine(desktop, "Steam (兼容模式).lnk");
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) throw new InvalidOperationException("WScript.Shell 不可用");

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = Path.Combine(SteamContext.SteamPath, "steam.exe");
            lnk.Arguments = CompatFlags;
            lnk.WorkingDirectory = SteamContext.SteamPath;
            lnk.Description = "Steam 兼容模式（禁用 GPU 加速 / CEF 沙箱）";
            lnk.Save();

            _status.Text = "已创建快捷方式：" + path;
            Notifications.Add("兼容模式快捷方式", path, "ok");
            Toast.Show("已创建「Steam (兼容模式)」桌面快捷方式", "ok", 5000);
        }
        catch (Exception ex)
        {
            _status.Text = "创建快捷方式失败：" + ex.Message;
            MessageBox.Show("创建失败：" + ex.Message, "创建快捷方式", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OneClickFix()
    {
        _status.Text = "一键修复：正在检查…";
        var report = new List<string>();

        // ① 注册表写权限（webhelper 报「注册表路径不可写」的根因）
        if (RegistryFix.RestrictedCanWrite())
        {
            report.Add("注册表权限：正常");
        }
        else
        {
            report.Add("注册表权限：异常，正在提权修复…");
            var code = await Task.Run(() => RegistryFix.ApplyElevated());
            report.Add(code == 0 ? "注册表权限：已修复" : "注册表权限：修复失败（UAC 取消？）");
        }

        // ② 关掉 Steam 与卡住的 webhelper
        _status.Text = "一键修复：正在关闭 Steam…";
        var stopped = await AccountService.ShutdownSteamAsync(20000);
        foreach (var proc in Process.GetProcessesByName("steamwebhelper"))
        {
            try { proc.Kill(); } catch { }
        }
        report.Add(stopped ? "Steam：已退出" : "Steam：未完全退出（继续尝试）");

        // ③ 清 UI 缓存
        var removed = 0;
        foreach (var dir in new[]
        {
            Path.Combine(SteamContext.SteamPath, "appcache", "httpcache"),
            Path.Combine(SteamContext.SteamPath, "appcache", "htmlcache"),
            Path.Combine(SteamContext.SteamPath, "config", "htmlcache"),
        })
        {
            try
            {
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); removed++; }
            }
            catch { }
        }
        report.Add($"缓存：清理了 {removed} 个目录");

        // ④ 兼容模式启动
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(SteamContext.SteamPath, "steam.exe"),
                Arguments = CompatFlags,
                UseShellExecute = true
            });
            report.Add("Steam：已用兼容模式启动（-cef-disable-gpu -cef-disable-sandbox）");
        }
        catch (Exception ex)
        {
            report.Add("Steam：启动失败 " + ex.Message);
        }

        _status.Text = "一键修复完成。";
        MessageBox.Show(string.Join("\n", report) + "\n\n如果 Steam 仍报 webhelper 未响应，去设置里关掉「无界面渲染」再观察。",
            "一键修复 Steam", MessageBoxButton.OK, MessageBoxImage.Information);
        Notifications.Add("一键修复 Steam 完成", string.Join("；", report), "ok");
    }
    private async void FixWebHelper()
    {
        if (MessageBox.Show(
                "会先完全退出 Steam，然后删除这些缓存目录：\n\n" +
                "appcache\\httpcache\nappcache\\htmlcache\nconfig\\htmlcache\nconfig\\librarycache（封面，会自动重下）\n\n" +
                "再重新启动 Steam。浏览器登录态、游戏文件都不受影响。继续？",
                "修复 Steam Web Helper", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;

        await AccountService.ShutdownSteamAsync();

        int removed = 0;        var targets = new[]
        {
            Path.Combine(SteamContext.SteamPath, "appcache", "httpcache"),
            Path.Combine(SteamContext.SteamPath, "appcache", "htmlcache"),
            Path.Combine(SteamContext.SteamPath, "config", "htmlcache"),
        };

        foreach (var dir in targets)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                Directory.Delete(dir, true);
                removed++;
            }
            catch
            {
                // 删不掉就跳过，Steam 重启后会自己重建
            }
        }

        // 还锁着 steamwebhelper 的残进程一并清掉
        foreach (var p in Process.GetProcessesByName("steamwebhelper"))
        {
            try { p.Kill(); } catch { /* 忽略 */ }
        }

        AccountService.StartSteam();
        _status.Text = $"已清理 {removed} 个缓存目录并重启 Steam。";
        Notifications.Add("修复 Steam Web Helper", $"清理 {removed} 个缓存，已重启 Steam。", "ok");
        Toast.Show("已修复并重启 Steam", "ok");
    }

    private async Task RestartSteamAsync()
    {
        _status.Text = "正在退出 Steam…";
        var ok = await AccountService.ShutdownSteamAsync();
        AccountService.StartSteam();
        _status.Text = ok ? "Steam 已重启。" : "没能正常退出，已尝试重新启动。";
        Toast.Show(ok ? "已重启 Steam" : "Steam 退出超时", ok ? "ok" : "warn");
    }

    private void CleanDownloads()
    {
        if (MessageBox.Show("删除所有未完成的下载分片（steamapps\\downloading）？\n\n未下完的部分要重下；已安装的游戏不受影响。", "清理下载缓存",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        var removed = 0;
        foreach (var root in LibraryService.GetLibraryRoots())
        {
            var dir = Path.Combine(root, "steamapps", "downloading");
            if (!Directory.Exists(dir)) continue;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                try { Directory.Delete(sub, true); removed++; } catch { /* 正在用的目录跳过 */ }
            }
        }

        _status.Text = $"已清理 {removed} 个下载缓存目录。";
        Notifications.Add("清理下载缓存", $"删除了 {removed} 个未完成目录。", "warn");
        Toast.Show($"已清理 {removed} 个下载缓存目录", "ok");
    }

    private void CleanWebCache()
    {
        var removed = 0;
        foreach (var sub in new[] { "appcache\\httpcache", "appcache\\htmlcache" })
        {
            var dir = Path.Combine(SteamContext.SteamPath, sub);
            if (!Directory.Exists(dir)) continue;
            try { Directory.Delete(dir, true); removed++; } catch { /* 占用就跳过 */ }
        }
        _status.Text = $"已清理 {removed} 个缓存目录，重启 Steam 生效。";
        Toast.Show($"已清理 {removed} 个网页缓存目录", "ok");
    }

    private void ValidateGame()
    {
        var games = LibraryService.LoadAll().Where(g => g.Installed).OrderBy(g => g.Name).ToList();
        if (games.Count == 0)
        {
            Toast.Show("没有已安装的游戏", "warn");
            return;
        }

        var picker = new ComboBox { Width = 320, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var g in games) picker.Items.Add(g.Name);
        picker.SelectedIndex = 0;

        var win = new Window
        {
            Title = "校验游戏文件",
            Width = 420,
            Height = 200,
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.ToolWindow,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = "选一个游戏：", FontSize = 12 },
                    picker
                }
            }
        };

        var ok = new Button
        {
            Content = "开始校验",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            Margin = new Thickness(16, 0, 0, 16),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        ok.Click += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            var game = games[picker.SelectedIndex];
            Shell.Open($"steam://validate/{game.AppId}");
            win.Close();
            Toast.Show($"已让 Steam 校验 {game.Name}", "info");
        };
        ((StackPanel)win.Content).Children.Add(ok);
        win.ShowDialog();
    }

    private async Task DiagnoseAsync()
    {
        _diag.Text = "检测中…";
        var targets = new (string name, string host, int port)[]
        {
            ("Steam API", "api.steampowered.com", 443),
            ("Steam 商店", "store.steampowered.com", 443),
            ("Steam 社区", "steamcommunity.com", 443),
            ("CDN（郑州节点）", "st.dl.eccdnx.com", 80),
        };

        var lines = new List<string>();
        foreach (var (name, host, port) in targets)
        {
            var sw = Stopwatch.StartNew();
            var ok = false;
            try
            {
                using var client = new TcpClient();
                var task = client.ConnectAsync(host, port);
                var done = await Task.WhenAny(task, Task.Delay(4000));
                ok = done == task && client.Connected;
            }
            catch
            {
                ok = false;
            }
            sw.Stop();
            lines.Add($"{name,-16} {(ok ? "通" : "不通"),-4} {sw.ElapsedMilliseconds,5} ms   {host}:{port}");
        }

        lines.Add("");
        lines.Add($"Hosts 状态：{(HostsService.HasBlock() ? "已修复" : "未修改")}");
        lines.Add($"Steam 进程：{(SteamContext.IsRunning ? "运行中" : "未运行")}");
        _diag.Text = string.Join("\n", lines);
    }
}
