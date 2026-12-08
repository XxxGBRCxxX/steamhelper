using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>
/// 性能监视（9.7.1，版式参考 Windows 任务管理器的「性能」页）。
///
/// 左边一列卡片（CPU / 内存 / 磁盘 / 网络 / GPU），点哪张右边就看哪张的详情与曲线。
/// 数据全部取自系统自身：GetSystemTimes、GlobalMemoryStatusEx、GetPerformanceInfo、
/// NetworkInterface、注册表里的 CPU 型号与显卡信息。不联网、不装第三方库，
/// 也刻意不用 PerformanceCounter —— 精简系统上那套计数器库常常是缺的，一调就抛异常。
///
/// 拿不到的一定照实说：GPU 使用率要动性能计数器，这里不取，就写「本工具不读」；
/// 磁盘只报容量，不冒充「活动时间」。
/// </summary>
public class PerfPage : UserControl, IRefreshable
{
    private const int Points = 60;

    private enum Kind { Cpu, Mem, Disk, Net, Gpu }

    private static readonly (Kind kind, string title, string glyph, string subtitle)[] Cards =
    {
        (Kind.Cpu,  "CPU",  "\uE950", "处理器"),
        (Kind.Mem,  "内存", "\uE964", "物理内存"),
        (Kind.Disk, "磁盘", "\uEDA2", "本地磁盘"),
        (Kind.Net,  "网络", "\uE968", "网卡"),
        (Kind.Gpu,  "GPU",  "\uE7F4", "图形处理器"),
    };

    private readonly StackPanel _cards = new();
    private readonly StackPanel _detail = new();
    private readonly TextBlock _detailTitle = new();
    private readonly TextBlock _detailName = new();
    private readonly Canvas _chart = new();
    private readonly Polyline _chartLine = new();
    private readonly TextBlock _chartTop = new();
    private readonly TextBlock _chartBottom = new();
    private readonly StackPanel _facts = new();
    private readonly DispatcherTimer _timer;

    private readonly Dictionary<Kind, (Border card, TextBlock value, TextBlock sub, Polyline spark)> _ui = new();
    private Kind _selected = Kind.Cpu;

    private readonly List<double> _cpuHistory = new();
    private readonly List<double> _memHistory = new();
    private readonly List<double> _netHistory = new();

    private ulong _prevIdle, _prevKernel, _prevUser;
    private long _prevRecv, _prevSent;
    private bool _hasBaseline;

    private string _cpuName = "";
    private int _coreCount, _logicalCount;
    private long _l1, _l2, _l3;
    private uint _baseMhz;
    private string _gpuName = "", _gpuMem = "", _gpuDriver = "";

    public PerfPage()
    {
        var root = new Grid { Margin = new Thickness(0, 4, 10, 10) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(292) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左：卡片列表
        var leftScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _cards.Margin = new Thickness(0, 0, 12, 0);
        leftScroll.Content = _cards;
        Grid.SetColumn(leftScroll, 0);
        root.Children.Add(leftScroll);

        foreach (var c in Cards) _cards.Children.Add(BuildCard(c.kind, c.title, c.glyph, c.subtitle));

        // 右：详情
        var right = new Border
        {
            Style = Application.Current.TryFindResource("Card") as Style,
            Padding = new Thickness(18, 14, 18, 16)
        };
        var detailScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var detailRoot = new StackPanel();

        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 4) };
        _detailTitle.FontSize = 26;
        _detailTitle.FontWeight = FontWeights.SemiBold;
        _detailTitle.Foreground = Res("TextPrimary");
        head.Children.Add(_detailTitle);
        _detailName.FontSize = 15;
        _detailName.Foreground = Res("TextPrimary");
        _detailName.Margin = new Thickness(22, 8, 0, 0);
        DockPanel.SetDock(_detailName, Dock.Right);
        head.Children.Add(_detailName);
        detailRoot.Children.Add(head);

        _chartTop.FontSize = 11;
        _chartTop.Foreground = Res("TextSecondary");
        _chartTop.Margin = new Thickness(0, 6, 0, 4);
        detailRoot.Children.Add(_chartTop);

        var chartBox = new Grid { Height = 190, Margin = new Thickness(0, 0, 0, 4) };
        _chart.Background = Brushes.Transparent;
        _chart.ClipToBounds = true;
        _chartLine.Stroke = Res("AccentBrush");
        _chartLine.StrokeThickness = 1.6;
        _chartLine.StrokeLineJoin = PenLineJoin.Round;
        _chart.Children.Add(_chartLine);
        _chart.SizeChanged += (_, _) => DrawChart();
        chartBox.Children.Add(_chart);
        detailRoot.Children.Add(chartBox);

        _chartBottom.FontSize = 11;
        _chartBottom.Foreground = Res("TextSecondary");
        _chartBottom.Text = "60 秒前　　　　　　　　　　　　　　　　　　　　　　　　　　　　　　　　　现在";
        detailRoot.Children.Add(_chartBottom);

        _facts.Margin = new Thickness(0, 12, 0, 0);
        detailRoot.Children.Add(_facts);

        detailScroll.Content = detailRoot;
        right.Child = detailScroll;
        Grid.SetColumn(right, 1);
        root.Children.Add(right);

        Content = root;

        LoadCpuInfo();
        LoadGpuInfo();
        Select(Kind.Cpu);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Sample();
        Loaded += (_, _) => { _hasBaseline = false; Sample(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Refresh() => Sample();

    // ── 左侧卡片 ─────────────────────────────────────────────────────────

    private Border BuildCard(Kind kind, string title, string glyph, string subtitle)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Res("HoverBg"),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 小图标块 + 迷你曲线
        var icoBox = new Grid { Width = 48, Height = 48, Margin = new Thickness(0, 2, 8, 0) };
        var icoBg = new Border { CornerRadius = new CornerRadius(8), Background = Res("CardBg"), BorderBrush = Res("BorderSoft"), BorderThickness = new Thickness(1) };
        icoBox.Children.Add(icoBg);
        var spark = new Polyline { Stroke = Res("AccentBrush"), StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round };
        var sparkCanvas = new Canvas { Width = 44, Height = 40, Margin = new Thickness(2, 4, 2, 4), ClipToBounds = true };
        sparkCanvas.Children.Add(spark);
        icoBox.Children.Add(sparkCanvas);
        Grid.SetColumn(icoBox, 0);
        grid.Children.Add(icoBox);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        var value = new TextBlock { Text = "—", FontSize = 13, Foreground = Res("TextPrimary"), Margin = new Thickness(0, 1, 0, 0) };
        var sub = new TextBlock { Text = subtitle, FontSize = 10.5, Foreground = Res("TextSecondary") };
        text.Children.Add(value);
        text.Children.Add(sub);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        border.Child = grid;
        border.MouseLeftButtonUp += (_, _) => Select(kind);
        _ui[kind] = (border, value, sub, spark);

        border.Tag = glyph;
        return border;
    }

    private void Select(Kind kind)
    {
        _selected = kind;
        foreach (var kv in _ui)
        {
            kv.Value.card.Background = kv.Key == kind ? Res("SelectedBg") : Res("HoverBg");
            kv.Value.card.BorderBrush = kv.Key == kind ? Res("AccentBrush") : Brushes.Transparent;
            kv.Value.card.BorderThickness = new Thickness(1);
        }

        var meta = Cards.First(c => c.kind == kind);
        _detailTitle.Text = meta.title;
        RenderDetail();
    }

    // ── 采样 ────────────────────────────────────────────────────────────

    private void Sample()
    {
        double cpuPct = 0;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var i = ToU64(idle); var k = ToU64(kernel); var u = ToU64(user);
            if (_hasBaseline && k + u > _prevKernel + _prevUser)
            {
                var dIdle = (double)(i - _prevIdle);
                var dTotal = (double)((k - _prevKernel) + (u - _prevUser));
                cpuPct = dTotal <= 0 ? 0 : Math.Clamp((dTotal - dIdle) / dTotal * 100.0, 0, 100);
                Push(_cpuHistory, cpuPct);
            }
            _prevIdle = i; _prevKernel = k; _prevUser = u;
        }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        double memPct = 0;
        if (GlobalMemoryStatusEx(ref mem))
        {
            memPct = mem.dwMemoryLoad;
            Push(_memHistory, memPct);
        }

        long recv = 0, sent = 0;
        foreach (var nic in SafeNics())
        {
            var st = nic.GetIPStatistics();
            recv += st.BytesReceived;
            sent += st.BytesSent;
        }
        double downKb = 0, upKb = 0;
        if (_hasBaseline && recv >= _prevRecv && sent >= _prevSent)
        {
            downKb = (recv - _prevRecv) / 1024.0;
            upKb = (sent - _prevSent) / 1024.0;
            Push(_netHistory, downKb + upKb);
        }
        _prevRecv = recv; _prevSent = sent;
        _hasBaseline = true;

        // 左卡片数值
        SetCard(Kind.Cpu, cpuPct.ToString("0") + "%", _cpuName.Length > 0 ? Shorten(_cpuName, 28) : "处理器占用");
        SetCard(Kind.Mem, UsedGb(mem).ToString("0.0") + " / " + TotalGb(mem).ToString("0") + " GB",
            TotalGb(mem) > 0 ? memPct.ToString("0") + "% 已用" : "读不到");
        var disk = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).ToList();
        SetCard(Kind.Disk, disk.Count + " 个分区",
            disk.Count > 0 ? SumUsed(disk).ToString("0.0") + " / " + SumTotal(disk).ToString("0") + " GB" : "读不到");
        SetCard(Kind.Net, NetRateText(downKb, upKb), SafeNics().Count + " 张网卡在跑");
        SetCard(Kind.Gpu, _gpuName.Length > 0 ? Shorten(_gpuName, 26) : "读不到", _gpuMem);

        DrawSpark(Kind.Cpu, _cpuHistory, 100);
        DrawSpark(Kind.Mem, _memHistory, 100);
        DrawSpark(Kind.Net, _netHistory, Math.Max(64, _netHistory.Count > 0 ? _netHistory.Max() : 64));

        RenderDetail();
    }

    private void SetCard(Kind kind, string value, string sub)
    {
        if (!_ui.TryGetValue(kind, out var u)) return;
        u.value.Text = value;
        u.sub.Text = sub;
    }

    // ── 右侧详情 ─────────────────────────────────────────────────────────

    private void RenderDetail()
    {
        switch (_selected)
        {
            case Kind.Cpu: RenderCpu(); break;
            case Kind.Mem: RenderMem(); break;
            case Kind.Disk: RenderDisk(); break;
            case Kind.Net: RenderNet(); break;
            case Kind.Gpu: RenderGpu(); break;
        }
    }

    private void RenderCpu()
    {
        _detailName.Text = _cpuName;
        _chartTop.Text = "利用率";
        _chartTop.Visibility = Visibility.Visible;
        _chart.Visibility = Visibility.Visible;
        _chartBottom.Visibility = Visibility.Visible;
        DrawChart(_cpuHistory, 100);

        var pct = _cpuHistory.Count > 0 ? _cpuHistory[^1] : 0;
        var curMhz = CurrentMhz();
        _facts.Children.Clear();
        AddFactRow("利用率", pct.ToString("0") + "%");
        AddFactRow("速度", (curMhz > 0 ? (curMhz / 1000.0).ToString("0.00") + " GHz" : "—") +
                           (_baseMhz > 0 ? "（基准 " + (_baseMhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz）" : ""));
        AddFactRow("内核", _coreCount + "　　逻辑处理器：" + _logicalCount);
        AddFactRow("缓存", "L1 " + Mb(_l1) + "　L2 " + Mb(_l2) + "　L3 " + Mb(_l3));
        AddFactRow("已运行", Runtime());
        if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
        {
            AddFactRow("进程 / 线程 / 句柄", pi.ProcessCount + " / " + pi.ThreadCount + " / " + pi.HandleCount);
        }
        else
        {
            AddFactRow("进程 / 线程 / 句柄", "读不到（系统没给 GetPerformanceInfo 返回值）");
        }
    }

    private void RenderMem()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        _detailName.Text = "物理内存";
        _chartTop.Text = "占用率";
        _chartTop.Visibility = Visibility.Visible;
        _chart.Visibility = Visibility.Visible;
        _chartBottom.Visibility = Visibility.Visible;
        DrawChart(_memHistory, 100);

        _facts.Children.Clear();
        AddFactRow("总量", TotalGb(mem).ToString("0.0") + " GB");
        AddFactRow("已用", UsedGb(mem).ToString("0.0") + " GB（" + mem.dwMemoryLoad + "%）");
        AddFactRow("可用", (mem.ullAvailPhys / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
        if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
        {
            var page = (ulong)pi.PageSize == 0 ? 4096UL : (ulong)pi.PageSize;
            AddFactRow("已缓存", (((ulong)pi.SystemCache * page) / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
            AddFactRow("已提交", ((ulong)pi.CommitTotal * page / 1024.0 / 1024 / 1024).ToString("0.0") + " GB / 上限 "
                                  + ((ulong)pi.CommitLimit * page / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
        }
        AddFactRow("分页文件", "由 Windows 管理（本工具不改）");
    }

    private void RenderDisk()
    {
        _detailName.Text = "本地磁盘";
        _chartTop.Visibility = Visibility.Collapsed;
        _chart.Visibility = Visibility.Collapsed;
        _chartBottom.Visibility = Visibility.Collapsed;

        _facts.Children.Clear();
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady).ToList();
        if (drives.Count == 0)
        {
            AddFactRow("磁盘", "一台都没读到。");
            return;
        }
        foreach (var d in drives)
        {
            var total = d.TotalSize / 1024.0 / 1024 / 1024;
            var free = d.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            var used = total - free;
            var pct = total <= 0 ? 0 : used / total * 100;

            var line = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            line.Children.Add(new TextBlock
            {
                Text = d.Name.TrimEnd('\\') + "　" + (string.IsNullOrWhiteSpace(d.VolumeLabel) ? "本地磁盘" : d.VolumeLabel)
                       + "　" + d.DriveFormat,
                FontSize = 12.5,
                Foreground = Res("TextPrimary")
            });
            var bar = new Grid { Height = 6, Margin = new Thickness(0, 6, 0, 4) };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Res("HoverBg") });
            bar.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = pct > 90 ? Res("DangerBrush") : Res("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(4, 240 * Math.Clamp(pct, 0, 100) / 100)
            });
            line.Children.Add(bar);
            line.Children.Add(new TextBlock
            {
                Text = UsedGbText(used) + " / " + total.ToString("0") + " GB　剩余 " + free.ToString("0") + " GB　" + pct.ToString("0") + "%",
                FontSize = 11,
                Foreground = Res("TextSecondary")
            });
            _facts.Children.Add(line);
        }
        AddFactRow("说明", "这里只报容量占用。读写速率与「活动时间」要挂性能计数器，本工具不长期占着它。");
    }

    private void RenderNet()
    {
        _detailName.Text = SafeNics().Count + " 张网卡";
        _chartTop.Text = "每秒收发合计";
        _chartTop.Visibility = Visibility.Visible;
        _chart.Visibility = Visibility.Visible;
        _chartBottom.Visibility = Visibility.Visible;
        DrawChart(_netHistory, Math.Max(64, _netHistory.Count > 0 ? _netHistory.Max() : 64));

        _facts.Children.Clear();
        foreach (var nic in SafeNics())
        {
            var st = nic.GetIPStatistics();
            var speed = nic.Speed > 0 ? (nic.Speed / 1_000_000.0).ToString("0") + " Mbps" : "速度未知";
            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            block.Children.Add(new TextBlock
            {
                Text = nic.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("TextPrimary"),
                TextWrapping = TextWrapping.Wrap
            });
            block.Children.Add(new TextBlock
            {
                Text = nic.NetworkInterfaceType + "　" + speed,
                FontSize = 11,
                Foreground = Res("TextSecondary")
            });
            block.Children.Add(new TextBlock
            {
                Text = "累计 ↓ " + SizeText(st.BytesReceived) + "　↑ " + SizeText(st.BytesSent),
                FontSize = 11,
                Foreground = Res("TextSecondary")
            });
            _facts.Children.Add(block);
        }
        if (!_hasBaseline) AddFactRow("提示", "刚打开页面，下一秒开始算速率。");
    }

    private void RenderGpu()
    {
        _detailName.Text = _gpuName.Length > 0 ? _gpuName : "读不到";
        _chartTop.Visibility = Visibility.Collapsed;
        _chart.Visibility = Visibility.Collapsed;
        _chartBottom.Visibility = Visibility.Collapsed;

        _facts.Children.Clear();
        if (_gpuName.Length == 0)
        {
            AddFactRow("显卡", "注册表里没读到显卡描述。可能是精简系统或驱动没装好。");
            return;
        }
        AddFactRow("显卡", _gpuName);
        AddFactRow("专用显存", _gpuMem.Length > 0 ? _gpuMem : "读不到（核显没有专用显存，吃的是系统内存）");
        if (_gpuDriver.Length > 0) AddFactRow("驱动版本", _gpuDriver);
        AddFactRow("使用率", "本工具不读：GPU 使用率要挂性能计数器（\\GPU Engine），不在这里长期开着它。");
    }

    private void AddFactRow(string key, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var k = new TextBlock { Text = key, FontSize = 11.5, Foreground = Res("TextSecondary"), TextWrapping = TextWrapping.Wrap };
        var v = new TextBlock { Text = value, FontSize = 11.5, Foreground = Res("TextPrimary"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        row.Children.Add(k);
        row.Children.Add(v);
        _facts.Children.Add(row);
    }

    // ── 曲线 ────────────────────────────────────────────────────────────

    private void DrawChart() => DrawChart(_selected switch
    {
        Kind.Cpu => _cpuHistory,
        Kind.Mem => _memHistory,
        Kind.Net => _netHistory,
        _ => new List<double>()
    }, _selected switch
    {
        Kind.Cpu => 100,
        Kind.Mem => 100,
        _ => Math.Max(64, _netHistory.Count > 0 ? _netHistory.Max() : 64)
    });

    private void DrawChart(List<double> data, double max)
    {
        var w = _chart.ActualWidth;
        var h = _chart.ActualHeight;
        _chartLine.Points = new PointCollection();
        if (w <= 1 || h <= 1 || data.Count == 0) return;
        if (max <= 0) max = 1;

        // 网格线（4 条），每次重画前先清掉旧的
        for (var i = _chart.Children.Count - 1; i >= 0; i--)
            if (_chart.Children[i] is Line) _chart.Children.RemoveAt(i);
        for (var i = 0; i <= 4; i++)
        {
            var y = h * i / 4;
            _chart.Children.Insert(0, new Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y,
                Stroke = Res("BorderSoft"), StrokeThickness = 0.8
            });
        }

        var pts = new PointCollection();
        var step = w / (Points - 1);
        var start = Points - data.Count;
        for (var i = 0; i < data.Count; i++)
        {
            var x = (start + i) * step;
            var y = h - Math.Clamp(data[i] / max, 0, 1) * (h - 6) - 3;
            pts.Add(new Point(x, y));
        }
        _chartLine.Points = pts;
    }

    private void DrawSpark(Kind kind, List<double> data, double max)
    {
        if (!_ui.TryGetValue(kind, out var u)) return;
        var parent = u.spark.Parent as Canvas;
        var w = parent?.ActualWidth ?? 44;
        var h = parent?.ActualHeight ?? 40;
        if (w <= 1 || h <= 1 || data.Count == 0 || max <= 0) return;

        var pts = new PointCollection();
        var step = w / (Points - 1);
        var start = Points - data.Count;
        for (var i = 0; i < data.Count; i++)
        {
            var x = (start + i) * step;
            var y = h - Math.Clamp(data[i] / max, 0, 1) * (h - 4) - 2;
            pts.Add(new Point(x, y));
        }
        u.spark.Points = pts;
    }

    /// <summary>
    /// 把这一页会显示的东西原样打一份出来（给 `--perf-dump` 用）：
    /// 不开窗口也能核对读数是不是真的，比截图省事，也不受 UAC 桌面隔离影响。
    /// </summary>
    public static string DumpInfo()
    {
        var sb = new StringBuilder();
        sb.AppendLine("== CPU ==");
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = (key?.GetValue("ProcessorNameString") as string ?? "").Trim();
            var baseMhz = key?.GetValue("~MHz") is int mhz ? (uint)mhz : 0;
            sb.AppendLine("型号: " + (name.Length > 0 ? name : "读不到"));
            sb.AppendLine("基准: " + (baseMhz > 0 ? (baseMhz / 1000.0).ToString("0.00") + " GHz" : "读不到"));
        }
        catch (Exception ex) { sb.AppendLine("型号: 读不到（" + ex.Message + "）"); }

        var (cores, l1, l2, l3) = ProcessorInfo.Query();
        sb.AppendLine("物理核: " + cores + "　逻辑处理器: " + Environment.ProcessorCount);
        sb.AppendLine("缓存: L1 " + Mb(l1) + "　L2 " + Mb(l2) + "　L3 " + Mb(l3));
        var cur = CurrentMhz();
        sb.AppendLine("当前频率: " + (cur > 0 ? cur + " MHz" : "读不到"));
        sb.AppendLine("已运行: " + Runtime());

        if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
            sb.AppendLine("进程/线程/句柄: " + pi.ProcessCount + " / " + pi.ThreadCount + " / " + pi.HandleCount);
        else sb.AppendLine("进程/线程/句柄: 读不到");

        sb.AppendLine();
        sb.AppendLine("== 内存 ==");
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            sb.AppendLine("总量: " + TotalGb(mem).ToString("0.0") + " GB　已用: " + UsedGb(mem).ToString("0.0") + " GB（" + mem.dwMemoryLoad + "%）");
            if (GetPerformanceInfo(out var pi2, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
            {
                var page = (ulong)pi2.PageSize == 0 ? 4096UL : (ulong)pi2.PageSize;
                sb.AppendLine("已缓存: " + (((ulong)pi2.SystemCache * page) / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
            }
        }
        else sb.AppendLine("读不到");

        sb.AppendLine();
        sb.AppendLine("== 磁盘 ==");
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                var total = d.TotalSize / 1024.0 / 1024 / 1024;
                var free = d.AvailableFreeSpace / 1024.0 / 1024 / 1024;
                sb.AppendLine(d.Name.TrimEnd('\\') + " [" + d.DriveType + "] " + d.DriveFormat + "　"
                              + (total - free).ToString("0.0") + " / " + total.ToString("0") + " GB　剩余 " + free.ToString("0") + " GB");
            }
        }
        catch (Exception ex) { sb.AppendLine("读不到（" + ex.Message + "）"); }

        sb.AppendLine();
        sb.AppendLine("== 网络 ==");
        foreach (var nic in SafeNics())
        {
            var st = nic.GetIPStatistics();
            sb.AppendLine(nic.Name + "　" + nic.NetworkInterfaceType + "　" + (nic.Speed > 0 ? (nic.Speed / 1_000_000) + " Mbps" : "速度未知")
                          + "　累计 ↓ " + SizeText(st.BytesReceived) + " ↑ " + SizeText(st.BytesSent));
        }

        sb.AppendLine();
        sb.AppendLine("== GPU ==");
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
            if (key != null)
            {
                sb.AppendLine("显卡: " + ((key.GetValue("DriverDesc") as string ?? "").Trim() is { Length: > 0 } g ? g : "读不到"));
                sb.AppendLine("驱动: " + (key.GetValue("DriverVersion") as string ?? "读不到"));
                var m = key.GetValue("HardwareInformation.qwMemorySize");
                var bytes = m is long q ? q : m is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0) : 0L;
                sb.AppendLine("显存: " + (bytes > 0 ? (bytes / 1024.0 / 1024 / 1024).ToString("0.0") + " GB" : "读不到（核显没有专用显存，吃的是系统内存）"));
            }
            else sb.AppendLine("显卡: 读不到");
        }
        catch (Exception ex) { sb.AppendLine("显卡: 读不到（" + ex.Message + "）"); }

        return sb.ToString();
    }

    // ── 静态信息 ────────────────────────────────────────────────────────

    private void LoadCpuInfo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            _cpuName = (key?.GetValue("ProcessorNameString") as string ?? "").Trim();
            _baseMhz = key?.GetValue("~MHz") is int mhz ? (uint)mhz : 0;
        }
        catch { }

        _logicalCount = Environment.ProcessorCount;
        (_coreCount, _l1, _l2, _l3) = ProcessorInfo.Query();
    }

    private void LoadGpuInfo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
            if (key == null) return;
            _gpuName = (key.GetValue("DriverDesc") as string ?? "").Trim();
            _gpuDriver = (key.GetValue("DriverVersion") as string ?? "").Trim();
            var mem = key.GetValue("HardwareInformation.qwMemorySize");
            if (mem is long q && q > 0) _gpuMem = (q / 1024.0 / 1024 / 1024).ToString("0.0") + " GB";
            else if (mem is byte[] b && b.Length >= 8)
            {
                var q2 = BitConverter.ToInt64(b, 0);
                if (q2 > 0) _gpuMem = (q2 / 1024.0 / 1024 / 1024).ToString("0.0") + " GB";
            }
        }
        catch { }
    }

    private static uint CurrentMhz()
    {
        try
        {
            var size = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            var arr = new PROCESSOR_POWER_INFORMATION[Environment.ProcessorCount];
            var status = CallNtPowerInformation(11, IntPtr.Zero, 0, arr, (uint)(size * arr.Length));
            if (status != 0) return 0;
            var max = arr.Max(a => a.MaxMhz);
            var cur = arr.Max(a => a.CurrentMhz);
            _ = max;
            return cur;
        }
        catch { return 0; }
    }

    // ── 小工具 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 只留真网卡。Windows 上每张网卡会挂一长串过滤驱动（WFP / QoS / Native WiFi），
    /// 它们各自报一个同名接口，全列出来就是二十多行噪音。判据三条：
    /// 是 Up、类型是以太网或无线、描述里不带这些过滤驱动的名字。
    /// </summary>
    private static List<NetworkInterface> SafeNics()
    {
        var list = new List<NetworkInterface>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;

                var desc = nic.Description ?? "";
                if (desc.Contains("Filter", StringComparison.OrdinalIgnoreCase)) continue;
                if (desc.Contains("Scheduler", StringComparison.OrdinalIgnoreCase)) continue;
                if (desc.Contains("WFP", StringComparison.OrdinalIgnoreCase)) continue;
                if (desc.Contains("LightWeight", StringComparison.OrdinalIgnoreCase)) continue;
                if (nic.Name.Contains("本地连接*") || nic.Name.Contains("Local Area Connection*")) continue;

                // 同一块网卡常被枚举出好几个实例（WLAN / WLAN 2 / WLAN 3），MAC 一样就只留第一张
                var mac = nic.GetPhysicalAddress()?.ToString() ?? "";
                if (mac.Length > 0 && !seen.Add(mac)) continue;

                // 没有链路速度也没有网关的，基本是虚拟/过滤接口
                var hasGateway = false;
                try { hasGateway = nic.GetIPProperties().GatewayAddresses.Count > 0; } catch { }
                if (nic.Speed <= 0 && !hasGateway) continue;

                list.Add(nic);
            }
        }
        catch { }
        return list;
    }

    private static double TotalGb(MEMORYSTATUSEX m) => m.ullTotalPhys / 1024.0 / 1024 / 1024;
    private static double UsedGb(MEMORYSTATUSEX m) => (m.ullTotalPhys - m.ullAvailPhys) / 1024.0 / 1024 / 1024;
    private static double SumTotal(List<DriveInfo> d) => d.Sum(x => x.TotalSize / 1024.0 / 1024 / 1024);
    private static double SumUsed(List<DriveInfo> d) => d.Sum(x => (x.TotalSize - x.AvailableFreeSpace) / 1024.0 / 1024 / 1024);
    private static string UsedGbText(double v) => v >= 1024 ? (v / 1024).ToString("0.00") + " TB" : v.ToString("0.0") + " GB";

    private static string NetRateText(double downKb, double upKb) =>
        "↓ " + Kb(downKb) + "/s　↑ " + Kb(upKb) + "/s";

    private static string Kb(double kb) =>
        kb >= 1024 ? (kb / 1024).ToString("0.0") + " MB" : kb.ToString("0.0") + " KB";

    private static string SizeText(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB"
        : bytes >= 1024L * 1024 ? (bytes / 1024.0 / 1024).ToString("0.0") + " MB"
        : (bytes / 1024.0).ToString("0") + " KB";

    private static string Mb(long bytes) =>
        bytes <= 0 ? "—" : bytes >= 1024L * 1024 ? (bytes / 1024.0 / 1024).ToString("0.0") + " MB" : (bytes / 1024.0).ToString("0") + " KB";

    private static string Runtime()
    {
        var t = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return t.Days + " 天 " + t.Hours + " 小时 " + t.Minutes + " 分";
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static void Push(List<double> list, double v)
    {
        list.Add(v);
        while (list.Count > Points) list.RemoveAt(0);
    }

    private static ulong ToU64(FILETIME ft) => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    private static Brush Res(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    // ── Win32 ───────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel, IntPtr inputBuffer, uint inputBufferSize,
        [Out] PROCESSOR_POWER_INFORMATION[] outputBuffer, uint outputBufferSize);
}

/// <summary>
/// 处理器拓扑：物理核数与三级缓存（GetLogicalProcessorInformationEx）。
///
/// 早先用的 GetLogicalProcessorInformation 有两个毛病：返回值末尾带对齐填充，
/// 遍历时把填充当记录读，物理核会数出 31 个（真实 24 个）；缓存那一段的联合体
/// 又按错了字段，三级缓存于是全变成「—」。Ex 版每条记录自带 Size 头，
/// 按 Size 往后走就不会踩到填充；核数还留一道一致性兜底。
/// </summary>
internal static class ProcessorInfo
{
    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    public static (int cores, long l1, long l2, long l3) Query()
    {
        var cores = CountCores();
        var (l1, l2, l3) = SumCaches();
        return (cores, l1, l2, l3);
    }

    private static int CountCores()
    {
        var logical = Environment.ProcessorCount;
        var buf = IntPtr.Zero;
        try
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0) return logical;
            buf = Marshal.AllocHGlobal((int)len);
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len)) return logical;

            var cores = 0;
            var offset = 0;
            var size = (int)len;
            while (offset + 8 <= size)
            {
                var recordSize = Marshal.ReadInt32(buf, offset + 4);
                if (recordSize < 8 || offset + recordSize > size) break;   // 填充或越界，立刻停
                cores++;
                offset += recordSize;
            }

            // 不可能比逻辑处理器还多的，多出来的就是读错了
            return cores > 0 && cores <= logical ? cores : logical;
        }
        catch { return logical; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    private static (long l1, long l2, long l3) SumCaches()
    {
        var buf = IntPtr.Zero;
        try
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(RelationCache, IntPtr.Zero, ref len);
            if (len == 0) return (0, 0, 0);
            buf = Marshal.AllocHGlobal((int)len);
            if (!GetLogicalProcessorInformationEx(RelationCache, buf, ref len)) return (0, 0, 0);

            long l1 = 0, l2 = 0, l3 = 0;
            var offset = 0;
            var size = (int)len;
            while (offset + 8 <= size)
            {
                var recordSize = Marshal.ReadInt32(buf, offset + 4);
                if (recordSize < 8 || offset + recordSize > size) break;

                // CACHE_RELATIONSHIP：Level(1) Associativity(1) LineSize(2) CacheSize(4) Type(4) ...
                var payload = offset + 8;
                if (payload + 8 <= size)
                {
                    var level = Marshal.ReadByte(buf, payload);
                    var cacheSize = (uint)Marshal.ReadInt32(buf, payload + 4);
                    if (level == 1) l1 += cacheSize;
                    else if (level == 2) l2 += cacheSize;
                    else if (level == 3) l3 += cacheSize;
                }
                offset += recordSize;
            }
            return (l1, l2, l3);
        }
        catch { return (0, 0, 0); }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }
}
