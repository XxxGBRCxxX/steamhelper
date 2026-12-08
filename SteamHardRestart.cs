using System.Diagnostics;

namespace SteamHelper;

/// <summary>
/// 硬重启 Steam：先普通杀，杀不掉就提权再杀一次（会弹 UAC）。
/// 收藏夹写盘前必须先让 steam.exe 真的退出，否则 Steam 退出时会把 cloud-storage 覆盖回去，
/// 表现就是「点了保存 / 加入，Steam 里还是老样子」。
/// </summary>
public static class SteamHardRestart
{
    // 这些进程都会碰 userdata（尤其 steamservice 会把 steam 重新拉起来、重新锁住 cloud-storage）
    private static readonly string[] Names =
    {
        "steam", "steamwebhelper", "steamservice", "steamerrorreporter",
        "steam_monitor", "gameoverlayui", "steamtours"
    };

    /// <summary>杀干净所有 Steam 进程。返回 true 表示 steam.exe 已经不在了。</summary>
    public static bool KillSteam(bool elevateIfNeeded = true)
    {
        // 反复杀：steamservice 会在主进程退出后把 steam / steamwebhelper 重新拉起，
        // 只杀一轮等于没杀。这里连杀三轮、每轮之间等 300ms，让守卫服务来不及复活。
        for (var round = 0; round < 3; round++)
        {
            KillOneRound();
            System.Threading.Thread.Sleep(300);
            if (AllGone()) break;
        }

        if (AllGone()) return true;

        if (WaitGone(24)) return true;          // 最多等 6 秒

        if (!elevateIfNeeded) return false;

        // 普通权限杀不掉（Steam 以更高权限运行）时，用 UAC 提权执行 taskkill
        try
        {
            var args = "/F /T " + string.Join(" ", Array.ConvertAll(Names, n => $"/IM {n}.exe"));
            var psi = new ProcessStartInfo("taskkill", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi)?.WaitForExit(15000);
        }
        catch
        {
            // 用户点了「否」或者提权失败：按没杀掉处理
            return false;
        }

        return WaitGone(32);                     // 再等 8 秒
    }

    /// <summary>只看 steam.exe：steamwebhelper 会被看门狗重拉，不能拿它判「Steam 还开着」。</summary>
    public static bool MainSteamRunning => Process.GetProcessesByName("steam").Length > 0;

    /// <summary>启动 Steam（已运行则什么都不做）。</summary>
    public static void StartSteam()
    {
        try
        {
            if (App_Settings_Running()) return;
        }
        catch { }

        AccountService.StartSteam();
    }

    private static bool App_Settings_Running()
        => Process.GetProcessesByName("steam").Length > 0;

    private static void KillOneRound()
    {
        foreach (var name in Names)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    /// <summary>只等 steam.exe 消失：steamwebhelper 会被看门狗立刻重拉，等它永远等不到。</summary>
    private static bool AllGone()
    {
        foreach (var n in Names)
            if (Process.GetProcessesByName(n).Length > 0) return false;
        return true;
    }

    private static bool WaitGone(int rounds)
    {
        for (var i = 0; i < rounds; i++)
        {
            if (Process.GetProcessesByName("steam").Length == 0) return true;
            Thread.Sleep(250);
        }
        return Process.GetProcessesByName("steam").Length == 0;
    }
}
