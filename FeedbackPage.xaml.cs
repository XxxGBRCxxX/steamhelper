using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>反馈页：QQ / 微信二维码 + 环境信息一键复制。入口在右上角与设置页。</summary>
public partial class FeedbackPage : UserControl
{
    private const string QqNumber = "1463570262";

    public FeedbackPage()
    {
        InitializeComponent();
        QqNumberText.Text = "QQ 号：" + QqNumber + "（也可以直接搜这个号）";
        Loaded += (_, _) => FillEnv();
    }

    /// <summary>版本 + 系统 + 关键路径，方便用户一次性贴给开发者。</summary>
    private void FillEnv()
    {
        try
        {
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
            var os = Environment.OSVersion.VersionString;
            var admin = false;
            try
            {
                admin = new System.Security.Principal.WindowsPrincipal(
                    System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }

            EnvBox.Text =
                $"SteamHelper v{version}" + Environment.NewLine +
                $"系统：{os}（{(Environment.Is64BitOperatingSystem ? "x64" : "x86")}）" + Environment.NewLine +
                $"权限：{(admin ? "管理员" : "普通用户")}" + Environment.NewLine +
                $"Steam：{(SteamContext.IsRunning ? "运行中" : "未运行")}　路径：{SteamContext.SteamPath}" + Environment.NewLine +
                $"WebView2：{(Headless.IsAvailable ? "可用" : "不可用")}" + Environment.NewLine +
                $"数据目录：{AppPaths.Root}";
        }
        catch { EnvBox.Text = "读取环境信息失败"; }
    }

    private void CopyQq_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(QqNumber);
            Toast.Show("QQ 号已复制：" + QqNumber, "ok", 4000);
        }
        catch { }
    }

    private void CopyEnv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(EnvBox.Text ?? "");
            Toast.Show("环境信息已复制，粘贴给开发者即可", "ok", 5000);
        }
        catch { }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(AppPaths.Root, "logs");
            Directory.CreateDirectory(dir);
            SteamContext.OpenFolder(dir);
        }
        catch { }
    }

    private void ZoomQq_Click(object sender, RoutedEventArgs e)
        => ShowImage("QQ 二维码", "pack://application:,,,/Assets/feedback_qq.jpg");

    private void ZoomWechat_Click(object sender, RoutedEventArgs e)
        => ShowImage("微信二维码", "pack://application:,,,/Assets/feedback_wechat.jpg");

    /// <summary>放大显示二维码（可点任意位置关闭）。</summary>
    private void ShowImage(string title, string uri)
    {
        var win = new Window
        {
            Title = title,
            Width = 620,
            Height = 820,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (Brush)Application.Current.Resources["AppBg"]
        };

        var image = new Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(uri)),
            Stretch = Stretch.Uniform,
            Margin = new Thickness(12)
        };
        image.MouseLeftButtonUp += (_, _) => win.Close();

        win.Content = image;
        win.ShowDialog();
    }
}
