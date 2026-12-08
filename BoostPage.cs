using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SteamHelper.Accel;

namespace SteamHelper;

/// <summary>
/// 网络加速页。
///
/// 做的：把「商店 / 社区 / 下载 / GitHub」这些域名的解析结果换成实测最快的那个边缘 IP，
/// 通过 hosts 生效（系统级、不装驱动、不开系统代理）。
/// 不做的：翻墙。如果某个域名在当前网络是「连都连不上」，hosts 换 IP 也救不了，
/// 页面会如实写「候选全部握不上手，保持系统 DNS」，而不是假装加速成功。
/// </summary>
public class BoostPage : UserControl, IRefreshable
{
    private readonly StackPanel _probes = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _netText = new();
    private readonly System.Windows.Threading.DispatcherTimer _netTimer;
    private readonly TextBlock _latency = new();
    private readonly ProgressBar _progress = new() { Height = 4, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly List<(AccelGroup Group, CheckBox Box)> _groupBoxes = new();
    private bool _busy;

    private async Task LatencyLoopAsync()
    {
        // 延迟条：每 15 秒测一次 Steam 登录域名（沿用原来的探测点）
        while (IsLoaded)
        {
            try
            {
                var (ms, label, host) = await NetworkLatency.MeasureAsync();
                _latency.Text = ms < 0
                    ? "延迟：测不到（可能被拦截）"
                    : $"延迟：{ms} ms（{label} {host}）";
            }
            catch { _latency.Text = "延迟：测量失败"; }
            await Task.Delay(TimeSpan.FromSeconds(15));
        }
    }

    public BoostPage()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new StackPanel { Margin = new Thickness(0, 4, 10, 0), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = "网络加速",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        root.Children.Add(new TextBlock
        {
            Text = "对每个域名实测「TCP 握手 + TLS 握手（SNI 用真实域名）+ 首字节」三段耗时，选最快的边缘 IP 写进 hosts。" +
                   "覆盖 Steam 商店 / 社区 / 下载和 GitHub 网页 / raw / Release。不装驱动、不开系统代理、不影响其它程序。",
            FontSize = 12,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 14)
        });

        // ── 分组勾选 ──
        var groupCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16)
        };
        var groupStack = new StackPanel();
        groupStack.Children.Add(new TextBlock
        {
            Text = "要加速哪些",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        var saved = App.Settings.Data.AccelGroups;
        foreach (var g in AccelTargets.Groups)
        {
            var on = saved.Count == 0 ? g.DefaultOn : saved.Contains(g.Key);
            var box = new CheckBox
            {
                Content = $"{g.Name}　（{g.Hosts.Count} 个域名）",
                IsChecked = on,
                Margin = new Thickness(0, 4, 0, 0),
                ToolTip = g.Hint
            };
            box.Checked += (_, _) => SaveGroups();
            box.Unchecked += (_, _) => SaveGroups();
            groupStack.Children.Add(box);

            groupStack.Children.Add(new TextBlock
            {
                Text = g.Hint,
                FontSize = 11,
                Foreground = Res("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(22, 1, 0, 2)
            });

            _groupBoxes.Add((g, box));
        }
        groupCard.Child = groupStack;
        root.Children.Add(groupCard);

        // ── 操作按钮 ──
        var actionCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var actionStack = new StackPanel();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var boost = new Button { Content = "测速并加速", Style = (Style)Application.Current.Resources["PrimaryButton"] };
        boost.Click += async (_, _) => await RunAsync(true);
        var check = new Button { Content = "只测速", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(8, 0, 0, 0) };
        check.Click += async (_, _) => await RunAsync(false);
        var restore = new Button { Content = "还原 Hosts", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(8, 0, 0, 0) };
        restore.Click += async (_, _) => await RestoreAsync();
        row.Children.Add(boost);
        row.Children.Add(check);
        row.Children.Add(restore);
        actionStack.Children.Add(row);

        _status.Text = HostsService.HasBlock() ? "当前：Hosts 已写入加速映射。" : "当前：Hosts 未修改。";
        _status.FontSize = 11.5;
        _status.Foreground = Res("TextSecondary");
        _status.Margin = new Thickness(0, 10, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        actionStack.Children.Add(_status);
        actionStack.Children.Add(_progress);

        _netText.Text = "↓ 0 B/s　↑ 0 B/s";
        _netText.FontSize = 18;
        _netText.FontWeight = FontWeights.SemiBold;
        _netText.Foreground = Res("TextPrimary");
        _netText.Margin = new Thickness(0, 14, 0, 0);
        actionStack.Children.Add(new TextBlock
        {
            Text = "当前网络（整机，含其它程序）",
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(0, 12, 0, 0)
        });
        actionStack.Children.Add(_netText);

        _latency.FontSize = 11.5;
        _latency.Foreground = Res("TextSecondary");
        _latency.Margin = new Thickness(0, 6, 0, 0);
        _latency.Text = "延迟：测量中…";
        actionStack.Children.Add(_latency);

        var autoBoost = new CheckBox
        {
            Content = "开机自动应用上次的加速结果（启动时检测，必要时重写 Hosts）",
            Margin = new Thickness(0, 12, 0, 0),
            IsChecked = App.Settings.Data.AutoBoost
        };
        autoBoost.Checked += (_, _) => { App.Settings.Data.AutoBoost = true; App.Settings.Save(); };
        autoBoost.Unchecked += (_, _) => { App.Settings.Data.AutoBoost = false; App.Settings.Save(); };
        actionStack.Children.Add(autoBoost);

        actionCard.Child = actionStack;
        root.Children.Add(actionCard);

        // ── 结果 ──
        var resultCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var resultStack = new StackPanel();
        resultStack.Children.Add(new TextBlock
        {
            Text = "探测结果",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        resultStack.Children.Add(_probes);
        resultCard.Child = resultStack;
        root.Children.Add(resultCard);

        root.Children.Add(new TextBlock
        {
            Text = "说明：hosts 只能改「解析到哪个 IP」。如果某个域名在当前网络连 TLS 都握不上手（被拦、被重置），" +
                   "这里不会写假映射，会明说「候选全部握不上手」。想访问整站被墙的页面，仍然需要代理。" +
                   "写入 Hosts 需要管理员权限，会弹一次 UAC。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 12, 0, 0)
        });

        scroll.Content = root;
        Content = scroll;

        _netTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _netTimer.Tick += (_, _) =>
        {
            var (rx, tx) = NetMeter.Sample("boost");
            _netText.Text = $"↓ {Format.Speed(rx)}　↑ {Format.Speed(tx)}";
        };
        Loaded += (_, _) =>
        {
            NetMeter.Reset("boost");
            _netTimer.Start();
            _ = LatencyLoopAsync();
            ShowLast();
        };
        Unloaded += (_, _) => _netTimer.Stop();
    }

    public void Refresh() => _status.Text = HostsService.HasBlock() ? "当前：Hosts 已写入加速映射。" : "当前：Hosts 未修改。";

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private void SaveGroups()
    {
        var keys = _groupBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Group.Key).ToList();
        App.Settings.Data.AccelGroups = keys;
        App.Settings.Save();
    }

    private List<string> EnabledKeys()
        => _groupBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Group.Key).ToList();

    /// <summary>打开页面先把上次结果画出来，不用等 10 秒探测。</summary>
    private void ShowLast()
    {
        var last = AccelService.LoadLast();
        if (last == null || last.Items.Count == 0) return;

        _probes.Children.Clear();
        _probes.Children.Add(new TextBlock
        {
            Text = $"上次结果：{last.At:MM-dd HH:mm}（重新测速会覆盖）",
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(0, 2, 0, 6)
        });

        foreach (var group in last.Items.GroupBy(i => i.Group))
        {
            _probes.Children.Add(SectionTitle($"{group.Key}（{group.Count()} 项）"));
            foreach (var item in group)
                _probes.Children.Add(Row(item.Host, string.IsNullOrEmpty(item.Ip) ? item.Status : $"{item.Ip}　{item.Latency}", !string.IsNullOrEmpty(item.Ip)));
        }
    }

    private async Task RunAsync(bool apply)
    {
        if (_busy) return;
        var keys = EnabledKeys();
        if (keys.Count == 0)
        {
            Toast.Show("先勾一个要加速的分组", "info");
            return;
        }

        _busy = true;
        _probes.Children.Clear();
        _status.Text = "开始解析候选地址…";
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;

        try
        {
            var progress = new Progress<AccelProgress>(p =>
            {
                _status.Text = p.Text;
                if (p.Total > 0) _progress.Value = p.Percent;
            });

            var (decisions, cdnLines) = await AccelService.ProbeAsync(keys, progress);

            // 画结果（按分组）
            _probes.Children.Clear();
            foreach (var group in decisions.GroupBy(d => d.Group.Name))
            {
                _probes.Children.Add(SectionTitle($"{group.Key}（{group.Count()} 项）"));
                foreach (var d in group)
                    _probes.Children.Add(Row(d.Host.Host, d.StatusText, d.Ok));
            }

            var ok = decisions.Count(d => d.Ok);
            var total = decisions.Count;
            var failHint = total > 0 && ok == 0 ? "（当前网络可能整体受限，映射没有写入）" : "";

            if (!apply)
            {
                _status.Text = $"测速完成：{ok}/{total} 个域名有可用地址，最快的会被优先选中{failHint}。";
                return;
            }

            var lines = AccelPlanner.ToHostsLines(decisions, cdnLines);
            if (lines.Count == 0)
            {
                _status.Text = "没有任何域名探测到可用地址，保持系统 DNS 不变。";
                Toast.Show("没有可用的加速地址", "warn");
                return;
            }

            _status.Text = "正在写入 Hosts（需要管理员权限）…";
            var result = await Task.Run(() => HostsService.RunElevated("apply", lines));
            if (result == 0)
            {
                App.Settings.Data.HostsApplied = true;
                App.Settings.Data.BoostLines = lines;
                App.Settings.Save();
                AccelService.SaveSnapshot(decisions, lines);
                _status.Text = $"已写入 {ok}/{total} 个域名（{lines.Count} 条映射）并刷新 DNS。重启 Steam / 浏览器生效。";
                Notifications.Add("网络加速已应用", $"{ok} 个域名写入映射。", "ok");
                Toast.Show("已应用加速，重启对应程序生效", "ok", 5000);
            }
            else
            {
                _status.Text = "写入失败（UAC 被取消或被安全软件拦了）。";
                Toast.Show("写入 Hosts 失败", "error");
            }
        }
        catch (Exception ex)
        {
            _status.Text = "探测失败：" + ex.Message;
            App.LogError(ex, "BoostPage.Run");
        }
        finally
        {
            _busy = false;
            _progress.Visibility = Visibility.Collapsed;
        }
    }

    private TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = Res("TextPrimary"),
        Margin = new Thickness(0, 10, 0, 4)
    };

    private UIElement Row(string host, string detail, bool good)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = host,
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(14, 0, 0, 0)
        });

        var detailBlock = new TextBlock
        {
            Text = detail,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = good ? Res("TextPrimary") : Res("TextSecondary")
        };
        Grid.SetColumn(detailBlock, 1);
        grid.Children.Add(detailBlock);
        return grid;
    }

    private async Task RestoreAsync()
    {
        if (!HostsService.HasBlock())
        {
            Toast.Show("当前没有需要还原的映射", "info");
            return;
        }
        var code = await Task.Run(() => HostsService.RunElevated("restore", Array.Empty<string>()));
        if (code == 0)
        {
            App.Settings.Data.HostsApplied = false;
            App.Settings.Save();
            Refresh();
            Toast.Show("已还原 Hosts", "ok");
            Notifications.Add("Hosts 已还原", "加速页执行的还原。", "warn");
        }
        else Toast.Show("还原失败", "error");
    }
}
