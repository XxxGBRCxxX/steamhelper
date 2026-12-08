using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SteamHelper;

/// <summary>在内置浏览器里打开 Steam 的「激活产品」页面，可把输入的激活码直接填进表单。</summary>
public class ActivationWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly TextBox _key = new();
    private readonly TextBlock _status = new();
    private string _pendingKey = "";

    public ActivationWindow(string? initialKey = null)
    {
        Width = 1000;
        Height = 780;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var header = new Grid { Height = 44 };
        header.Children.Add(new TextBlock
        {
            Text = "激活 Steam 游戏",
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

        _status.Text = "激活走的是 Steam 官方页面（需要登录）。输入激活码后点「填入并激活」，或直接在页面里粘贴。";
        _status.FontSize = 11.5;
        _status.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(2, 4, 0, 8);

        _key.Style = (Style)Application.Current.Resources["SearchBox"];
        _key.Height = 34;
        _key.Width = 280;
        _key.Text = initialKey ?? "";
        _key.Tag = "XXXXX-XXXXX-XXXXX";

        var fill = new Button
        {
            Content = "填入并激活",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 110
        };
        fill.Click += (_, _) => FillKey();

        var client = new Button
        {
            Content = "用 Steam 客户端激活",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(8, 0, 0, 0)
        };
        client.Click += (_, _) =>
        {
            Shell.Open("steam://open/activateproduct");
            Toast.Show("已尝试打开 Steam 客户端的激活窗口；若没反应，就用上面的网页方式。", "info", 5000);
        };

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(_key);
        bar.Children.Add(fill);
        bar.Children.Add(client);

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
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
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

        // 关窗时释放 WebView2：不释放会残留 msedgewebview2.exe 与用户数据目录句柄
        Closed += (_, _) => { try { _web.Dispose(); } catch { } };
    }

    private async Task InitAsync()
    {
        try
        {
            var dir = WebViewPaths.PickWritable();
            var env = await CoreWebView2Environment.CreateAsync(null, dir);
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.Navigate("https://store.steampowered.com/account/registerkey?l=schinese");
            _web.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                if (!string.IsNullOrEmpty(_pendingKey)) await InjectAsync(_pendingKey);
            };
        }
        catch (Exception ex)
        {
            _status.Text = "内置浏览器起不来：" + ex.Message + "\n可以用「用 Steam 客户端激活」。";
        }
    }

    private async void FillKey()
    {
        var key = _key.Text.Trim();
        if (string.IsNullOrEmpty(key))
        {
            Toast.Show("先输入激活码", "warn");
            return;
        }

        _pendingKey = key;
        if (_web.CoreWebView2 == null)
        {
            Shell.Open("steam://open/activateproduct");
            return;
        }

        if (_web.Source == null || !_web.Source.ToString().Contains("registerkey"))
            _web.CoreWebView2.Navigate("https://store.steampowered.com/account/registerkey?l=schinese");
        else
            await InjectAsync(key);
    }

    private async Task InjectAsync(string key)
    {
        try
        {
            var escaped = key.Replace("\\", "\\\\").Replace("'", "\\'");
            await _web.CoreWebView2.ExecuteScriptAsync(
                "(function(){var i=document.querySelector('input[name=\"product_key\"],#product_key,input[name=\"key\"]');" +
                $"if(i){{i.value='{escaped}';i.dispatchEvent(new Event('input',{{bubbles:true}}));i.focus();}}}})()");
            _status.Text = "已把激活码填进页面，确认无误后点页面上的「继续」完成激活。";
        }
        catch (Exception ex)
        {
            _status.Text = "自动填入失败，请手动粘贴：" + ex.Message;
        }
    }
}

/// <summary>WebView2 用户数据目录：按顺序探针验证，取第一个真能写的。</summary>
public static class WebViewPaths
{
    public static string PickWritable()
    {
        var candidates = new[]
        {
            System.IO.Path.Combine(AppContext.BaseDirectory, "webview"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamHelper", "webview"),
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SteamHelperWebView"),
        };

        var errors = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                System.IO.Directory.CreateDirectory(candidate);
                var probe = System.IO.Path.Combine(candidate, "probe.tmp");
                System.IO.File.WriteAllText(probe, "ok");
                System.IO.File.Delete(probe);
                return candidate;
            }
            catch (Exception ex)
            {
                errors.Add($"{candidate}: {ex.GetType().Name} {ex.Message}");
            }
        }

        throw new InvalidOperationException(string.Join(" | ", errors));
    }
}
