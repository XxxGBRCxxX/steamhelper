using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SteamHelper;

/// <summary>内置浏览器登录 Steam，登录后直接读 WebView2 的 cookie（含 HttpOnly），不用手抄。</summary>
public class CookieWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly TextBlock _status = new();
    private readonly TextBox _preview = new();
    private readonly Button _grab;
    private readonly System.Windows.Threading.DispatcherTimer _poll;
    private string _captured = "";
    private bool _saving;

    public string Captured => _captured;

    public CookieWindow()
    {
        Width = 980;
        Height = 760;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var header = new Grid { Height = 44 };
        header.Children.Add(new TextBlock
        {
            Text = "登录 Steam（内置浏览器）",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        });

        var close = new Button
        {
            Content = "✕",
            Width = 30,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["IconButton"]
        };
        close.Click += (_, _) => Close();
        header.Children.Add(close);

        _status.Text = "在下面登录你的 Steam 账号，登录成功后点「抓取 Cookie」。密码不会经过本程序。";
        _status.FontSize = 11.5;
        _status.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(2, 4, 0, 8);

        _preview.Height = 54;
        _preview.Margin = new Thickness(0, 8, 0, 0);
        _preview.IsReadOnly = true;
        _preview.TextWrapping = TextWrapping.Wrap;
        _preview.VerticalContentAlignment = VerticalAlignment.Top;
        _preview.Style = (Style)Application.Current.Resources["SearchBox"];
        _preview.Visibility = Visibility.Collapsed;

        _grab = new Button
        {
            Content = "抓取 Cookie",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            MinWidth = 120
        };
        _grab.Click += async (_, _) => await GrabAsync();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(_grab);

        var browserHost = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Background = Brushes.White,
            Margin = new Thickness(0, 10, 0, 0),
            Child = _web
        };

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        DockPanel.SetDock(_status, Dock.Top);
        dock.Children.Add(_status);
        var bottom = new StackPanel();
        bottom.Children.Add(_preview);
        bottom.Children.Add(bar);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(browserHost);

        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
            Background = (Brush)Application.Current.Resources["DialogBg"],
            Padding = new Thickness(16, 10, 16, 14),
            Child = dock
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        };

        Loaded += async (_, _) => await InitAsync();

        _poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _poll.Tick += async (_, _) => await TryAutoGrabAsync();
        Closed += (_, _) =>
        {
            _poll.Stop();
            // WebView2 不 Dispose 会留下 msedgewebview2.exe 子进程与用户数据目录句柄，
            // 下一次再打开内置浏览器可能撞「目录被占用」。
            try { _web.Dispose(); } catch { }
        };
    }

    /// <summary>登录成功后自动抓取并关闭，不需要用户再点按钮。</summary>
    /// <summary>把登录态需要的 Cookie 一起打包（steamLoginSecure + sessionid + steamCountry），只给一个常常不够用。</summary>
    private async Task<string?> GatherCookieAsync()
    {
        if (_web.CoreWebView2 == null) return null;

        var all = new List<Microsoft.Web.WebView2.Core.CoreWebView2Cookie>();
        foreach (var host in new[] { "https://steamcommunity.com", "https://store.steampowered.com" })
        {
            try { all.AddRange(await _web.CoreWebView2.CookieManager.GetCookiesAsync(host)); }
            catch { }
        }

        var login = all.FirstOrDefault(c => c.Name == "steamLoginSecure" && !string.IsNullOrEmpty(c.Value) && c.Value.Length >= 20);
        if (login == null) return null;

        var sb = new System.Text.StringBuilder("steamLoginSecure=" + login.Value);
        var sid = all.FirstOrDefault(c => c.Name == "sessionid");
        if (sid != null && !string.IsNullOrEmpty(sid.Value)) sb.Append("; sessionid=" + sid.Value);
        var country = all.FirstOrDefault(c => c.Name == "steamCountry");
        if (country != null && !string.IsNullOrEmpty(country.Value)) sb.Append("; steamCountry=" + country.Value);
        return sb.ToString();
    }
    private async Task TryAutoGrabAsync()
    {
        if (_saving || _web.CoreWebView2 == null) return;

        try
        {
            var grabbed = await GatherCookieAsync();
            if (grabbed == null) return;

            _saving = true;
            _poll.Stop();
            _captured = grabbed;
            _status.Text = "已检测到登录成功，正在自动抓取并保存…";
            _grab.Content = "已抓取";
            _preview.Text = "●".PadRight(0) + new string('●', 24);
            _preview.Visibility = Visibility.Visible;

            await Task.Delay(700);
            DialogResult = true;
            Close();
        }
        catch
        {
            // 下一轮再试
        }
    }

    private async Task InitAsync()
    {
        try
        {
            var dir = WebViewPaths.PickWritable();
            var env = await CoreWebView2Environment.CreateAsync(null, dir);
            await _web.EnsureCoreWebView2Async(env);

            // 清掉这份 profile 里的旧 Cookie：否则 Steam 会拿失效会话自动跳转，看着像已登录，
            // 实际抓到的还是过期 Cookie。清掉之后必须真正输入一次密码。
            try
            {
                var cookieFile = System.IO.Path.Combine(dir, "EBWebView", "Default", "Network", "Cookies");
                if (System.IO.File.Exists(cookieFile)) System.IO.File.Delete(cookieFile);
            }
            catch { }

            // 打开前先清掉这份 profile 里的旧 Cookie：
            // 否则 Steam 会用已失效的会话自动跳转，看着像"已登录"，实际抓到的还是过期 Cookie。
            // 清掉之后必须真正输入一次账号密码，抓到的才是新的 steamLoginSecure。
            try
            {
            }
            catch { }
            _web.CoreWebView2.Navigate("https://steamcommunity.com/login/home/?goto=");
            _poll.Start();
        }
        catch (Exception ex)
        {
            _status.Text = "内置浏览器起不来（WebView2 运行时缺失？）：" + ex.Message +
                           "\n可以改用「打开网页登录」再手动复制 cookie。";
        }
    }

    private async Task GrabAsync()
    {
        if (!string.IsNullOrEmpty(_captured))
        {
            DialogResult = true;
            Close();
            return;
        }

        try
        {
            if (_web.CoreWebView2 == null) return;
            var grabbed = await GatherCookieAsync();
            if (grabbed == null)
            {
                _status.Text = "没找到 steamLoginSecure，确认已经登录成功（能看到你的头像 / 社区首页）再点一次。";
                return;
            }

            _captured = grabbed;
            _preview.Text = "已抓到 " + _captured.Split(';').Length + " 段 Cookie（含 sessionid / steamCountry）";
            _preview.Visibility = Visibility.Visible;
            _status.Text = "已抓到登录态 Cookie。再点一次「使用并保存」写入设置（会弹风险确认）。";
            _grab.Content = "使用并保存";
        }
        catch (Exception ex)
        {
            _status.Text = "抓取失败：" + ex.Message;
        }
    }
}
