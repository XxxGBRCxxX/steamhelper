using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 自绘的 MessageBox 替身。命名故意与 System.Windows.MessageBox 相同：
/// 命名空间内的类型优先于 using 导入，所以现有调用点一行都不用改，弹出来就都是自绘的。
/// </summary>
public static class MessageBox
{
    public static MessageBoxResult Show(string messageBoxText)
        => Show(messageBoxText, "SteamHelper");

    public static MessageBoxResult Show(string messageBoxText, string caption)
        => Show(messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.Information);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button)
        => Show(messageBoxText, caption, button, MessageBoxImage.Information);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;

        var dlg = new CustomDialog(caption, messageBoxText, button, icon);
        if (owner != null && owner != dlg && owner.IsLoaded) dlg.Owner = owner;
        dlg.ShowDialog();
        return dlg.Result;
    }
}

public class CustomDialog : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

    public CustomDialog(string title, string message, MessageBoxButton buttons, MessageBoxImage icon)
    {
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        MaxHeight = 640;

        var accent = icon switch
        {
            MessageBoxImage.Warning => Color.FromRgb(0xE5, 0xA0, 0x20),
            MessageBoxImage.Error => Color.FromRgb(0xE5, 0x53, 0x4B),
            MessageBoxImage.Question => Color.FromRgb(0x3F, 0x7D, 0xF6),
            _ => Color.FromRgb(0x4C, 0xAF, 0x7D)
        };

        var glyph = icon switch
        {
            MessageBoxImage.Warning => "\uE7BA",
            MessageBoxImage.Error => "\uEA39",
            MessageBoxImage.Question => "\uE897",
            _ => "\uE946"
        };

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B)),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                FontSize = 15,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        head.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var body = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            Margin = new Thickness(0, 14, 0, 0)
        };

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 380
        };

        var buttonsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };

        switch (buttons)
        {
            case MessageBoxButton.OK:
                buttonsRow.Children.Add(MakeButton("知道了", true, () => CloseWith(MessageBoxResult.OK)));
                break;
            case MessageBoxButton.OKCancel:
                buttonsRow.Children.Add(MakeButton("取消", false, () => CloseWith(MessageBoxResult.Cancel), 6));
                buttonsRow.Children.Add(MakeButton("确定", true, () => CloseWith(MessageBoxResult.OK)));
                break;
            case MessageBoxButton.YesNo:
                buttonsRow.Children.Add(MakeButton("否", false, () => CloseWith(MessageBoxResult.No), 6));
                buttonsRow.Children.Add(MakeButton("是", true, () => CloseWith(MessageBoxResult.Yes)));
                break;
            case MessageBoxButton.YesNoCancel:
                buttonsRow.Children.Add(MakeButton("取消", false, () => CloseWith(MessageBoxResult.Cancel), 6));
                buttonsRow.Children.Add(MakeButton("否", false, () => CloseWith(MessageBoxResult.No), 6));
                buttonsRow.Children.Add(MakeButton("是", true, () => CloseWith(MessageBoxResult.Yes)));
                break;
        }

        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(head);
        stack.Children.Add(scroll);
        stack.Children.Add(buttonsRow);

        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
            Background = (Brush)Application.Current.Resources["DialogBg"],
            Child = stack
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        };

        if (Window.GetWindow(Application.Current?.MainWindow!) is { } w) Owner = w;
    }

    private Button MakeButton(string text, bool primary, Action click, double leftMargin = 0)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources[(primary ? "PrimaryButton" : "GhostButton")],
            Margin = new Thickness(leftMargin, 0, 0, 0),
            MinWidth = 82
        };
        b.Click += (_, _) => click();
        return b;
    }

    private void CloseWith(MessageBoxResult result)
    {
        Result = result;
        Close();
    }
}
