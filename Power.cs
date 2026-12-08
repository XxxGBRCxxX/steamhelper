using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamHelper;

public static class KeepAwake
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private const uint DisplayRequired = 0x00000002;

    public static bool Active { get; private set; }

    public static void Enable()
    {
        if (Active) return;
        SetThreadExecutionState(Continuous | SystemRequired | DisplayRequired);
        Active = true;
    }

    public static void Disable()
    {
        if (!Active) return;
        SetThreadExecutionState(Continuous);
        Active = false;
    }
}

public static class Brightness
{
    /// <summary>只在支持 DDC/CI 或笔记本内置屏时有效；失败返回 false，不冒充成功。</summary>
    public static bool TrySet(int percent)
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "root\\wmi", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (System.Management.ManagementObject obj in searcher.Get())
            {
                obj.InvokeMethod("WmiSetBrightness", new object[] { 1, (byte)Math.Clamp(percent, 0, 100) });
                return true;
            }
        }
        catch
        {
            // 台式机/外接屏通常不支持
        }
        return false;
    }
}

public static class NetMeter
{
    private static string _iface = "";
    private static DateTime _ifacePicked = DateTime.MinValue;

    public static string InterfaceName => _iface;

    /// <summary>
    /// 只统计"承载默认路由的那块物理网卡"：把所有网卡相加会把 Hyper-V / WSL / VMware / 代理虚拟网卡的流量重复计数，
    /// 表现就是软件显示的速度是 Steam 的几倍。
    /// </summary>
    private static System.Net.NetworkInformation.NetworkInterface? PickInterface()
    {
        if (DateTime.Now - _ifacePicked < TimeSpan.FromSeconds(20)) return _cached;

        _ifacePicked = DateTime.Now;
        System.Net.NetworkInformation.NetworkInterface? best = null;
        long bestSpeed = -1;

        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;

            var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
            if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vmware")
                || desc.Contains("tap-") || desc.Contains("wintun") || desc.Contains("tailscale")
                || desc.Contains("wireguard") || desc.Contains("loopback")) continue;

            try
            {
                // 有默认网关的才是真正上网的那块
                var hasGateway = ni.GetIPProperties().GatewayAddresses
                    .Any(g => g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any));
                if (!hasGateway) continue;

                if (ni.Speed > bestSpeed)
                {
                    bestSpeed = ni.Speed;
                    best = ni;
                }
            }
            catch
            {
                // 读不到属性就跳过
            }
        }

        _cached = best;
        _iface = best?.Name ?? "";
        return best;
    }

    private static System.Net.NetworkInformation.NetworkInterface? _cached;

    /// <summary>每个消费者各自一份差分状态（下载页 / 加速页 / 状态栏同时读时不会互相抢样本）。</summary>
    private sealed class MeterState
    {
        public DateTime Last;
        public long LastRx;
        public long LastTx;
        public (double rx, double tx) Rates;
    }

    private static readonly Dictionary<string, MeterState> Meters = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object MeterLock = new();

    /// <summary>返回自上次采样以来的接收 / 发送速率（字节/秒）。key 区分消费者。</summary>
    public static (double rx, double tx) Sample(string key = "default")
    {
        try
        {
            var ni = PickInterface();
            long rxTotal = 0, txTotal = 0;

            if (ni != null)
            {
                var st0 = ni.GetIPStatistics();
                rxTotal = st0.BytesReceived;
                txTotal = st0.BytesSent;
            }
            else
            {
                // 找不到"唯一网卡"时才退回全部相加
                foreach (var other in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (other.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (other.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    try
                    {
                        var st = other.GetIPStatistics();
                        rxTotal += st.BytesReceived;
                        txTotal += st.BytesSent;
                    }
                    catch
                    {
                        // 跳过
                    }
                }
            }

            MeterState state;
            lock (MeterLock)
            {
                if (!Meters.TryGetValue(key, out state!)) Meters[key] = state = new MeterState();
            }

            var now = DateTime.Now;
            lock (MeterLock)
            {
                if (state.Last == DateTime.MinValue)
                {
                    state.LastRx = rxTotal;
                    state.LastTx = txTotal;
                    state.Last = now;
                    return (0, 0);
                }

                var seconds = (now - state.Last).TotalSeconds;
                // 太短的间隔会把噪声放大成假速度，直接沿用上一次的结果
                if (seconds < 0.4) return state.Rates;

                var rx = (rxTotal - state.LastRx) / seconds;
                var tx = (txTotal - state.LastTx) / seconds;
                state.LastRx = rxTotal;
                state.LastTx = txTotal;
                state.Last = now;

                state.Rates = (Math.Max(0, rx), Math.Max(0, tx));
                return state.Rates;
            }
        }
        catch
        {
            return (0, 0);
        }
    }

    public static void Reset(string? key = null)
    {
        lock (MeterLock)
        {
            if (key == null) Meters.Clear();
            else Meters.Remove(key);
        }
        _ifacePicked = DateTime.MinValue;
        _cached = null;
    }
}

public static class PowerService
{
    public static void Execute(string action)
    {
        try
        {
            switch (action)
            {
                case "Shutdown":
                    Run("shutdown.exe", "/s /t 0");
                    break;
                case "Hibernate":
                    Run("shutdown.exe", "/h");
                    break;
                case "Sleep":
                    Run("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0");
                    break;
            }
        }
        catch
        {
            // 关机失败不抛给 UI（可能被组策略禁用）
        }
    }

    private static void Run(string exe, string args)
        => Process.Start(new ProcessStartInfo { FileName = exe, Arguments = args, CreateNoWindow = true, UseShellExecute = false });
}

public class CountdownWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _left = 30;
    private readonly TextBlock _text;
    private readonly ProgressBar _bar;

    public CountdownWindow(string action)
    {
        Width = 380;
        Height = 190;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = true;

        var label = action switch { "Shutdown" => "关机", "Sleep" => "睡眠", _ => "休眠" };
        _text = new TextBlock
        {
            FontSize = 14,
            Text = $"没有下载任务了，{_left} 秒后{label}。",
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            TextWrapping = TextWrapping.Wrap
        };
        _bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 30, Value = 30, Margin = new Thickness(0, 14, 0, 0) };

        var cancel = new Button
        {
            Content = "取消",
            Width = 88,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Style = (Style)Application.Current.Resources["GhostButton"]
        };
        cancel.Click += (_, _) => Close();

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(_text);
        panel.Children.Add(_bar);
        panel.Children.Add(cancel);

        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
            Background = (Brush)Application.Current.Resources["DialogBg"],
            Child = panel
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _left--;
            _bar.Value = _left;
            _text.Text = $"没有下载任务了，{_left} 秒后{label}。";
            if (_left <= 0)
            {
                _timer.Stop();
                DialogResult = true;
            }
        };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }
}
