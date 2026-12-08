using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamHelper;

/// <summary>
/// 本地成就读写（9.6.0）。
///
/// 原理和 Steam Achievement Manager 一样：借用游戏自带的那份 steam_api64.dll，
/// 以目标 appid 初始化 Steam 客户端接口，再调 ISteamUserStats 的
/// GetAchievementName / SetAchievement / StoreStats。全程在本进程内完成，
/// 不注入游戏、不改 Steam 文件、不碰 userdata 里的加密缓存。
///
/// 三条硬约束（做不到就说做不到，不装作成功）：
///  · Steam 必须在运行且已登录；
///  · 目标游戏必须是「已安装」——dll 得从它的安装目录里借，装都没装就没有 dll；
///  · 每台机器上的 dll 导出版本不完全一样，所以接口版本用 012 → 011 逐个试。
/// </summary>
public static class SteamStats
{
    public sealed class AchievementInfo
    {
        public string Name { get; set; } = "";
        public bool Achieved { get; set; }
        public uint UnlockTime { get; set; }
        public string StateText => Achieved
            ? (UnlockTime > 0
                ? "已解锁 " + DateTimeOffset.FromUnixTimeSeconds(UnlockTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "已解锁")
            : "未解锁";
    }

    public sealed class Result
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = "";
        public List<AchievementInfo> Items { get; set; } = new();
    }

    /// <summary>读某游戏的成就：名字、是否解锁、解锁时间。</summary>
    public static Result Read(long appId)
    {
        var result = new Result();
        var dll = FindApiDll(appId, out var why);
        if (dll == null)
        {
            result.Message = why;
            return result;
        }

        var api = new Api(dll, appId);
        try
        {
            if (!api.Init(out var err))
            {
                result.Message = $"init 失败：{err}（用的 dll：{dll}）";
                return result;
            }

            var stats = api.UserStats;
            if (stats == IntPtr.Zero)
            {
                result.Message = "拿不到 Steam 的成就接口（这台机器的 steam_api64.dll 不导出 STEAMUSERSTATS_INTERFACE_VERSION012/011）。";
                return result;
            }

            api.RequestStats(stats);

            var count = api.GetNumAchievements(stats);
            for (uint i = 0; i < count; i++)
            {
                var name = api.GetAchievementName(stats, i);
                if (string.IsNullOrEmpty(name)) continue;
                api.GetAchievementAndUnlockTime(stats, name, out var achieved, out var at);
                result.Items.Add(new AchievementInfo { Name = name, Achieved = achieved, UnlockTime = at });
            }

            result.Ok = true;
            result.Message = result.Items.Count == 0
                ? "这个号没有这款游戏的成就记录：可能是没买 / 没同步，也可能这款游戏本来就没有成就。"
                : $"读到 {result.Items.Count} 个成就，其中 {result.Items.Count(a => a.Achieved)} 个已解锁。";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "读成就出错：" + ex.Message;
            return result;
        }
        finally
        {
            api.Dispose();
        }
    }

    /// <summary>把列出来的成就逐个设成已解锁，最后 StoreStats 提交。</summary>
    public static Result UnlockAll(long appId, IReadOnlyList<string> names)
    {
        var result = new Result();
        if (names.Count == 0) { result.Message = "没有要解锁的成就。"; return result; }

        var dll = FindApiDll(appId, out var why);
        if (dll == null) { result.Message = why; return result; }

        var api = new Api(dll, appId);
        try
        {
            if (!api.Init(out var err)) { result.Message = "init 失败：" + err; return result; }
            var stats = api.UserStats;
            if (stats == IntPtr.Zero) { result.Message = "拿不到 Steam 的成就接口，无法写入。"; return result; }

            api.RequestStats(stats);

            var okCount = 0;
            var failed = new List<string>();
            foreach (var name in names)
            {
                if (api.SetAchievement(stats, name)) okCount++;
                else failed.Add(name);
            }

            var stored = api.StoreStats(stats);
            result.Ok = stored && okCount > 0;
            result.Message = !stored
                ? $"设置了 {okCount} 个，但 Steam 没接受提交（可能没联网 / 还没登录）。重开 Steam 再看。"
                : (failed.Count == 0
                    ? $"已解锁 {okCount} 个成就并提交，重开游戏能看到。"
                    : $"已解锁 {okCount} 个，{failed.Count} 个失败（名字对不上，通常是这个游戏用了加密成就名）。");
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "写成就出错：" + ex.Message;
            return result;
        }
        finally
        {
            api.Dispose();
        }
    }

    /// <summary>
    /// 把列出来的成就清回「未解锁」，再 StoreStats 提交。
    /// 注意：Steam 服务端的成就记录是不可撤销的，这个动作能清掉的是本机缓存，
    /// 重进游戏或下一次同步后，账号里确实拿过的成就仍会回来 —— 界面与文档都这么说，不承诺「永久清掉」。
    /// </summary>
    public static Result ClearAll(long appId, IReadOnlyList<string> names)
    {
        var result = new Result();
        if (names.Count == 0) { result.Message = "没有要清除的成就。"; return result; }

        var dll = FindApiDll(appId, out var why);
        if (dll == null) { result.Message = why; return result; }

        var api = new Api(dll, appId);
        try
        {
            if (!api.Init(out var err)) { result.Message = "init 失败：" + err; return result; }
            var stats = api.UserStats;
            if (stats == IntPtr.Zero) { result.Message = "拿不到 Steam 的成就接口。"; return result; }

            api.RequestStats(stats);

            var okCount = 0;
            foreach (var name in names) if (api.ClearAchievement(stats, name)) okCount++;

            var stored = api.StoreStats(stats);
            result.Ok = stored && okCount > 0;
            result.Message = !stored
                ? $"清了 {okCount} 个，但 Steam 没接受提交（可能没联网 / 还没登录）。"
                : $"已把 {okCount} 个成就清回未解锁并提交。注意：Steam 服务端拿过的成就收不回去，重进游戏可能又回来。";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "清成就出错：" + ex.Message;
            return result;
        }
        finally { api.Dispose(); }
    }

    /// <summary>从游戏安装目录找 steam_api64.dll（只认 64 位那一份，原因写在 why 里）。</summary>
    private static string? FindApiDll(long appId, out string why)
    {
        why = "";
        try
        {
            var game = LibraryService.LoadAll().FirstOrDefault(g => g.AppId == appId);
            if (game == null)
            {
                why = "本机游戏库里找不到这个 appid，确认一下填得对不对。";
                return null;
            }
            if (!game.Installed || string.IsNullOrEmpty(game.Path) || !Directory.Exists(game.Path))
            {
                why = "这个游戏本机没装（没装就没有可以借用的 steam_api64.dll）。";
                return null;
            }

            var candidates = new List<string>();
            var direct = Path.Combine(game.Path, "steam_api64.dll");
            if (File.Exists(direct)) candidates.Add(direct);
            candidates.AddRange(Directory.GetFiles(game.Path, "steam_api64.dll", SearchOption.AllDirectories));

            // 只认导出 SteamAPI_InitFlat 的那一份：同一台机器上不同游戏的 dll 版本并不一样，
            // 拿错了只会得到一句「太老的版本」的假结论。
            foreach (var file in candidates.Distinct())
            {
                if (HasInitFlat(file)) return file;
            }

            // 目录里只有 32 位的 steam_api.dll：本工具是 64 位进程，加载不了，直说而不是含糊一句「找不到」。
            var has32 = File.Exists(Path.Combine(game.Path, "steam_api.dll")) ||
                        Directory.GetFiles(game.Path, "steam_api.dll", SearchOption.AllDirectories).Length > 0;
            why = candidates.Count == 0 && has32
                ? "这个游戏只有 32 位的 steam_api.dll，本工具是 64 位进程，读不了这份。"
                : candidates.Count == 0
                    ? "这个游戏的目录里没有 steam_api64.dll（有的游戏把 Steam 接口编进了主程序）。"
                    : "这个游戏的 steam_api64.dll 太老，没有读取成就的接口。";
            return null;
        }
        catch (Exception ex)
        {
            why = "找 steam_api64.dll 出错：" + ex.Message;
            return null;
        }
    }

    private static bool HasInitFlat(string dllPath)
    {
        var module = IntPtr.Zero;
        try
        {
            module = LoadLibrary(dllPath);
            return module != IntPtr.Zero && GetProcAddress(module, "SteamAPI_InitFlat") != IntPtr.Zero;
        }
        catch { return false; }
        finally { if (module != IntPtr.Zero) FreeLibrary(module); }
    }

    /// <summary>
    /// 一次 init → 用 → shutdown 的封装。dll 复制到临时目录再加载：
    /// 一来 steam_api64.dll 只从「当前目录」读 steam_appid.txt，
    /// 二来不在游戏目录里留下任何文件。
    /// </summary>
    private sealed class Api : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _dllPath;
        private IntPtr _module;
        private bool _inited;
        private readonly long _appId;

        public IntPtr UserStats { get; private set; }

        public Api(string sourceDll, long appId)
        {
            _appId = appId;
            _tempDir = Path.Combine(Path.GetTempPath(), "SteamHelper-stats-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempDir);
            _dllPath = Path.Combine(_tempDir, Path.GetFileName(sourceDll));
            File.Copy(sourceDll, _dllPath, true);
            File.WriteAllText(Path.Combine(_tempDir, "steam_appid.txt"), appId.ToString());
        }

        public bool Init(out string error)
        {
            error = "";
            try
            {
                Environment.SetEnvironmentVariable("SteamAppId", _appId.ToString());
                Environment.SetEnvironmentVariable("SteamGameId", _appId.ToString());
                SetCurrentDirectory(_tempDir);

                _module = LoadLibrary(_dllPath);
                if (_module == IntPtr.Zero)
                {
                    error = "加载 " + Path.GetFileName(_dllPath) + " 失败（错误码 " + Marshal.GetLastWin32Error() + "）";
                    return false;
                }

                var initFlat = GetExport("SteamAPI_InitFlat");
                if (initFlat == IntPtr.Zero)
                {
                    error = "这份 steam_api64.dll 没有 SteamAPI_InitFlat（太老的版本）。";
                    return false;
                }

                var init = Marshal.GetDelegateForFunctionPointer<InitFlatFn>(initFlat);
                var errPtr = init(IntPtr.Zero);
                if (errPtr != IntPtr.Zero)
                {
                    error = Marshal.PtrToStringAnsi(errPtr) ?? "未知原因";
                    return false;
                }
                _inited = true;

                var getUser = GetExport("SteamAPI_GetHSteamUser");
                var findIface = GetExport("SteamInternal_FindOrCreateUserInterface");
                if (getUser == IntPtr.Zero || findIface == IntPtr.Zero)
                {
                    error = "这份 dll 没有 GetHSteamUser / FindOrCreateUserInterface。";
                    return false;
                }

                var user = Marshal.GetDelegateForFunctionPointer<GetHSteamUserFn>(getUser)();
                var find = Marshal.GetDelegateForFunctionPointer<FindIfaceFn>(findIface);

                foreach (var ver in new[] { "STEAMUSERSTATS_INTERFACE_VERSION012", "STEAMUSERSTATS_INTERFACE_VERSION011" })
                {
                    UserStats = find(user, ver);
                    if (UserStats != IntPtr.Zero) break;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public void RequestStats(IntPtr stats)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_RequestUserStats");
            if (p == IntPtr.Zero) return;
            var fn = Marshal.GetDelegateForFunctionPointer<RequestUserStatsFn>(p);
            var sid = SteamContext.SteamId64 > 0 ? (ulong)SteamContext.SteamId64 : 0UL;
            fn(stats, sid, (uint)_appId);

            // 把回调推几轮，让 stats 落到本地（不阻塞 UI：总共最多约 0.6 秒）
            var run = GetExport("SteamAPI_RunCallbacks");
            if (run == IntPtr.Zero) return;
            var runFn = Marshal.GetDelegateForFunctionPointer<RunCallbacksFn>(run);
            for (var i = 0; i < 6; i++)
            {
                runFn();
                Thread.Sleep(100);
            }
        }

        public uint GetNumAchievements(IntPtr stats)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_GetNumAchievements");
            if (p == IntPtr.Zero) return 0;
            return Marshal.GetDelegateForFunctionPointer<GetNumFn>(p)(stats);
        }

        public string GetAchievementName(IntPtr stats, uint index)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_GetAchievementName");
            if (p == IntPtr.Zero) return "";
            var fn = Marshal.GetDelegateForFunctionPointer<GetNameFn>(p);
            var ptr = fn(stats, index);
            return ptr == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(ptr) ?? "";
        }

        public void GetAchievementAndUnlockTime(IntPtr stats, string name, out bool achieved, out uint at)
        {
            achieved = false;
            at = 0;
            var p = GetExport("SteamAPI_ISteamUserStats_GetAchievementAndUnlockTime");
            if (p == IntPtr.Zero) return;
            var fn = Marshal.GetDelegateForFunctionPointer<GetAndTimeFn>(p);
            fn(stats, name, out var got, out at);
            achieved = got != 0;
        }

        public bool SetAchievement(IntPtr stats, string name)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_SetAchievement");
            if (p == IntPtr.Zero) return false;
            return Marshal.GetDelegateForFunctionPointer<SetAchFn>(p)(stats, name) != 0;
        }

        public bool ClearAchievement(IntPtr stats, string name)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_ClearAchievement");
            if (p == IntPtr.Zero) return false;
            return Marshal.GetDelegateForFunctionPointer<SetAchFn>(p)(stats, name) != 0;
        }

        public bool StoreStats(IntPtr stats)
        {
            var p = GetExport("SteamAPI_ISteamUserStats_StoreStats");
            if (p == IntPtr.Zero) return false;
            return Marshal.GetDelegateForFunctionPointer<StoreStatsFn>(p)(stats) != 0;
        }

        private IntPtr GetExport(string name) => GetProcAddress(_module, name);

        public void Dispose()
        {
            try
            {
                if (_inited)
                {
                    var p = GetExport("SteamAPI_Shutdown");
                    if (p != IntPtr.Zero) Marshal.GetDelegateForFunctionPointer<ShutdownFn>(p)();
                }
            }
            catch { }
            try { if (_module != IntPtr.Zero) FreeLibrary(_module); } catch { }
            try { SetCurrentDirectory(AppPaths.Root); } catch { }
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr InitFlatFn(IntPtr errMsgBuf);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetHSteamUserFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr FindIfaceFn(int hSteamUser, [MarshalAs(UnmanagedType.LPStr)] string version);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong RequestUserStatsFn(IntPtr self, ulong steamId, uint appId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RunCallbacksFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetNumFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetNameFn(IntPtr self, uint index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetAndTimeFn(IntPtr self, [MarshalAs(UnmanagedType.LPStr)] string name,
        out byte achieved, out uint at);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte SetAchFn(IntPtr self, [MarshalAs(UnmanagedType.LPStr)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte StoreStatsFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ShutdownFn();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetCurrentDirectory(string path);
}
