using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 启动时的加载窗：先把游戏库等数据读好，再正式进主界面，
/// 免得进去以后点「库」还要等一次。纯代码构建，不依赖 XAML。
/// </summary>
public sealed class SplashWindow : Window
{
    private readonly TextBlock _status;
    private readonly ProgressBar _bar;
    private readonly TextBlock _detail;

    public SplashWindow()
    {
        Title = "SteamHelper";
        Width = 460;
        Height = 210;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = true;

        var border = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x18, 0x21)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(26, 22, 26, 20)
        };

        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = "SteamHelper",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White
        });

        _status = new TextBlock
        {
            Text = "正在启动…",
            FontSize = 12.5,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xB2, 0xC4))
        };
        stack.Children.Add(_status);

        _bar = new ProgressBar
        {
            Height = 6,
            Margin = new Thickness(0, 14, 0, 0),
            Minimum = 0,
            Maximum = 100,
            Value = 3,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3F, 0x7D, 0xF6)),
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(0)
        };
        stack.Children.Add(_bar);

        _detail = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x88, 0x9C))
        };
        stack.Children.Add(_detail);

        border.Child = stack;
        Content = border;
    }

    /// <summary>更新进度（0~100）与文字。</summary>
    public void SetProgress(double percent, string text, string? detail = null)
    {
        try
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => SetProgress(percent, text, detail)));
                return;
            }
            _bar.Value = Math.Clamp(percent, 0, 100);
            _status.Text = text;
            if (detail != null) _detail.Text = detail;
        }
        catch { }
    }
}
