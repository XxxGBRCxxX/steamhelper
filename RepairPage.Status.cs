using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>修复页顶部状态卡追加（partial 方式追加，避免动原文件里的长构造函数）。</summary>
public partial class RepairPage
{
    /// <summary>当前环境五项状态：权限 / 注册表 / Steam 进程 / WebView2 / 数据目录。</summary>
    private Border BuildStatusCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            Margin = new Thickness(0, 0, 0, 12),
            Tag = "repair-status"
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "当前环境",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });

        void Row(bool ok, string text)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            line.Children.Add(new TextBlock
            {
                Text = ok ? "✓ " : "● ",
                FontSize = 12.5,
                Foreground = ok ? new SolidColorBrush(Color.FromRgb(0x59, 0xC4, 0x6A))
                                : new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x20))
            });
            line.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("TextSecondary")
            });
            stack.Children.Add(line);
        }

        var admin = false;
        try
        {
            admin = new System.Security.Principal.WindowsPrincipal(
                System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { }

        Row(admin, "权限：" + (admin ? "管理员（写 Steam 数据没有阻碍）" : "普通用户（改收藏夹 / 注册表会失败，建议以管理员重启）"));

        var registryOk = false;
        try { registryOk = RegistryFix.IsWritable(); } catch { }
        Row(registryOk, "Steam 注册表：" + (registryOk ? "可写" : "不可写，用下面的「修复注册表权限」"));

        Row(SteamContext.IsRunning,
            "Steam 进程：" + (SteamContext.IsRunning
                ? "正在运行" + (string.IsNullOrEmpty(SteamContext.PersonaName) ? "" : "（" + SteamContext.PersonaName + "）")
                : "未运行"));

        Row(Headless.IsAvailable, "WebView2：" + (Headless.IsAvailable ? "可用（余额 / 点数靠它读）" : "不可用"));
        Row(true, "数据目录：" + AppPaths.Root);

        card.Child = stack;
        return card;
    }
}
