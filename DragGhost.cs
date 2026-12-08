using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace SteamHelper;

/// <summary>
/// 拖动时跟着鼠标走的小卡片。
/// 用「无边框置顶小窗口」而不是 Popup：DoDragDrop 是模态拖拽循环，
/// Popup 的绝对定位在这种循环里经常对不上、甚至被关掉；独立窗口表现稳定。
/// </summary>
public static class DragGhost
{
    private static Window? _ghost;
    private static DispatcherTimer? _timer;
    private static Window? _owner;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT p);

    public static void Show(string text, Window? owner)
    {
        Hide();
        try
        {
            _owner = owner ?? Application.Current?.MainWindow;

            _ghost = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                IsHitTestVisible = false,
                ShowActivated = false,
                Focusable = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Background = new SolidColorBrush(Color.FromArgb(235, 32, 36, 48)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = text,
                        FontSize = 12.5,
                        Foreground = Brushes.White,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 260
                    }
                }
            };

            _ghost.Show();
            Follow();

            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += (_, _) => Follow();
            _timer.Start();
        }
        catch
        {
            Hide();
        }
    }

    public static void Hide()
    {
        try { _timer?.Stop(); } catch { }
        _timer = null;
        try { _ghost?.Close(); } catch { }
        _ghost = null;
        _owner = null;
    }

    /// <summary>立刻把卡片挪到当前鼠标位置（拖动时由 GiveFeedback 主动调用）。</summary>
    public static void FollowNow() => Follow();

    private static void Follow()
    {
        try
        {
            if (_ghost == null || _owner == null) return;

            // 直接用 Win32 取屏幕坐标：不依赖 owner / PointToScreen，也就不会再因为
            // owner 为空或 DPI 换算异常而把卡片留在 (0,0)
            if (!GetCursorPos(out var p)) return;

            double scaleX = 1, scaleY = 1;
            try
            {
                var src = PresentationSource.FromVisual(_owner ?? _ghost);
                if (src?.CompositionTarget != null)
                {
                    var m = src.CompositionTarget.TransformFromDevice;
                    scaleX = m.M11;
                    scaleY = m.M22;
                }
            }
            catch { }

            _ghost.Left = p.X * scaleX + 14;
            _ghost.Top = p.Y * scaleY + 10;
        }
        catch { }
    }
}
