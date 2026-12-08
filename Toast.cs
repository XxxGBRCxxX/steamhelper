using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SteamHelper;

/// <summary>自绘 toast（不用 Windows 通知）。挂在主窗口底部的 StackPanel 上。</summary>
public static class Toast
{
    private static Panel? _host;

    public static void Attach(Panel host) => _host = host;

    public static void Show(string text, string kind = "info", int ms = 3600)
    {
        var host = _host;
        if (host == null || !host.Dispatcher.CheckAccess())
        {
            host?.Dispatcher.BeginInvoke(() => ShowCore(text, kind, ms));
            return;
        }
        ShowCore(text, kind, ms);
    }

    private static void ShowCore(string text, string kind, int ms)
    {
        var host = _host;
        if (host == null) return;

        var accent = kind switch
        {
            "ok" => Color.FromRgb(0x4C, 0xAF, 0x7D),
            "warn" => Color.FromRgb(0xE5, 0xA0, 0x20),
            "error" => Color.FromRgb(0xE5, 0x53, 0x4B),
            _ => Color.FromRgb(0x3F, 0x7D, 0xF6)
        };

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = new SolidColorBrush(accent),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(dot);
        content.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            VerticalAlignment = VerticalAlignment.Center
        });

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["DialogBg"],
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 16, 10),
            Margin = new Thickness(0, 6, 0, 0),
            Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            RenderTransform = new TranslateTransform(0, 12),
            Child = content
        };

        // 最多同时显示 4 条：批量操作（例如同步 400 个游戏的余额/点数）会连发几十条，
        // 过去全部叠在右下角，每一条都带一个 DispatcherTimer，界面会明显卡。
        while (host.Children.Count >= 4) host.Children.RemoveAt(0);

        host.Children.Add(card);

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        var rise = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        card.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.YProperty, rise);

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fadeOut.Completed += (_, _) => host.Children.Remove(card);
            card.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        };
        timer.Start();
    }
}
