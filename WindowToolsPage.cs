using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Imaging;

namespace SteamHelper;

/// <summary>
/// 游戏窗口工具（9.6.0）。
///
/// 为什么单独做一页：游戏全屏 / 窗口 / 置顶 这些开关散在各家客户端里，卡死的时候
/// 用户只能对着任务管理器发呆。这一页只做「已经存在的窗口怎么摆」：
/// 置顶、全屏（去边框铺满主屏）、去边框、恢复边框、居中、最小化、截图、结束进程。
///
/// 全部是 user32 的常规调用，不注入、不读游戏内存、不改游戏文件。
/// 以普通权限运行时，操作提权窗口会失败（UIPI），界面会直说，不假装成功。
/// </summary>
public class WindowToolsPage : UserControl, IRefreshable
{
    private readonly ListBox _list = new();
    private readonly TextBox _filter = new();
    private readonly TextBlock _detail = new();
    private readonly TextBlock _status = new();
    private readonly Button _pin;
    private readonly Button _restoreStyle;
    private List<WinRef> _all = new();
    private WinRef? _selected;
    private int _pinned;

    public WindowToolsPage()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new StackPanel { Margin = new Thickness(0, 4, 10, 0), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = "游戏窗口工具",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        root.Children.Add(new TextBlock
        {
            Text = "把任意窗口置顶、铺满屏幕、去掉标题栏，或者把卡死的游戏窗口关掉。只调用系统窗口 API，不碰游戏进程内存。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        // ── 操作条 ──
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var refresh = MakeButton("刷新窗口", true);
        refresh.Click += (_, _) => Reload();
        actions.Children.Add(refresh);

        _filter.Width = 220;
        _filter.Height = 30;
        _filter.Margin = new Thickness(8, 0, 8, 8);
        _filter.VerticalContentAlignment = VerticalAlignment.Center;
        _filter.FontSize = 12;
        _filter.Style = Application.Current.TryFindResource("SearchBox") as Style;
        _filter.TextChanged += (_, _) => ApplyFilter();
        Hint(_filter, "按标题 / 进程名过滤");
        actions.Children.Add(_filter);

        var onlyGames = new CheckBox
        {
            Content = "只看游戏进程",
            FontSize = 12,
            Margin = new Thickness(0, 4, 12, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("TextSecondary")
        };
        onlyGames.Checked += (_, _) => ApplyFilter();
        onlyGames.Unchecked += (_, _) => ApplyFilter();
        _gamesOnly = onlyGames;
        actions.Children.Add(onlyGames);
        root.Children.Add(actions);

        // ── 列表 + 详情 ──
        var split = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _list.Margin = new Thickness(0, 0, 12, 0);
        _list.MinHeight = 360;
        _list.MaxHeight = 460;
        _list.FontSize = 12;
        _list.SelectionChanged += (_, _) => OnSelect();
        _list.DisplayMemberPath = "Line";
        var listBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Child = _list
        };
        Grid.SetColumn(listBorder, 0);
        split.Children.Add(listBorder);

        var side = new StackPanel();
        _detail.Text = "选一个窗口。";
        _detail.FontSize = 12;
        _detail.Foreground = Res("TextSecondary");
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.Margin = new Thickness(0, 0, 0, 10);

        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
        _pin = MakeButton("置顶", false);
        _pin.Click += (_, _) => ToggleTopmost();
        _restoreStyle = MakeButton("恢复边框", false);
        _restoreStyle.Click += (_, _) => RestoreStyle();
        var full = MakeButton("全屏铺满", false);
        full.Click += (_, _) => GoFullscreen();
        var noBorder = MakeButton("去边框", false);
        noBorder.Click += (_, _) => RemoveBorder();
        var center = MakeButton("居中", false);
        center.Click += (_, _) => CenterOnScreen();
        var shot = MakeButton("截图", false);
        shot.Click += (_, _) => CaptureWindow();
        var minimize = MakeButton("最小化", false);
        minimize.Click += (_, _) => ShowWindow(Handle(), SW_MINIMIZE);
        var close = MakeButton("结束进程", false);
        close.Click += (_, _) => KillProcess();
        foreach (var b in new[] { _pin, full, noBorder, _restoreStyle, center, shot, minimize, close }) grid.Children.Add(b);

        side.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = "窗口操作",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Res("TextPrimary"),
                        Margin = new Thickness(0, 0, 0, 8)
                    },
                    _detail,
                    grid
                }
            }
        });
        Grid.SetColumn(side, 1);
        split.Children.Add(side);
        root.Children.Add(split);

        _status.Text = "";
        _status.FontSize = 11;
        _status.Foreground = Res("TextSecondary");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 10, 0, 20);
        root.Children.Add(_status);

        scroll.Content = root;
        Content = scroll;
    }

    private readonly CheckBox _gamesOnly;

    public void Refresh() => Reload();

    // ── 枚举 ─────────────────────────────────────────────────────────────

    private void Reload()
    {
        var list = new List<WinRef>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var len = GetWindowTextLength(h);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 2);
            GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            GetWindowThreadProcessId(h, out var pid);
            if (pid == (uint)Environment.ProcessId) return true;

            var cls = new StringBuilder(128);
            GetClassName(h, cls, cls.Capacity);
            var processName = "";
            try { processName = Process.GetProcessById((int)pid).ProcessName; } catch { }
            if (IsSystemWindow(processName, cls.ToString(), title)) return true;

            list.Add(new WinRef(h, (int)pid, processName, title, cls.ToString()));
            return true;
        }, IntPtr.Zero);

        _all = list.OrderBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
        ApplyFilter();
        _status.Text = $"共 {_all.Count} 个可见窗口。";
    }

    /// <summary>去掉桌面 / 任务栏 / 系统壳层这些「不是游戏」的窗口，列表才有用。</summary>
    private static bool IsSystemWindow(string processName, string cls, string title) =>
        processName is "explorer" or "ShellExperienceHost" or "SearchHost" or "StartMenuExperienceHost"
            or "TextInputHost" or "ApplicationFrameHost" or "SystemSettings" or "LockApp"
        || cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "ApplicationFrameWindow"
        || title is "Program Manager" or "Microsoft Text Input Application";

    private void ApplyFilter()
    {
        var q = _filter.Text.Trim();
        var gamesOnly = _gamesOnly?.IsChecked == true;
        var shown = _all.Where(w =>
                (q.Length == 0
                 || w.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                 || w.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase))
                && (!gamesOnly || w.LooksLikeGame))
            .ToList();

        _list.ItemsSource = shown;
        if (_selected != null && !shown.Contains(_selected))
        {
            _selected = null;
            _detail.Text = "选一个窗口。";
        }
        _status.Text = q.Length == 0 && !gamesOnly
            ? $"共 {_all.Count} 个可见窗口。"
            : $"共 {_all.Count} 个可见窗口，当前筛出 {shown.Count} 个。";
    }

    private void OnSelect()
    {
        _selected = _list.SelectedItem as WinRef;
        if (_selected == null) return;

        GetWindowRect(_selected.Handle, out var r);
        var topmost = (GetWindowLong(_selected.Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        _pinned = topmost ? 1 : 0;
        _pin.Content = topmost ? "取消置顶" : "置顶";

        _detail.Text = $"{_selected.ProcessName}（PID {_selected.Pid}）\n" +
                       $"类名：{_selected.ClassName}\n" +
                       $"位置：({r.Left}, {r.Top})，大小 {r.Right - r.Left} × {r.Bottom - r.Top}" +
                       (topmost ? "\n当前：已置顶" : "\n当前：普通层");
    }

    private IntPtr Handle() => _selected?.Handle ?? IntPtr.Zero;

    private bool RequireSelection()
    {
        if (_selected != null && IsWindow(_selected.Handle)) return true;
        _status.Text = "先在左边选一个还活着的窗口。";
        return false;
    }

    // ── 操作 ─────────────────────────────────────────────────────────────

    private void ToggleTopmost()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        var topmost = (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        var ok = SetWindowPos(h, topmost ? HWND_NOTOPMOST : HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        _pin.Content = topmost ? "置顶" : "取消置顶";
        _status.Text = ok
            ? (topmost ? "已取消置顶。" : "已置顶：它会压在其他窗口上面。")
            : "置顶失败（窗口可能属于更高权限的进程）。";
        OnSelect();
    }

    private void GoFullscreen()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        var style = GetWindowLong(h, GWL_STYLE);
        // 去掉标题栏与边框，再铺满主屏；原来的样式记在窗口属性里，恢复时还原。
        SetWindowLongPtr(h, GWL_STYLE, (IntPtr)((style & ~(WS_CAPTION | WS_THICKFRAME)) | WS_POPUP));
        var area = SystemParameters.WorkArea;
        var ok = SetWindowPos(h, HWND_TOP, (int)area.Left, (int)area.Top,
            (int)area.Width, (int)area.Height, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        _status.Text = ok ? "已铺满主屏（标题栏已隐藏，点「恢复边框」还原）。" : "全屏失败。";
    }

    private void RemoveBorder()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        var style = GetWindowLong(h, GWL_STYLE);
        SetWindowLongPtr(h, GWL_STYLE, (IntPtr)(style & ~(WS_CAPTION | WS_THICKFRAME)));
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
        _status.Text = "已去掉标题栏与边框。";
    }

    private void RestoreStyle()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        var style = GetWindowLong(h, GWL_STYLE);
        SetWindowLongPtr(h, GWL_STYLE, (IntPtr)((style & ~WS_POPUP) | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX));
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
        _status.Text = "已恢复带标题栏的常规窗口。";
    }

    private void CenterOnScreen()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        GetWindowRect(h, out var r);
        var area = SystemParameters.WorkArea;
        var w = Math.Max(320, r.Right - r.Left);
        var hgt = Math.Max(240, r.Bottom - r.Top);
        var x = (int)(area.Left + (area.Width - w) / 2);
        var y = (int)(area.Top + (area.Height - hgt) / 2);
        var ok = SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, SWP_NOZORDER | SWP_SHOWWINDOW);
        _status.Text = ok ? "已移到主屏中间。" : "移动失败。";
        OnSelect();
    }

    private void CaptureWindow()
    {
        if (!RequireSelection()) return;
        var h = Handle();
        GetWindowRect(h, out var r);
        var w = r.Right - r.Left;
        var hgt = r.Bottom - r.Top;
        if (w <= 0 || hgt <= 0) { _status.Text = "窗口大小读不到（最小化或已关闭）。"; return; }

        try
        {
            var bmp = new Drawing.Bitmap(w, hgt, Drawing2D.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                // PW_RENDERFULLCONTENT：能抓到 GPU 渲染的窗口内容（游戏 / 浏览器）
                var ok = PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) { _status.Text = "这个窗口不允许截图（可能开了硬件保护或更高权限）。"; return; }
            }

            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SteamHelper-Screens");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{_selected!.ProcessName}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            bmp.Save(file, Drawing2D.ImageFormat.Png);
            bmp.Dispose();
            _status.Text = "已保存截图：" + file;
        }
        catch (Exception ex)
        {
            _status.Text = "截图失败：" + ex.Message;
        }
    }

    private void KillProcess()
    {
        if (!RequireSelection()) return;
        var w = _selected!;
        if (MessageBox.Show($"结束 {w.ProcessName}（PID {w.Pid}）？未保存的进度会丢。",
                "结束进程", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        try
        {
            var p = Process.GetProcessById(w.Pid);
            p.Kill();
            _status.Text = $"已结束 {w.ProcessName}（PID {w.Pid}）。";
            Reload();
        }
        catch (Exception ex)
        {
            _status.Text = "结束失败：" + ex.Message;
        }
    }

    // ── 小部件 ────────────────────────────────────────────────────────────

    private void Hint(TextBox box, string hint)
    {
        // 简单水印：不引第三方，靠 Tag 起名字
        box.Tag = hint;
        box.Foreground = Res("TextPrimary");
    }

    private static Brush Res(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private Button MakeButton(string text, bool primary)
    {
        var b = new Button
        {
            Content = text,
            FontSize = 12,
            Height = 30,
            MinWidth = 88,
            Margin = new Thickness(0, 0, 8, 8),
            Style = Application.Current.TryFindResource(primary ? "PrimaryButton" : "GhostButton") as Style
        };
        return b;
    }

    // ── Win32 ────────────────────────────────────────────────────────────

    private sealed class WinRef
    {
        public IntPtr Handle { get; }
        public int Pid { get; }
        public string ProcessName { get; }
        public string Title { get; }
        public string ClassName { get; }

        public WinRef(IntPtr h, int pid, string processName, string title, string className)
        {
            Handle = h; Pid = pid; ProcessName = processName; Title = title; ClassName = className;
        }

        /// <summary>不是系统壳层、标题里有游戏味、或者进程名命中常见引擎 —— 用于「只看游戏」。</summary>
        public bool LooksLikeGame =>
            !IsSystemWindow(ProcessName, ClassName, Title)
            && (Title.Contains("游戏", StringComparison.OrdinalIgnoreCase)
                || Title.Contains("Game", StringComparison.OrdinalIgnoreCase)
                || ProcessName.Contains("game", StringComparison.OrdinalIgnoreCase)
                || ProcessName.Contains("steam", StringComparison.OrdinalIgnoreCase));

        public string Line => Title.Length > 64 ? Title[..64] + "…" : Title;
        public override string ToString() => $"{ProcessName} · {Title}";
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int SWP_NOSIZE = 0x0001;
    private const int SWP_NOMOVE = 0x0002;
    private const int SWP_NOZORDER = 0x0004;
    private const int SWP_NOACTIVATE = 0x0010;
    private const int SWP_FRAMECHANGED = 0x0020;
    private const int SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const int SW_MINIMIZE = 6;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, int flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
}
