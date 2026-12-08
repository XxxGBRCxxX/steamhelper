using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SteamHelper;

/// <summary>
/// 无界面渲染：用 WebView2 把页面加载完、等 JS 跑完，再取渲染后的文字。
/// 余额 / 点数这类由前端异步渲染的字段，只有这样才能拿到。
/// </summary>
public static class Headless
{
    private static Window? _window;
    private static WebView2? _web;
    private static bool _ready;

    public static bool IsAvailable { get; private set; } = true;

    /// <summary>渲染失败的每一步都写进 logs 目录的 headless.log：不写就等于没有证据。</summary>
    private static void HLog(string msg)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppPaths.Root, "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "headless.log"),
                $"[{DateTime.Now:MM-dd HH:mm:ss}] {msg}{Environment.NewLine}", System.Text.Encoding.UTF8);
        }
        catch { }
    }

    private static async Task<bool> EnsureAsync()
    {
        if (_ready) return true;
        if (!IsAvailable) return false;

        // 后台线程（启动补数据/同步登录态）调用时，new Window() 会抛「必须在 UI 线程」，
        // 以前被 catch 吞掉后 IsAvailable 永久 false，于是余额/点数永远取不到。这里编组到 UI 线程。
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            try
            {
                return await dispatcher.InvokeAsync(EnsureAsync).Task.Unwrap();
            }
            catch (Exception ex)
            {
                HLog("编组到 UI 线程失败：" + ex.Message);
                return false;
            }
        }

        try
        {
            _window = new Window
            {
                Width = 1100,
                Height = 800,
                Left = -3000,
                Top = -3000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                Content = new Grid()
            };

            _web = new WebView2();
            ((Grid)_window.Content).Children.Add(_web);
            _window.Show();

            var dir = WebViewPaths.PickWritable();
            var env = await CoreWebView2Environment.CreateAsync(null, dir);
            await _web.EnsureCoreWebView2Async(env);

            _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _web.CoreWebView2.Settings.IsStatusBarEnabled = false;

            _ready = true;
            return true;
        }
        catch (Exception ex)
        {
            HLog("EnsureAsync 失败：" + ex.GetType().Name + " / " + ex.Message);
            IsAvailable = false;
            return false;
        }
    }

    /// <summary>把已保存的 Cookie 注入 WebView2（只注入 store / community 需要的几个）。</summary>
    private static void ApplyCookies()
    {
        var core = _web?.CoreWebView2;
        if (core == null) return;

        var raw = App.Settings.Data.Cookie ?? "";
        var added = 0;

        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Trim();
            var eq = kv.IndexOf('=');
            if (eq <= 0) continue;

            var name = kv[..eq].Trim();
            var value = kv[(eq + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0) continue;

            foreach (var domain in new[] { ".steampowered.com", ".steamcommunity.com", "login.steampowered.com", "help.steampowered.com" })
            {
                try
                {
                    // 用 CookieManager 真正写进浏览器的 cookie 库：
                    // 以前只对请求头生效，页面一导航就被当成未登录（渲染出来是登录页）。
                    var cookie = core.CookieManager.CreateCookie(name, value, domain, "/");
                    cookie.IsSecure = true;
                    cookie.IsHttpOnly = name.Contains("steamLoginSecure") || name.Contains("sessionid");
                    core.CookieManager.AddOrUpdateCookie(cookie);
                    added++;
                }
                catch { }
            }
        }

        HLog($"注入 Cookie 完成：{added} 条");
    }

    /// <summary>加载页面并返回渲染后的可见文字；失败返回 null。</summary>
    public static async Task<string?> RenderTextAsync(string url, int waitMs = 3500)
    {
        // WebView2 的创建、导航、事件回调都必须在 UI 线程；以前整段跑在 Task.Run 里，
        // 导航事件收不到 → tcs 超时 → 返回 null（探测里那句「可见文本长度=-1」就是它）。
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            try { return await dispatcher.InvokeAsync(() => RenderTextAsync(url, waitMs)).Task.Unwrap(); }
            catch { return null; }
        }
        if (!await EnsureAsync()) return null;

        var tcs = new TaskCompletionSource<string?>();

        async Task FinishAsync()
        {
            try
            {
                await Task.Delay(waitMs);
                var result = await _web!.CoreWebView2.ExecuteScriptAsync(
                    "(function(){var d=document.documentElement;if(!d)return String();" +
                    "var a=d.innerText||String();var b=d.textContent||String();" +
                    "return a+String.fromCharCode(10)+b;})()");
                tcs.TrySetResult(string.IsNullOrEmpty(result) ? null : result);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        }

        void OnNavigated(object? sender, CoreWebView2NavigationCompletedEventArgs e) => _ = FinishAsync();

        try
        {
            // 不再注入设置里的 Cookie：WebView2 的 profile（webview\EBWebView）自己保存着登录态，
            // 用那串可能过期的 Cookie 覆盖，反而会把有效会话冲掉。
            _web!.CoreWebView2.NavigationCompleted += OnNavigated;
            _web.CoreWebView2.Navigate(url);

            var done = await Task.WhenAny(tcs.Task, Task.Delay(20000));
            _web.CoreWebView2.NavigationCompleted -= OnNavigated;

            return done == tcs.Task ? await tcs.Task : null;
        }
        catch
        {
            try { _web!.CoreWebView2.NavigationCompleted -= OnNavigated; } catch { }
            return null;
        }
    }

    /// <summary>加载页面并在页面里执行一段 JS，返回结果字符串（失败返回 null）。</summary>
    public static async Task<string?> RenderScriptAsync(string url, string script, int waitMs = 6000)
    {
        // 和 RenderTextAsync 一样必须回到 UI 线程，否则导航事件收不到、只会超时
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            try { return await dispatcher.InvokeAsync(() => RenderScriptAsync(url, script, waitMs)).Task.Unwrap(); }
            catch { return null; }
        }
        if (!await EnsureAsync()) return null;

        var tcs = new TaskCompletionSource<string?>();

        async Task FinishAsync()
        {
            try
            {
                await Task.Delay(waitMs);
                var result = await _web!.CoreWebView2.ExecuteScriptAsync(script);
                tcs.TrySetResult(string.IsNullOrEmpty(result) || result == "null" ? null : result);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        }

        void OnNavigated(object? sender, CoreWebView2NavigationCompletedEventArgs e) => _ = FinishAsync();

        try
        {
            // 不再注入设置里的 Cookie：WebView2 的 profile（webview\EBWebView）自己保存着登录态，
            // 用那串可能过期的 Cookie 覆盖，反而会把有效会话冲掉。
            _web!.CoreWebView2.NavigationCompleted += OnNavigated;
            _web.CoreWebView2.Navigate(url);

            var done = await Task.WhenAny(tcs.Task, Task.Delay(25000));
            _web.CoreWebView2.NavigationCompleted -= OnNavigated;

            return done == tcs.Task ? await tcs.Task : null;
        }
        catch
        {
            try { _web!.CoreWebView2.NavigationCompleted -= OnNavigated; } catch { }
            return null;
        }
    }

    public static void Shutdown()
    {
        try
        {
            _web?.Dispose();
            _window?.Close();
        }
        catch
        {
            // 退出时忽略
        }
        _ready = false;
    }

    /// <summary>
    /// 把无界面窗口显示出来并导航到指定地址，供用户在里面登录。
    /// 关键：这就是将来取数用的那个窗口/会话，登录完再渲染就一定是已登录状态。
    /// </summary>
    public static async Task<bool> ShowForLogin(string url)
    {
        try
        {
            if (!await EnsureAsync()) return false;
            if (_window == null || _web == null) return false;

            _window.ShowInTaskbar = true;
            _window.WindowStyle = WindowStyle.SingleBorderWindow;
            _window.Width = 1100;
            _window.Height = 800;
            _window.Left = 200;
            _window.Top = 120;
            _window.ShowActivated = true;
            _window.Show();
            _window.Activate();

            _web.CoreWebView2.Navigate(url);
            HLog("已为用户显示登录窗口：" + url);
            return true;
        }
        catch (Exception ex)
        {
            HLog("显示登录窗口失败：" + ex.Message);
            return false;
        }
    }
}
