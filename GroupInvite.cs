using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace SteamHelper;

/// <summary>
/// 首次启动的「加入群聊」弹窗：二维码 + 可复制群号 + 一键跳转。
///
/// 只用一次：关掉之后记在设置里（GroupInviteShown），以后不再自动弹；
/// 「关于 → 加入群聊」可以再打开（force: true）。
///
/// 二维码是当场用 QRCoder 生成的，不是贴图 ——
/// 缩放、深色主题、高分屏都不会糊，也不会因为图片资源丢了就白框。
/// </summary>
public static class GroupInvite
{
    public const string GroupName = "HAUT Vibe Coding Group.";

    public const string GroupNumber = "1131347924";

    public const string JoinUrl = "https://qm.qq.com/q/4OQImGYN9K";

    public static void ShowIfFirstRun(Window owner)
    {
        try
        {
            if (App.Settings.Data.GroupInviteShown) return;
            Show(owner, force: false);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "GroupInvite.ShowIfFirstRun");
        }
    }

    public static void Show(Window owner, bool force)
    {
        if (!force && App.Settings.Data.GroupInviteShown) return;

        var panel = Br("PanelBg", Color.FromRgb(0x20, 0x22, 0x26));
        var text = Br("TextPrimary", Color.FromRgb(0xF2, 0xF3, 0xF5));
        var muted = Br("TextSecondary", Color.FromRgb(0x9A, 0xA0, 0xA8));
        var accent = Br("AccentBrush", Color.FromRgb(0x3F, 0x7D, 0xF6));

        var win = new Window
        {
            Title = "加入群聊 · " + GroupName,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Background = panel,
            ShowInTaskbar = false,
        };
        if (owner is not null) win.Owner = owner;

        var root = new StackPanel { Margin = new Thickness(24) };

        root.Children.Add(new TextBlock
        {
            Text = "加入群聊",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = text,
        });

        root.Children.Add(new TextBlock
        {
            Text = GroupName,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
            Margin = new Thickness(0, 6, 0, 0),
        });

        root.Children.Add(new TextBlock
        {
            Text = "用着别扭、想要新功能，进群直接说。更新也会先在群里发。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = muted,
            Margin = new Thickness(0, 4, 0, 0),
        });

        // ── 二维码（白底，保证任何主题下都能扫）
        var qrBox = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        try
        {
            qrBox.Child = new Image
            {
                Source = MakeQr(JoinUrl, 560),
                Width = 248,
                Height = 248,
                Stretch = Stretch.Uniform,
            };
        }
        catch (Exception ex)
        {
            App.LogError(ex, "GroupInvite.Qr");
            qrBox.Child = new TextBlock
            {
                Text = "二维码生成失败，请用下面的群号搜索加入",
                Foreground = Brushes.Black,
                FontSize = 12,
                Width = 220,
                TextWrapping = TextWrapping.Wrap,
            };
        }
        root.Children.Add(qrBox);

        root.Children.Add(new TextBlock
        {
            Text = "手机扫码加入",
            FontSize = 12,
            Foreground = muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        });

        // ── 群号 + 复制
        var numRow = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var numStack = new StackPanel();
        numStack.Children.Add(new TextBlock { Text = "群号", FontSize = 11.5, Foreground = muted });
        numStack.Children.Add(new TextBlock
        {
            Text = GroupNumber,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = text,
        });
        numRow.Children.Add(numStack);

        var copy = new Button
        {
            Content = "复制群号",
            Padding = new Thickness(12, 4, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(copy, 1);
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(GroupNumber);
                Toast.Show("群号 " + GroupNumber + " 已复制，去 QQ 里搜索就行", "ok", 3000);
            }
            catch (Exception ex)
            {
                App.LogError(ex, "GroupInvite.Copy");
                MessageBox.Show("复制失败：" + ex.Message, "复制群号");
            }
        };
        numRow.Children.Add(copy);
        root.Children.Add(numRow);

        // ── 跳转链接
        var join = new Button
        {
            Content = "点击链接加入群聊",
            Height = 36,
            Margin = new Thickness(0, 12, 0, 0),
            Foreground = Brushes.White,
            Background = accent,
            BorderThickness = new Thickness(0),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        join.Click += (_, _) =>
        {
            try
            {
                Shell.Open(JoinUrl);
            }
            catch (Exception ex)
            {
                App.LogError(ex, "GroupInvite.Open");
                MessageBox.Show("打开链接失败，可以手动访问：\r\n" + JoinUrl +
                                "\r\n或在 QQ 里搜索群号 " + GroupNumber, "打开链接");
            }
        };
        root.Children.Add(join);

        // ── 不再提示 + 关闭
        var dontShow = new CheckBox
        {
            Content = "以后启动不再自动弹出",
            Foreground = muted,
            FontSize = 12,
            Margin = new Thickness(0, 12, 0, 0),
        };
        root.Children.Add(dontShow);

        var close = new Button
        {
            Content = "关闭",
            Height = 32,
            Margin = new Thickness(0, 10, 0, 0),
        };
        close.Click += (_, _) => win.Close();
        root.Children.Add(close);

        win.Content = root;
        win.ShowDialog();

        // 弹过一次就记下来（勾不勾「不再提示」都不再自动弹，勾了只是语义更明确）。
        try
        {
            App.Settings.Data.GroupInviteShown = true;
            App.Settings.Save();
        }
        catch (Exception ex)
        {
            App.LogError(ex, "GroupInvite.Save");
        }
    }

    /// <summary>用 QRCoder 现场生成二维码图片（纠错级别 M，模块画成方点）。</summary>
    private static BitmapSource MakeQr(string content, int pixels)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        // 用 RGBA 字节的重载：不牵扯 System.Drawing.Color，也不会和 WPF 的 Brushes 混淆
        var dark = new byte[] { 0, 0, 0, 255 };
        var light = new byte[] { 255, 255, 255, 255 };
        var png = new PngByteQRCode(data).GetGraphic(Math.Max(4, pixels / 32), dark, light);
        using var stream = new MemoryStream(png);

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static Brush Br(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources[key] is Brush brush) return brush;
        }
        catch (Exception)
        {
            // 资源字典里没有就退回兜底色。
        }
        return new SolidColorBrush(fallback);
    }
}
