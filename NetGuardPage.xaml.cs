using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamHelper;

public partial class NetGuardPage : UserControl, IRefreshable
{
    private bool _bound;

    public NetGuardPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_bound)
            {
                _bound = true;
                NetGuard.Probed += OnProbed;
                NetGuard.Changed += OnChanged;
            }
            FillForm();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            NetGuard.Probed -= OnProbed;
            NetGuard.Changed -= OnChanged;
            _bound = false;
        };
    }

    public void ApplyTheme() { }

    public void Refresh()
    {
        var s = App.Settings.Data;
        GuardSwitch.IsChecked = s.NetGuardEnabled;
        NotifyCheck.IsChecked = s.DownloadWatchNotify;

        StateValue.Text = NetGuard.StateText;
        StateValue.Foreground = Color(NetGuard.StateColor);
        StateHint.Text = NetGuard.Detail;

        LatencyValue.Text = NetGuard.LatencyMs > 0 ? $"{NetGuard.LatencyMs:F0} ms" : "—";
        LatencyHint.Text = NetGuard.LastCheckAt == default
            ? "还没探测过"
            : $"上次探测 {NetGuard.LastCheckAt:HH:mm:ss}";

        CampusStateValue.Text = NetGuard.CampusReachable ? "门户可达" : "门户不可达";
        CampusStateValue.Foreground = Color(NetGuard.CampusReachable ? "ok" : "warn");
        CampusStateHint.Text = string.IsNullOrWhiteSpace(s.CampusServer) ? "没填认证服务器" : s.CampusServer;

        ChangeValue.Text = NetGuard.StateText;
        ChangeValue.Foreground = Color(NetGuard.StateColor);
        ChangeHint.Text = $"最近变化 {NetGuard.LastChangeAt:HH:mm:ss}";

        RunningText.Text = NetGuard.Running
            ? $"守护运行中 · 每 {Math.Max(10, s.NetGuardIntervalSec)} 秒探测一次"
            : "守护没开（开关在右上角）";

        ReloginText.Text = NetGuard.LastReloginText +
            (NetGuard.LastReloginAt == default ? "" : $"（{NetGuard.LastReloginAt:HH:mm}）");
        ReloginStat.Text = $"成功 {NetGuard.ReloginOk} 次 · 失败 {NetGuard.ReloginFail} 次";
        ReloginButton.IsEnabled = !NetGuard.ReloginBusy;
        ReloginButton.Content = NetGuard.ReloginBusy ? "正在重登…" : "立即重登一次";

        RenderEvents();
    }

    private void FillForm()
    {
        var s = App.Settings.Data;
        CampusCheck.IsChecked = s.CampusGuardEnabled;
        ServerBox.Text = s.CampusServer;
        UserBox.Text = s.CampusUser;
        PassBox.Password = s.CampusPass;
        if (ScriptBox.Text.Length == 0)
            ScriptBox.Text = NetGuard.ResolveScript(s) ?? "";
        if (NodeBox.Text.Length == 0) NodeBox.Text = s.CampusNode;
        if (RetryBox.Text.Length == 0) RetryBox.Text = s.CampusRetryMinutes.ToString();
        IntervalBox.Text = s.NetGuardIntervalSec.ToString();
    }

    private void RenderEvents()
    {
        EventList.Children.Clear();
        var list = NetGuard.Events.Take(20).ToArray();
        if (list.Length == 0)
        {
            EventList.Children.Add(new TextBlock
            {
                Text = "还没有事件。",
                Style = (Style)FindResource("CaptionText")
            });
            return;
        }
        foreach (var e in list)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var time = new TextBlock
            {
                Text = e.At.ToString("HH:mm:ss"),
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary")
            };
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = Color(e.Level),
                VerticalAlignment = VerticalAlignment.Center
            };
            var text = new TextBlock
            {
                Text = e.Text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextPrimary")
            };
            Grid.SetColumn(dot, 1);
            Grid.SetColumn(text, 2);
            row.Children.Add(time);
            row.Children.Add(dot);
            row.Children.Add(text);
            EventList.Children.Add(row);
        }
    }

    private static SolidColorBrush Color(string kind) => new(kind switch
    {
        "ok" => System.Windows.Media.Color.FromRgb(0x4C, 0xAF, 0x7D),
        "warn" => System.Windows.Media.Color.FromRgb(0xE5, 0xA0, 0x20),
        "error" => System.Windows.Media.Color.FromRgb(0xE5, 0x53, 0x4B),
        _ => System.Windows.Media.Color.FromRgb(0x3F, 0x7D, 0xF6)
    });

    private void OnProbed() => Dispatcher.BeginInvoke(new Action(Refresh));
    private void OnChanged(NetState from, NetState to, string detail)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            Refresh();
            if (!App.Settings.Data.DownloadWatchNotify) return;
            var text = to == NetState.Online
                ? "网络已恢复，Steam 下载会自动续上。"
                : $"{NetGuard.StateText}：{detail}";
            Toast.Show(text, to == NetState.Online ? "ok" : "warn", 6000);
        }));

    private async void Probe_Click(object sender, RoutedEventArgs e)
    {
        await NetGuard.CheckNowAsync();
        Refresh();
    }

    private async void Relogin_Click(object sender, RoutedEventArgs e)
    {
        await NetGuard.ReloginAsync();
        Refresh();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings.Data;
        s.CampusGuardEnabled = CampusCheck.IsChecked == true;
        s.CampusServer = ServerBox.Text.Trim();
        s.CampusUser = UserBox.Text.Trim();
        s.CampusPass = PassBox.Password;
        s.CampusScript = ScriptBox.Text.Trim();
        s.CampusNode = NodeBox.Text.Trim();
        s.CampusRetryMinutes = Math.Clamp(ParseInt(RetryBox.Text, 60), 1, 720);
        s.NetGuardIntervalSec = Math.Clamp(ParseInt(IntervalBox.Text, 30), 10, 600);
        App.Settings.Save();
        if (NetGuard.Running) { NetGuard.Stop(); NetGuard.Start(); }
        NetGuard.AddEvent("ok", "校园网守护设置已保存");
        Refresh();
        Toast.Show("已保存", "ok");
    }

    private void Guard_Toggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var on = GuardSwitch.IsChecked == true;
        App.Settings.Data.NetGuardEnabled = on;
        App.Settings.Save();
        if (on) NetGuard.Start(); else NetGuard.Stop();
        Refresh();
    }

    private void Notify_Toggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        App.Settings.Data.DownloadWatchNotify = NotifyCheck.IsChecked == true;
        App.Settings.Save();
    }

    private static int ParseInt(string text, int fallback)
        => int.TryParse(text.Trim(), out var v) ? v : fallback;
}
