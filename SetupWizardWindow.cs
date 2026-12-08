using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SteamHelper;

/// <summary>
/// 首次配置向导：一个内置浏览器里「先登录 → 再申请 API Key」一次做完。
/// · 登录后自动抓 Cookie 存进设置
/// · 打开 dev/apikey 页，用户点「注册」后，自动从页面里读出 32 位 Key 并保存
/// </summary>
public class SetupWizardWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly TextBlock _status = new();
    private readonly Button _readKey = new();
    private readonly Button _capture = new();
    private bool _cookieSaved;
    private bool _keySaved;

    public bool AllDone => _cookieSaved && _keySaved;

    public SetupWizardWindow()
    {
        Title = "首次配置 · 登录与 API Key";
        Width = 980;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["PanelBg"];
        ShowInTaskbar = false;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 说明
        var head = new StackPanel { Margin = new Thickness(18, 16, 18, 8) };
        head.Children.Add(new TextBlock
        {
            Text = "登录一次，把两件事一起做完",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        head.Children.Add(new TextBlock
        {
            Text = "① 在下面这个内置浏览器里登录 Steam（和平时网页登录一样）。登录成功后会自动抓取 Cookie。" +
                   "\n② 登录后点「去申请 API Key」，页面里填任意域名（填 localhost 也行）→ 点注册 → 回到这里点「自动读取 Key」。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        // 工具栏
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(18, 0, 18, 10)
        };

        var goLogin = MakeButton("打开登录页", primary: true, () => Navigate("https://store.steampowered.com/login/"));
        _capture = MakeButton("抓取登录 Cookie", primary: false, () => _ = CaptureCookieAsync(silent: false));
        var goKey = MakeButton("去申请 API Key", primary: false, () => Navigate("https://steamcommunity.com/dev/apikey"));
        _readKey = MakeButton("自动读取 Key", primary: false, () => ReadKeyFromPage());

        bar.Children.Add(goLogin);
        bar.Children.Add(_capture);
        bar.Children.Add(goKey);
        bar.Children.Add(_readKey);

        _status.Text = "等待操作…";
        _status.FontSize = 11.5;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(12, 0, 0, 0);
        _status.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _status.TextWrapping = TextWrapping.Wrap;
        bar.Children.Add(_status);

        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        // 浏览器
        var host = new Border
        {
            Margin = new Thickness(18, 0, 18, 10),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"]
        };
        host.Child = _web;
        Grid.SetRow(host, 2);
        root.Children.Add(host);

        // 底部
        var foot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(18, 0, 18, 16)
        };
        var done = MakeButton("完成", primary: true, async () =>
        {
            await CaptureCookieAsync(silent: true);
            DialogResult = AllDone;
            Close();
        });
        done.MinWidth = 96;
        var cancel = MakeButton("稍后再说", primary: false, () => { DialogResult = false; Close(); });
        foot.Children.Add(cancel);
        foot.Children.Add(done);
        Grid.SetRow(foot, 3);
        root.Children.Add(foot);

        Content = root;

        Loaded += async (_, _) => await InitAsync();

        // 关窗时释放 WebView2（否则子进程与用户数据目录会一直被占着）
        Closed += (_, _) => { try { _web.Dispose(); } catch { } };
    }

    private Button MakeButton(string text, bool primary, Action click)
    {
        var btn = new Button
        {
            Content = text,
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)Application.Current.Resources[primary ? "PrimaryButton" : "GhostButton"]
        };
        btn.Click += (_, _) => { try { click(); } catch (Exception ex) { Toast.Show(ex.Message, "error", 5000); } };
        return btn;
    }

    private async Task InitAsync()
    {
        try
        {
            var userData = System.IO.Path.Combine(AppPaths.Root, "webview");
            System.IO.Directory.CreateDirectory(userData);

            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await _web.EnsureCoreWebView2Async(env);

            _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _web.CoreWebView2.NavigationCompleted += async (_, _) => await AfterNavigateAsync();

            Navigate("https://store.steampowered.com/login/");
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SetupWizard.Init");
            _status.Text = "内置浏览器启动失败：" + ex.Message;
        }
    }

    private void Navigate(string url)
    {
        try
        {
            if (_web.CoreWebView2 == null) { _status.Text = "内置浏览器还没准备好，等一下再试。"; return; }
            _web.CoreWebView2.Navigate(url);
            _status.Text = "正在打开 " + url;
        }
        catch (Exception ex) { _status.Text = "打不开：" + ex.Message; }
    }

    /// <summary>页面加载完：登录页在登录成功后会自动抓 Cookie；apikey 页会自动尝试读 Key。</summary>
    private async Task AfterNavigateAsync()
    {
        try
        {
            var url = _web.Source?.AbsoluteUri ?? "";
            if (url.Contains("steamcommunity.com/dev/apikey", StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "已到 API Key 页面：填域名（localhost 即可）→ 注册 → 这里会自动读 Key";
                await Task.Delay(800);
                ReadKeyFromPage();
            }
            else if (url.Contains("login", StringComparison.OrdinalIgnoreCase) == false && !_cookieSaved)
            {
                // 已经离开登录页，多半是登录成功了
                await Task.Delay(1200);
                await CaptureCookieAsync(silent: true);
            }
        }
        catch { }
    }

    /// <summary>
    /// 抓取并保存 Cookie。
    /// 注意：必须是 async —— WebView2 的 GetCookiesAsync 完成回调要回到调用线程的消息泵，
    /// 过去在 UI 线程用 GetAwaiter().GetResult() 同步等待，等于把消息泵堵死，点一次就永久卡住。
    /// </summary>
    private async Task CaptureCookieAsync(bool silent)
    {
        try
        {
            var cookie = await ReadCookieAsync();
            if (string.IsNullOrEmpty(cookie))
            {
                if (!silent) _status.Text = "还没登录：先在上面登录 Steam。";
                return;
            }

            App.Settings.Data.Cookie = cookie;
            App.Settings.Save();
            _cookieSaved = true;
            _status.Text = "✅ Cookie 已保存";
            if (!silent) Toast.Show("Cookie 已保存", "ok", 4000);
            _ = CookieSync.RunAsync();
        }
        catch (Exception ex) { _status.Text = "抓取失败：" + ex.Message; }
    }

    private async Task<string?> ReadCookieAsync()
    {
        try
        {
            if (_web.CoreWebView2 == null) return null;

            var uri = new Uri("https://steamcommunity.com");
            // 加超时兜底：CoreWebView2 还没就绪时不会有人应答，等 5 秒就放弃而不是挂着
            var task = _web.CoreWebView2.CookieManager.GetCookiesAsync(uri.ToString());
            var done = await Task.WhenAny(task, Task.Delay(5000));
            if (done != task) return null;

            foreach (var c in await task)
            {
                if (!c.Name.Equals("steamLoginSecure", StringComparison.OrdinalIgnoreCase)) continue;
                var val = c.Value ?? "";
                if (val.StartsWith("\"") && val.EndsWith("\"")) val = val[1..^1];
                if (val.Length > 10) return val;
            }
        }
        catch { }
        return null;
    }

    /// <summary>从 API Key 页面读出 32 位十六进制 Key 并保存。</summary>
    private void ReadKeyFromPage()
    {
        try
        {
            if (_web.CoreWebView2 == null) return;

            var script = """
                (() => {
                  const text = document.body ? document.body.innerText : '';
                  const m = text.match(/\b[0-9A-Fa-f]{32}\b/);
                  return m ? m[0] : '';
                })()
                """;

            _web.CoreWebView2.ExecuteScriptAsync(script).ContinueWith(t =>
            {
                try
                {
                    var raw = t.Result ?? "";
                    var key = raw.Trim('"');
                    if (key.Length != 32 || !key.All(Uri.IsHexDigit))
                    {
                        Dispatcher.BeginInvoke(() =>
                            _status.Text = "页面上还没出现 Key：先点「注册」，填个域名（localhost 即可），提交后再点「自动读取 Key」。");
                        return;
                    }

                    App.Settings.Data.ApiKey = key;
                    App.Settings.Save();
                    _keySaved = true;
                    Dispatcher.BeginInvoke(() =>
                    {
                        _status.Text = "✅ API Key 已保存（" + key[..6] + "…）";
                        Toast.Show("API Key 已自动读取并保存", "ok", 5000);
                    });
                }
                catch { }
            });
        }
        catch (Exception ex) { _status.Text = "读取失败：" + ex.Message; }
    }
}
