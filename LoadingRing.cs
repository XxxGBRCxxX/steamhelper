using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SteamHelper;

/// <summary>
/// 转圈加载指示器：一圈淡色轨道 + 一段强调色圆弧持续旋转。
/// 用法：<c>&lt;local:LoadingRing Width="16" Height="16" IsActive="True" /&gt;</c>
/// 关掉动画后自动隐藏，不占布局（Visibility=Collapsed）。
/// </summary>
public sealed class LoadingRing : Grid
{
    private readonly Path _arc;
    private readonly RotateTransform _rotate = new(0, 0.5, 0.5);
    private Storyboard? _story;

    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(LoadingRing),
            new PropertyMetadata(false, OnIsActiveChanged));

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public LoadingRing()
    {
        Width = 16;
        Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 6, 0);
        Visibility = Visibility.Collapsed;
        RenderTransformOrigin = new Point(0.5, 0.5);

        var size = 16.0;
        var radius = size / 2 - 1.5;

        // 底圈
        Children.Add(new Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            StrokeThickness = 2,
            Margin = new Thickness(1.5)
        });

        // 圆弧（270° 中的 100°）
        var arc = new Path
        {
            Stroke = (Brush)Application.Current.Resources["AccentBrush"],
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = _rotate,
            Data = BuildArc(size / 2, size / 2, radius, 0, 100)
        };
        _arc = arc;
        Children.Add(arc);

        Loaded += (_, _) => { if (IsActive) StartSpin(); else Visibility = Visibility.Collapsed; };
        Unloaded += (_, _) => StopSpin();
    }

    private static Geometry BuildArc(double cx, double cy, double r, double startDeg, double sweepDeg)
    {
        var start = startDeg * Math.PI / 180;
        var end = (startDeg + sweepDeg) * Math.PI / 180;

        var p1 = new Point(cx + r * Math.Cos(start), cy + r * Math.Sin(start));
        var p2 = new Point(cx + r * Math.Cos(end), cy + r * Math.Sin(end));

        var figure = new PathFigure { StartPoint = p1, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = p2,
            Size = new Size(r, r),
            IsLargeArc = sweepDeg > 180,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        return geo;
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not LoadingRing ring) return;
        if ((bool)e.NewValue) ring.StartSpin();
        else ring.StopSpin();
    }

    private void StartSpin()
    {
        try
        {
            Visibility = Visibility.Visible;
            _story ??= BuildStory();
            _story.Begin(this, true);
        }
        catch { }
    }

    private void StopSpin()
    {
        try
        {
            _story?.Stop(this);
            Visibility = Visibility.Collapsed;
            _rotate.Angle = 0;
        }
        catch { }
    }

    private Storyboard BuildStory()
    {
        var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTarget(anim, _arc);
        Storyboard.SetTargetProperty(anim,
            new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        return sb;
    }
}
