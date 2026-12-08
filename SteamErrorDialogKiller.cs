using System.Runtime.InteropServices;
using System.Text;

namespace SteamHelper;

/// <summary>
/// 自动关掉 Steam 自己弹出的「Steam 错误」对话框（标题就是「Steam 错误 / Steam Error」）。
/// 那个框的根因是 steamwebhelper 以受限令牌写不进 Valve 注册表键，会一直挡在屏幕中央；
/// 我们只给那个窗口发 WM_CLOSE（等于点它的 ×），不去杀进程，避免影响正在跑的游戏/下载。
/// </summary>
public static class SteamErrorDialogKiller
{
    private const int WM_CLOSE = 0x0010;
    private static CancellationTokenSource? _cts;
    private static int _closedCount;

    public static int ClosedCount => _closedCount;

    public static void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { CloseOnce(); } catch { }
                try { await Task.Delay(2000, token); } catch { break; }
            }
        });
    }

    public static void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
    }

    /// <summary>扫一遍当前所有顶层窗口，把 Steam 的错误框关掉。</summary>
    public static void CloseOnce()
    {
        var targets = new List<IntPtr>();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            var sb = new StringBuilder(256);
            if (GetWindowText(hwnd, sb, sb.Capacity) <= 0) return true;
            var title = sb.ToString();

            var isSteamError =
                title.Contains("Steam 错误", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Steam Error", StringComparison.OrdinalIgnoreCase);

            if (isSteamError) targets.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        foreach (var hwnd in targets)
        {
            // 只对 Steam 自己的进程发关闭消息：
            // 过去看到标题含「Steam 错误」就直接 Kill 弹框所属进程，等于任何标题碰巧带这几个字的
            // 程序都会被本工具杀掉；而且注释写的是「只发 WM_CLOSE、不杀进程」，与实现自相矛盾。
            try
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == 0) continue;

                System.Diagnostics.Process proc;
                try { proc = System.Diagnostics.Process.GetProcessById((int)pid); }
                catch { continue; }   // 进程已经退出

                using (proc)
                {
                    if (!IsSteamProcess(proc.ProcessName)) continue;

                    // 同一进程 10 分钟内最多关 3 次：Steam 的看门狗会反复重弹同一个框，
                    // 无上限地关会变成两边拉锯，反而更耗资源。
                    if (!AllowClose((int)pid)) continue;

                    PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    _closedCount++;
                }
            }
            catch { }
        }
    }

    /// <summary>只处理 Steam 客户端自己的进程（steam / steamwebhelper / steamservice）。</summary>
    private static bool IsSteamProcess(string name)
        => name.Equals("steam", StringComparison.OrdinalIgnoreCase)
           || name.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase)
           || name.Equals("steamservice", StringComparison.OrdinalIgnoreCase);

    private static readonly Dictionary<int, (int Count, DateTime First)> ClosedByPid = new();
    private static readonly object ClosedLock = new();

    private static bool AllowClose(int pid)
    {
        lock (ClosedLock)
        {
            var now = DateTime.Now;
            if (!ClosedByPid.TryGetValue(pid, out var entry) || (now - entry.First).TotalMinutes > 10)
                entry = (0, now);

            if (entry.Count >= 3) return false;

            ClosedByPid[pid] = (entry.Count + 1, entry.First);
            return true;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
