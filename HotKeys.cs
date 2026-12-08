using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SteamHelper;

/// <summary>
/// 全局热键：Ctrl+Alt+S 显示/隐藏主窗口、Ctrl+Alt+R 重启 Steam、Ctrl+Alt+C 清理下载缓存。
/// 只用 System-wide RegisterHotKey（不需要驱动/钩子）；注册失败只记日志，不影响程序运行。
/// </summary>
public static class HotKeys
{
    private const int WM_HOTKEY = 0x0312;

    private const int IdShow = 0x5A01;
    private const int IdRestart = 0x5A02;
    private const int IdClean = 0x5A03;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkS = 0x53;
    private const uint VkR = 0x52;
    private const uint VkC = 0x43;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private static IntPtr _hwnd = IntPtr.Zero;
    private static HwndSource? _source;
    private static readonly List<int> Registered = new();

    /// <summary>在主窗口初始化完成后调用一次。</summary>
    public static void Attach(Window window)
    {
        try
        {
            if (!App.Settings.Data.HotKeysEnabled) return;
            if (window == null) return;

            _hwnd = new WindowInteropHelper(window).Handle;
            if (_hwnd == IntPtr.Zero) return;

            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);

            TryRegister(IdShow, ModControl | ModAlt, VkS, "Ctrl+Alt+S（显示/隐藏窗口）");
            TryRegister(IdRestart, ModControl | ModAlt, VkR, "Ctrl+Alt+R（重启 Steam）");
            TryRegister(IdClean, ModControl | ModAlt, VkC, "Ctrl+Alt+C（清理下载缓存）");

            App.Note($"全局热键已注册 {Registered.Count} 个");
        }
        catch (Exception ex) { App.LogError(ex, "HotKeys.Attach"); }
    }

    private static void TryRegister(int id, uint mods, uint vk, string label)
    {
        try
        {
            if (RegisterHotKey(_hwnd, id, mods, vk))
            {
                Registered.Add(id);
            }
            else
            {
                var err = Marshal.GetLastWin32Error();
                App.Note($"热键注册失败：{label}（错误码 {err}，可能被别的程序占用）");
            }
        }
        catch (Exception ex) { App.LogError(ex, "HotKeys.TryRegister"); }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;

        try
        {
            switch (wParam.ToInt32())
            {
                case IdShow:
                    HandleShow();
                    handled = true;
                    break;

                case IdRestart:
                    HandleRestart();
                    handled = true;
                    break;

                case IdClean:
                    HandleClean();
                    handled = true;
                    break;
            }
        }
        catch (Exception ex) { App.LogError(ex, "HotKeys.WndProc"); }

        return IntPtr.Zero;
    }

    private static void HandleShow()
    {
        if (Application.Current?.MainWindow is not Window win) return;

        if (win.IsVisible && win.WindowState != WindowState.Minimized)
        {
            win.Hide();
            return;
        }

        win.Show();
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        win.Activate();
        win.Topmost = true;
        win.Topmost = false;
    }

    private static void HandleRestart()
    {
        if (Application.Current?.MainWindow is not Window win) return;

        var answer = System.Windows.MessageBox.Show(win,
            "重启 Steam？（会先关闭所有 Steam 进程，再重新启动）" + Environment.NewLine +
            "正在下载的游戏会被中断。",
            "Ctrl+Alt+R", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);

        if (answer != System.Windows.MessageBoxResult.Yes) return;

        Toast.Show("正在重启 Steam…", "info", 4000);
        _ = Task.Run(() =>
        {
            try
            {
                SteamHardRestart.KillSteam();
                Thread.Sleep(600);
                AccountService.StartSteam();
                Toast.Show("Steam 已重启", "ok", 4000);
            }
            catch (Exception ex) { Toast.Show("重启失败：" + ex.Message, "error", 5000); }
        });
    }

    private static void HandleClean()
    {
        if (Application.Current?.MainWindow is not Window win) return;

        var (bytes, folders) = SteamHealth.DownloadCacheSize();
        if (folders == 0)
        {
            Toast.Show("没有未完成的下载缓存，不用清理", "ok", 4000);
            return;
        }

        var answer = System.Windows.MessageBox.Show(win,
            $"清理下载缓存？（约 {CacheCleaner.Human(bytes)}）" + Environment.NewLine +
            "已下完的游戏不受影响；没下完的部分要重新下。",
            "Ctrl+Alt+C", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);

        if (answer != System.Windows.MessageBoxResult.Yes) return;

        var removed = 0;
        foreach (var lib in SteamHealth.LibraryFolders())
        {
            var dir = System.IO.Path.Combine(lib.Path, "steamapps", "downloading");
            if (!System.IO.Directory.Exists(dir)) continue;
            try
            {
                foreach (var d in System.IO.Directory.GetDirectories(dir))
                {
                    try { System.IO.Directory.Delete(d, true); removed++; } catch { }
                }
                foreach (var f in System.IO.Directory.GetFiles(dir))
                {
                    try { System.IO.File.Delete(f); removed++; } catch { }
                }
            }
            catch { }
        }

        Toast.Show($"已清理 {removed} 项（约 {CacheCleaner.Human(bytes)}）", "ok", 6000);
    }

    /// <summary>窗口关闭时注销，避免热键残留。</summary>
    public static void Detach()
    {
        try
        {
            foreach (var id in Registered)
            {
                try { UnregisterHotKey(_hwnd, id); } catch { }
            }
            Registered.Clear();
            _source?.RemoveHook(WndProc);
            _source = null;
            _hwnd = IntPtr.Zero;
        }
        catch { }
    }
}
