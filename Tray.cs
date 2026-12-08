using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace SteamHelper;

/// <summary>托盘图标 + 系统气泡通知。</summary>
public static class Tray
{
    private static Forms.NotifyIcon? _icon;

    public static void Init(Window window)
    {
        if (_icon != null) return;

        _icon = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = "SteamHelper",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();

        menu.Items.Add("显示主窗口", null, (_, _) => ShowWindow(window));
        menu.Items.Add(new Forms.ToolStripSeparator());

        menu.Items.Add("下载", null, (_, _) => Go(window, "download"));
        menu.Items.Add("折扣", null, (_, _) => Go(window, "deals"));
        menu.Items.Add("库", null, (_, _) => Go(window, "library"));
        menu.Items.Add("设置", null, (_, _) => Go(window, "settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("打开日志目录", null, (_, _) =>
        {
            try { SteamContext.OpenFolder(System.IO.Path.Combine(AppPaths.Root, "logs")); } catch { }
        });
        menu.Items.Add("清除个人数据…", null, (_, _) =>
        {
            ShowWindow(window);
            window.Dispatcher.BeginInvoke(() => MessageBox.Show(
                "请到「设置 → 数据与关于 → 清除个人数据…」操作，那里有两次确认。", "清除个人数据"));
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) =>
        {
            App.ExitApp();
        });
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => ShowWindow(window);
    }

    private static void Go(Window window, string page)
    {
        ShowWindow(window);
        if (window is MainWindow mw) mw.OpenPageByName(page);
    }

    public static void ShowWindow(Window window)
    {
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static void Hide() => Application.Current.MainWindow?.Hide();

    public static void Notify(string title, string body)
    {
        if (!App.Settings.Data.SystemNotifications) return;
        try
        {
            _icon?.ShowBalloonTip(4000, title, body, Forms.ToolTipIcon.Info);
        }
        catch
        {
            // 托盘未初始化或系统禁用通知时忽略
        }
    }

    public static void Dispose()
    {
        if (_icon == null) return;
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}
