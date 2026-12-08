using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SteamHelper;

public partial class DownloadsPage : UserControl, IRefreshable
{
    private readonly ObservableCollection<GameEntry> _tasks = new();
    private readonly List<GameEntry> _all = new();
    private readonly Dictionary<long, long> _lastBytes = new();
    private readonly Dictionary<long, long> _lastDisk = new();
    private readonly Dictionary<long, long> _estBytes = new();   // Steam 下载中不更新 BytesDownloaded，这里按网络增量自己累计
    private readonly DispatcherTimer _timer;
    private List<HostProbe> _probes = new();

    private long _peakSpeed;
    private long _sessionBytes;
    private DateTime _lastTick = DateTime.Now;
    private bool _hadTasks;
    private bool _busy;
    private bool _restoredForThisRun;

    /// <summary>近 15 秒的瞬时速度样本：ETA 用平均值，免得被一秒的抖动带跑。</summary>
    private readonly Queue<long> _speedWindow = new();
    private const int SPEED_WINDOW = 15;

    public DownloadsPage()
    {
        InitializeComponent();

        // 「已完成」区块：纯代码控件，挂在内容栈末尾，不动既有 XAML
        try
        {
            if (Content is ScrollViewer sv && sv.Content is StackPanel host)
                host.Children.Add(new CompletedPanel());
        }
        catch { }
        TaskList.ItemsSource = _tasks;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { _timer.Start(); RefreshSpeedLog(); };
        Unloaded += (_, _) => { _timer.Stop(); KeepAwake.Disable(); };

        AutoRestoreCheck.IsChecked = App.Settings.Data.AutoRestoreHosts;
        KeepAwakeCheck.IsChecked = App.Settings.Data.KeepAwake;
        PowerCombo.SelectedIndex = App.Settings.Data.PowerAction switch
        {
            "Shutdown" => 1,
            "Sleep" => 2,
            "Hibernate" => 3,
            _ => 0
        };

        ApplyTheme();
        UpdateHostsBadge();
    }

    public void ApplyTheme()
    {
        // 统计卡背景跟随主题由 DynamicResource 处理，这里只刷新运行期状态
        UpdateHostsBadge();
    }

    public void Refresh()
    {
        _all.Clear();
        _all.AddRange(LibraryService.LoadAll());
        RebuildTasks();
        UpdateHostsBadge();
    }

    private void RebuildTasks()
    {
        _tasks.Clear();
            foreach (var g in _all.Where(g => g.IsActivelyDownloading && IsRealTask(g))) _tasks.Add(g);

        EmptyTasks.Visibility = _tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TaskCountText.Text = _tasks.Count == 0 ? "" : $"{_tasks.Count} 个";
    }

    private void Tick()
    {
        var now = DateTime.Now;
        var dt = Math.Max(0.2, (now - _lastTick).TotalSeconds);
        _lastTick = now;

        LibraryService.RefreshDownloadProgress(_all);

        long diskSpeed = 0;   // 真实落盘（按 downloading 目录大小变化算）
        long approxWrite = 0; // downloading 目录只在收尾时才有量，多数时间增量是 0

        foreach (var g in _tasks)
        {
            var bytes = g.BytesDownloaded;
            if (_lastBytes.TryGetValue(g.AppId, out var prev) && bytes >= prev)
            {
                var delta = bytes - prev;
                // 单次跳变过大说明是状态翻转（比如刚好下完），不是真实速度
                if (delta < 400L * 1024 * 1024)
                {
                    var speed = (long)(delta / dt);
                    g.SpeedBytes = speed;
                    approxWrite += delta;   // Steam 基本是「下一块写一块」，下载增量可当作写入量近似
                    // 清单里的 BytesDownloaded 在整个下载过程中一直是 0（Steam 只在校验/收尾时写），
                    // 所以任务行会一直停在「0 B / 4.9 GB、0%」。这里把网络增量累计起来补上。
                    _estBytes.TryGetValue(g.AppId, out var est);
                    est += delta;
                    _estBytes[g.AppId] = est;
                    if (bytes == 0 && est > 0) g.BytesDownloaded = est;
                }
            }
            _lastBytes[g.AppId] = bytes;

            var dl = Path.Combine(g.LibraryRoot, "steamapps", "downloading", g.AppId.ToString());
            long size = 0;
            if (Directory.Exists(dl))
            {
                try { size = new DirectoryInfo(dl).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
                catch { /* 正在写入的文件可能被占用 */ }
            }
            if (_lastDisk.TryGetValue(g.AppId, out var prevDisk) && size >= prevDisk)
                diskSpeed += (long)((size - prevDisk) / dt);
            _lastDisk[g.AppId] = size;
        }

        var (netRx, _) = NetMeter.Sample("downloads");
        var busy = _tasks.Count > 0;
        var totalSpeed = busy ? (long)netRx : 0;

        SpeedValue.Text = Format.Speed(totalSpeed);
        // downloading 目录通常在下载结束才成形，所以真实落盘常年是 0；
        // 退回用已下载字节的增量近似，并在数字前加「≈」表明是近似值。
        if (diskSpeed > 0) DiskValue.Text = Format.Speed(diskSpeed);
        else if (busy && approxWrite > 0) DiskValue.Text = "≈" + Format.Speed(approxWrite);
        // 两个本地来源都拿不到时（Steam 下载中不更新 BytesDownloaded / 缓存目录也是空的），
        // 用网络接收速度近似写入速度 —— Steam 边下边写，实测两者几乎相同（8.8 vs 10.5 MB/s）。
        else if (busy && totalSpeed > 0) DiskValue.Text = "≈" + Format.Speed(totalSpeed);
        else DiskValue.Text = "—";
        if (busy) _sessionBytes += (long)(totalSpeed * dt);
        if (busy && totalSpeed > 0) DownloadSpeedLog.Add(totalSpeed);   // 下载中采样（内部 30 秒节流）
        DoneValue.Text = Format.Bytes(_sessionBytes);

        if (totalSpeed > _peakSpeed) _peakSpeed = totalSpeed;
        SpeedPeak.Text = $"峰值 {Format.Speed(_peakSpeed)} · 系统接收";

        var queued = _all.Count(g => (g.StateFlags & 8) != 0);
        TaskValue.Text = $"{_tasks.Count} 个";
        TaskHint.Text = $"排队中 {queued} 个";

        var remaining = _tasks.Sum(g => Math.Max(0, g.BytesToDownload - g.BytesDownloaded));

        // 近 15 秒平均速度：瞬时速度一秒一跳，ETA 用平均值才不闪。
        if (busy)
        {
            _speedWindow.Enqueue(totalSpeed);
            while (_speedWindow.Count > SPEED_WINDOW) _speedWindow.Dequeue();
        }
        else _speedWindow.Clear();
        var avgSpeed = _speedWindow.Count == 0 ? 0L : (long)_speedWindow.Average();

        var netDown = busy && NetGuard.State != NetState.Online && NetGuard.State != NetState.Unknown;
        if (netDown)
        {
            EtaText.Text = $"还剩 {Format.Bytes(remaining)} · 网络断了，进度先冻着";
            EtaDoneText.Text = "Steam 不会丢任务，网一回来自己接着下。";
        }
        else if (busy && remaining > 0 && avgSpeed > 0)
        {
            var span = TimeSpan.FromSeconds(remaining / (double)avgSpeed);
            EtaText.Text = $"还剩 {Format.Bytes(remaining)} · 平均 {Format.Speed(avgSpeed)}";
            EtaDoneText.Text = $"预计 {Format.Clock(DateTime.Now + span)} 完成 · 还需 {Format.Duration(span)}";
        }
        else if (busy && remaining > 0)
        {
            EtaText.Text = $"还剩 {Format.Bytes(remaining)} · 速度还没起来";
            EtaDoneText.Text = "";
        }
        else
        {
            EtaText.Text = "—";
            EtaDoneText.Text = "";
        }

        if (_tasks.Count > 0) _hadTasks = true;

        if (App.Settings.Data.KeepAwake && _tasks.Count > 0) KeepAwake.Enable();
        else KeepAwake.Disable();

        if (_hadTasks && _tasks.Count == 0)
        {
            _hadTasks = false;
            OnAllDownloadsDone();
        }
    }

    private async void OnAllDownloadsDone()
    {
        if (App.Settings.Data.AutoRestoreHosts && HostsService.HasBlock() && !_restoredForThisRun)
        {
            _restoredForThisRun = true;
            var ok = await Task.Run(() => HostsService.RunElevated("restore", Array.Empty<string>()));
            if (ok == 0)
            {
                App.Settings.Data.HostsApplied = false;
                App.Settings.Save();
                UpdateHostsBadge();
                HostsNotice.Visibility = Visibility.Visible;
                HostsNotice.Text = "下载已全部完成，已自动还原原 Hosts。若浏览器里 B 站等页面仍显示英文/国际版，Ctrl+F5 强刷一次即可。";
                Notifications.Add("下载完成", "队列已清空，Hosts 已自动还原。", "ok");
            }
        }

        var action = App.Settings.Data.PowerAction;
        if (action is "Shutdown" or "Sleep" or "Hibernate")
        {
            var label = action switch { "Shutdown" => "关机", "Sleep" => "睡眠", _ => "休眠" };
            Notifications.Add("下载完成", $"全部下载完成，30 秒后{label}（弹窗可取消）。", "warn");
            var win = new CountdownWindow(action) { Owner = Window.GetWindow(this) };
            if (win.ShowDialog() == true) PowerService.Execute(action);
        }
    }

    // ───────────── 交互 ─────────────
    private void RefreshSpeedLog()
    {
        try { if (SpeedLogBox != null) SpeedLogBox.Text = DownloadSpeedLog.Report(); } catch { }
    }

    private void SpeedLog_Click(object sender, RoutedEventArgs e)
    {
        try { SpeedLogBox.Text = DownloadSpeedLog.Report(); }
        catch (Exception ex) { SpeedLogBox.Text = "读取失败：" + ex.Message; }
    }

    private void SpeedLogClear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            DownloadSpeedLog.Clear();
            SpeedLogBox.Text = "已清空。下次下载时会重新采样。";
            Toast.Show("下载速度记录已清空", "ok", 4000);
        }
        catch { }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();



    private void KeepAwake_Changed(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.KeepAwake = KeepAwakeCheck.IsChecked == true;
        App.Settings.Save();
        if (!App.Settings.Data.KeepAwake) KeepAwake.Disable();
    }

    private void IdleMode_Click(object sender, RoutedEventArgs e)
    {
        KeepAwakeCheck.IsChecked = true;
        App.Settings.Data.KeepAwake = true;

        if (PowerCombo.SelectedIndex == 0)
        {
            PowerCombo.SelectedIndex = 2;   // 睡眠
            App.Settings.Data.PowerAction = "Sleep";
        }
        App.Settings.Save();

        var dimmed = Brightness.TrySet(10);
        KeepAwakeHint.Text = dimmed
            ? "已进入挂机模式：亮度调到 10%，屏幕不熄灭，全部下完后按上面选的动作执行。"
            : "已进入挂机模式：屏幕保持常亮。这台机器的屏幕亮度接口用不了（台式机 / 外接屏常见），亮度要手动调。";
        Notifications.Add("挂机下载", KeepAwakeHint.Text, "info");
    }


    private async void Repair_Click(object sender, RoutedEventArgs e) => await RunRepairAsync(true);

    private async void Recheck_Click(object sender, RoutedEventArgs e) => await RunRepairAsync(false);

    private async Task RunRepairAsync(bool apply)
    {
        if (_busy) return;
        _busy = true;
        BtnRepair.IsEnabled = BtnRestore.IsEnabled = BtnRecheck.IsEnabled = false;
        HostsProgress.Text = "开始探测…";
        ProbeList.ItemsSource = null;

        try
        {
            var progress = new Progress<string>(s => HostsProgress.Text = s);
            _probes = await CdnProbe.RunAsync(progress);
            ProbeList.ItemsSource = _probes;

            var changes = _probes.Where(p => p.PinTo != null).ToList();
            HostsProgress.Text = changes.Count == 0
                ? $"探测完成：{_probes.Count} 个域名全部健康，不需要改 Hosts。"
                : $"探测完成：{changes.Count} 个域名需要处理。";

            if (!apply || changes.Count == 0) return;

            var lines = changes.Select(p => $"{p.PinTo} {p.Host}").ToList();
            var preview = string.Join("\n", lines.Take(12));
            var more = lines.Count > 12 ? $"\n… 还有 {lines.Count - 12} 条" : "";
            var confirm = MessageBox.Show(
                $"将要写入以下映射（会自动备份原 Hosts，可一键还原）：\n\n{preview}{more}\n\n继续？",
                "写入 Hosts", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            var code = await Task.Run(() => HostsService.RunElevated("apply", lines));
            if (code == 0)
            {
                App.Settings.Data.HostsApplied = true;
                App.Settings.Save();
                _restoredForThisRun = false;
                UpdateHostsBadge();
                HostsNotice.Visibility = Visibility.Visible;
                HostsNotice.Text = "已写入并刷新 DNS。Steam 需要重启才会重新选路：完全退出 Steam 再打开。\n" +
                                   "注意：Watt Toolkit 等工具重写 hosts 时会把这段冲掉，回来后重新点一次「一键探测并修复」即可。";
                Notifications.Add("Hosts 已修复", $"写入 {lines.Count} 条映射，涉及 {changes.Count} 个 CDN 域名。重启 Steam 后生效。", "ok");

                if (MessageBox.Show("已写入并刷新 DNS。\n\n需要重启 Steam 才会重新选路，现在重启吗？", "重启 Steam",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    await AccountService.ShutdownSteamAsync();
                    AccountService.StartSteam();
                    Toast.Show("已重启 Steam", "ok");
                }
            }
            else
            {
                var hint = code == -1
                    ? "（没拿到 UAC 结果：可能被取消，或被安全软件拦住）"
                    : $"（退出码 {code}）";
                MessageBox.Show(
                    "写入失败" + hint + "。\n\n" +
                    "可以试试：\n" +
                    "· 关掉杀毒 / 安全软件的「系统加固」再点一次\n" +
                    "· 或者在「设置 → 数据与关于 → 以管理员身份重启」后用管理员版再点一次",
                    "失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            HostsProgress.Text = "探测失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
            BtnRepair.IsEnabled = BtnRestore.IsEnabled = BtnRecheck.IsEnabled = true;
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (!HostsService.HasBlock())
        {
            MessageBox.Show("当前 Hosts 里没有本程序写入的段，无需还原。", "还原 Hosts",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var code = await Task.Run(() => HostsService.RunElevated("restore", Array.Empty<string>()));
        if (code == 0)
        {
            App.Settings.Data.HostsApplied = false;
            App.Settings.Save();
            UpdateHostsBadge();
            HostsNotice.Visibility = Visibility.Visible;
            HostsNotice.Text = "已还原。若浏览器里 B 站 / 其它站点显示成英文或国际版，Ctrl+F5 强刷一次即可（那是站点按 IP 地区挑语言，不是 hosts 残留）。";
            Notifications.Add("Hosts 已还原", "已删除本程序写入的映射并刷新 DNS。", "warn");
        }
        else MessageBox.Show("还原失败（UAC 被取消）。", "还原 Hosts", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void AutoRestore_Changed(object sender, RoutedEventArgs e)
    {
        App.Settings.Data.AutoRestoreHosts = AutoRestoreCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void Power_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        App.Settings.Data.PowerAction = PowerCombo.SelectedIndex switch
        {
            1 => "Shutdown",
            2 => "Sleep",
            3 => "Hibernate",
            _ => "None"
        };
        App.Settings.Save();
    }

    private void UpdateHostsBadge()
    {
        var applied = HostsService.HasBlock();
        HostsBadgeText.Text = applied ? "已修复" : "未修复";
        HostsBadgeText.Foreground = applied
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : (System.Windows.Media.Brush)FindResource("TextSecondary");
        BtnRestore.IsEnabled = applied;
        AutoRestoreCheck.IsChecked = App.Settings.Data.AutoRestoreHosts;
    }

    /// <summary>
    /// 排除掉被误当成下载项的条目：Steam 自己的错误对话框、以及名字就是 "Steam" 的空壳，
    /// 它们会以 0% / 19.2MB / 0MB/秒 的形式混进队列（截图里那条「Steam 错误」就是）。
    /// </summary>
    private static bool IsRealTask(GameEntry g)
    {
        var n = (g.Name ?? "").Trim();
        if (n.Length == 0) return false;
        if (n.Contains("错误")) return false;
        if (n.Contains("Error", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(n, "Steam", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
