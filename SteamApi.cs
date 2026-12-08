using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SteamHelper;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

// ───────────────────────── Steam 环境 ─────────────────────────
public static class SteamContext
{
    public static string SteamPath { get; private set; } = "";
    public static string ConfigPath => Path.Combine(SteamPath, "config");
    public static long SteamId64 { get; private set; }

    /// <summary>Steam 装没装、登录信息读没读到。为 0 时 userdata 路径会拼出负数目录，必须先挡掉。</summary>
    public static long AccountId => SteamId64 > 76561197960265728L ? SteamId64 - 76561197960265728L : 0;
    public static string PersonaName { get; private set; } = "";
    public static string AccountName { get; private set; } = "";
    public static int CellId { get; private set; }
    public static string UserDataPath => Path.Combine(SteamPath, "userdata", AccountId.ToString());
    public static string LocalConfigPath => Path.Combine(UserDataPath, "config", "localconfig.vdf");
    public static string AvatarPath => Path.Combine(ConfigPath, "avatarcache", SteamId64 + ".png");

    /// <summary>Steam 界面里的「好友代码」其实是 AccountID，不是 SteamID64。</summary>
    public static string FriendCode => SteamId64 > 76561197960265728L
        ? (SteamId64 - 76561197960265728L).ToString()
        : "";
    public static bool IsRunning
    {
        get
        {
            try
            {
                if (Process.GetProcessesByName("steam").Length > 0) return true;
            }
            catch
            {
                // 枚举被拒时退回下面的宽松检查
            }

            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (string.Equals(p.ProcessName, "steam", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.ProcessName, "steamwebhelper", StringComparison.OrdinalIgnoreCase)) return true;   // Steam 开着时必有 steamwebhelper   // 精确匹配：以前用 Contains，SteamHelper 自己也含 steam，导致永远显示「运行中」
                    }
                    catch
                    {
                        // 单个进程读不到就跳过
                    }
                }
            }
            catch
            {
                // 整体枚举失败
            }
            return false;
        }
    }

    public static void Reload()
    {
        var previousId = SteamId64;
        SteamPath = FindSteamPath();
        SteamId64 = 0;
        PersonaName = "";
        AccountName = "";
        CellId = 0;

        var loginUsers = Path.Combine(ConfigPath, "loginusers.vdf");
        if (File.Exists(loginUsers))
        {
            try
            {
                var root = Vdf.ParseFile(loginUsers);
                if (root.TryGetValue("users", out var u) && u is Dictionary<string, object> users)
                {
                    foreach (var (key, value) in users)
                    {
                        if (value is not Dictionary<string, object> entry) continue;

                        var idText = Vdf.Str(entry, "SteamID");
                        if (string.IsNullOrEmpty(idText)) idText = key;
                        if (!long.TryParse(idText, out var id) || id < 76561197960265728L) continue;

                        var isRecent = Vdf.Str(entry, "MostRecent") == "1";
                        if (isRecent || SteamId64 == 0)
                        {
                            SteamId64 = id;
                            PersonaName = Vdf.Str(entry, "PersonaName");
                            AccountName = Vdf.Str(entry, "AccountName");
                            if (isRecent) break;
                        }
                    }
                }
            }
            catch
            {
                // 登录信息读不到时保持空值，界面会显示“未找到 Steam 账号”
            }
        }

        var cfg = Path.Combine(ConfigPath, "config.vdf");
        if (File.Exists(cfg))
        {
            try
            {
                var root = Vdf.ParseFile(cfg);
                var install = Vdf.Obj(root, "InstallConfigStore");
                var software = install != null ? Vdf.Obj(install, "Software") : null;
                var valve = software != null ? Vdf.Obj(software, "Valve") : null;
                var steam = valve != null ? Vdf.Obj(valve, "Steam") : null;
                if (steam != null)
                    CellId = (int)Vdf.Long(steam, "CurrentCellID");
            }
            catch
            {
                // 同上
            }
        }

        // 换账号后，旧账号的「已购」不能继续算在新账号头上（否则库 = 两个账号并集、估值虚高）。
        if (SteamId64 != previousId && SteamId64 > 0)
            LibraryService.ClearOwnedCache();
    }

    private static string FindSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var p = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                return p.Replace('/', '\\');
        }
        catch
        {
            // 注册表读不到就试默认路径
        }
        var fallback = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(fallback) ? fallback : "";
    }

    public static void LaunchGame(long appId)
        => Shell.Open($"steam://rungameid/{appId}");

    public static void LaunchStore(long appId)
        => Shell.Open($"https://store.steampowered.com/app/{appId}/");

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{path}\"", UseShellExecute = true });
    }
}

public static class Shell
{
    public static void Open(string target)
    {
        var isUrl = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        // 1) 首选交给系统外壳：由默认浏览器打开。不再借 explorer.exe ——
        //    以管理员身份运行时 explorer.exe 会拒绝作为子进程启动（0xc0000142，弹「应用程序无法正常启动」）。
        if (isUrl)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return;
            }
            catch { }

            // 2) 有的机器上资源管理器关联被改坏，用 cmd 的 start 走一遍关联
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c start \"\" \"{target}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return;
            }
            catch { }

            try { Toast.Show("打不开这个网址（可以先复制到浏览器）：" + target, "error", 7000); } catch { }
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            try { Toast.Show("打开失败：" + target + " · " + ex.Message, "error", 6000); } catch { }
        }
    }
}
public static class Format
{
    public static string Bytes(double v)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:F0} {units[i]}" : $"{v:F1} {units[i]}";
    }

    public static string Speed(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static string Duration(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} 小时 {t.Minutes} 分";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} 分钟";
        return $"{(int)t.TotalSeconds} 秒";
    }

    /// <summary>把时刻写成「HH:mm」；跨到明天时补「明天」（凌晨下完的场合）。</summary>
    public static string Clock(DateTime at)
    {
        var now = DateTime.Now;
        var sameDay = at.Date == now.Date;
        var tail = at.ToString("HH:mm");
        return sameDay ? tail : ("明天 " + tail);
    }
}

// ───────────────────────── 游戏条目 ─────────────────────────
public class GameEntry : Observable
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string LibraryRoot { get; set; } = "";
    public bool Installed { get; set; }
    public long SizeOnDisk { get; set; }

    /// <summary>appmanifest 里的 LastUpdated（Unix 秒）：Steam 最近一次更新这个游戏的时间。</summary>
    public long LastUpdatedUnix { get; set; }
    public long LastPlayedUnix { get; set; }
    public int PlaytimeMinutes { get; set; }
    public int StateFlags { get; set; }
    public DateTime AddedAt { get; set; }
    public bool Hidden { get; set; }
    public bool IsFamily { get; set; }

    private long _bytesDownloaded;
    public long BytesDownloaded
    {
        get => _bytesDownloaded;
        set
        {
            if (!Set(ref _bytesDownloaded, value)) return;
            Raise(nameof(Progress));
            Raise(nameof(EtaText));
        }
    }

    private long _bytesToDownload;
    public long BytesToDownload
    {
        get => _bytesToDownload;
        set
        {
            if (!Set(ref _bytesToDownload, value)) return;
            Raise(nameof(Progress));
            Raise(nameof(EtaText));
        }
    }

    public double Progress => BytesToDownload <= 0 ? 0 : Math.Clamp((double)BytesDownloaded / BytesToDownload * 100, 0, 100);
    public string ProgressText => BytesToDownload <= 0 ? "等待中" : $"{Progress:F1}%";

    private double _speedBytes;
    public double SpeedBytes
    {
        get => _speedBytes;
        set
        {
            if (!Set(ref _speedBytes, value)) return;
            Raise(nameof(SpeedText));
            Raise(nameof(EtaText));
        }
    }

    public string SpeedText => _speedBytes <= 0 ? "" : Format.Speed(_speedBytes);

    /// <summary>
    /// 这一行的预计剩余（9.7.2）：剩下多少字节、按当前速度还要多久。
    /// 速度拿不到、或者剩余已经为 0 时返回空串，不做估算（宁可不显示也不给假数字）。
    /// </summary>
    public string EtaText
    {
        get
        {
            long left = BytesToDownload - BytesDownloaded;
            if (left <= 0 || _speedBytes <= 0) return "";
            var span = TimeSpan.FromSeconds(left / _speedBytes);
            return $"剩余 {Format.Duration(span)} · 预计 {Format.Clock(DateTime.Now + span)}";
        }
    }

    public bool IsDownloading => (StateFlags & (8 | 256 | 512 | 1024)) != 0;

    public bool IsActivelyDownloading => (StateFlags & (256 | 512 | 1024)) != 0;

    public string Path => string.IsNullOrEmpty(LibraryRoot) ? "" : System.IO.Path.Combine(LibraryRoot, "steamapps", "common", InstallDir);

    public string SizeText
    {
        get
        {
            if (BytesToDownload > 0 && BytesDownloaded < BytesToDownload)
                return $"{Format.Bytes(BytesDownloaded)} / {Format.Bytes(BytesToDownload)}";
            if (SizeOnDisk <= 0) return "—";
            return SizeOnDisk >= 1L << 30
                ? $"{SizeOnDisk / 1024.0 / 1024 / 1024:F1} GB"
                : $"{SizeOnDisk / 1024.0 / 1024:F0} MB";
        }
    }

    public string PlaytimeText => PlaytimeMinutes <= 0 ? "未玩过" : PlaytimeMinutes >= 60
        ? $"{PlaytimeMinutes / 60.0:F1} 小时"
        : $"{PlaytimeMinutes} 分钟";

    public string LastPlayedText => LastPlayedUnix <= 0 ? "从未启动"
        : DateTimeOffset.FromUnixTimeSeconds(LastPlayedUnix).ToLocalTime().ToString("yyyy-MM-dd");

    private ImageSource? _cover;
    public string? CoverPathOverride { get; set; }
    public double ReleaseSort { get; set; }

    public ImageSource? Cover
    {
        get
        {
            if (_cover == null)
                _cover = !string.IsNullOrEmpty(CoverPathOverride) && File.Exists(CoverPathOverride)
                    ? CoverLoader.LoadFile(CoverPathOverride)
                    : CoverLoader.Load(AppId);
            return _cover;
        }
    }
}

public static class CoverLoader
{
    // 并发字典：封面在后台线程解码后写、UI 线程读；普通 Dictionary 会被并发写坏（偶发崩溃/封面不再出现）。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, ImageSource?> Cache = new();

    // 简易 LRU：440 宽的封面一张约 1MB，400 个游戏全留在内存就是 400MB+。
    // 只保留最近 160 张，超出的按插入顺序淘汰（淘汰后滚回去会重新从本地文件解码，不影响正确性）。
    private const int MaxCachedCovers = 160;
    private static readonly Queue<long> Order = new();

    private static void Put(long appId, ImageSource? image)
    {
        Cache[appId] = image;
        if (image == null) return;

        lock (Order)
        {
            Order.Enqueue(appId);
            while (Order.Count > MaxCachedCovers)
            {
                var old = Order.Dequeue();
                if (old == appId) continue;
                Cache.TryRemove(old, out _);
            }
        }
    }

    public static ImageSource? Load(long appId)
    {
        if (Cache.TryGetValue(appId, out var cached)) return cached;

        string? path = FindLocal(appId);
        if (path != null)
        {
            try
            {
                var bmp = Decode(path);
                Put(appId, bmp);
                return bmp;
            }
            catch
            {
                // 封面损坏就当没有
            }
        }

        Put(appId, null);
        _ = DownloadAsync(appId);
        return null;
    }

    /// <summary>只查内存缓存，不碰磁盘/网络 —— 列表渲染先用它，没命中再异步补。</summary>
    public static bool TryGetCached(long appId, out ImageSource? image)
        => Cache.TryGetValue(appId, out image);

    /// <summary>在后台线程解码封面，别把 400 张一次性解在 UI 线程上。</summary>
    public static async Task<ImageSource?> LoadAsync(long appId)
    {
        if (Cache.TryGetValue(appId, out var cached)) return cached;

        var path = FindLocal(appId);
        if (path == null)
        {
            Cache.TryAdd(appId, null);
            return null;
        }

        try
        {
            var bmp = await Task.Run(() => Decode(path));
            Put(appId, bmp);
            return bmp;
        }
        catch
        {
            Put(appId, null);
            return null;
        }
    }

    /// <summary>统一解码：440 宽、OnLoad、Freeze（可跨线程安全返回）。</summary>
    private static BitmapImage Decode(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 440;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static ImageSource? LoadFile(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 440;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindLocal(long appId)
    {
        var dir = System.IO.Path.Combine(SteamContext.SteamPath, "appcache", "librarycache", appId.ToString());
        if (!Directory.Exists(dir)) return null;
        foreach (var name in new[] { "library_600x900.jpg", "library_600x900_2x.jpg", "library_header.jpg", "header.jpg", "logo.png" })
        {
            var p = System.IO.Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static readonly SemaphoreSlim CoverGate = new(6);

    private static async Task DownloadAsync(long appId)
    {
        await CoverGate.WaitAsync();
        try
        {
            // 依次尝试三种图：header 最全、capsule 次之、library 竖图兜底
            foreach (var file in new[] { "header.jpg", "capsule_616x353.jpg", "library_600x900.jpg" })
            {
                var url = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/{file}";
                var bytes = await Http.GetBytesAsync(url, TimeSpan.FromSeconds(8));
                if (bytes == null || bytes.Length < 512) continue;

                try
                {
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(bytes))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    Cache[appId] = bmp;
                    CoverLoaded?.Invoke(appId);
                    return;
                }
                catch
                {
                    // 这张图坏了，试下一种
                }
            }
        }
        catch
        {
            // 离线时没有封面就是没有
        }
        finally
        {
            CoverGate.Release();
        }
    }

    public static event Action<long>? CoverLoaded;

    public static ImageSource? Get(long appId) => Cache.TryGetValue(appId, out var v) ? v : null;
}

// ───────────────────────── 库 ─────────────────────────
public static class LibraryService
{
    // Web API 拿到的「全部已购」先存这里：LoadAll 只有 appmanifest（=已安装），
    // 不合并的话估值 / 统计 / 我的页永远只看到装了的那 24 个。
    private static readonly object _ownedLock = new();
    private static Dictionary<long, (string name, int minutes)> _owned = new();

    public static int OwnedCount => _owned.Count;

    public static void RememberOwned(IEnumerable<(long appId, string name, int minutes)> owned)
    {
        // 从现有缓存起手做合并：不同来源（Web API 406 / 社区页 401）给的集合不一样大，
        // 整表替换会让「同步登录态数据」之后游戏数从 406 掉到 401、时长也缩水。现在只增不减。
        Dictionary<long, (string name, int minutes)> map;
        lock (_ownedLock) { map = new Dictionary<long, (string, int)>(_owned); }
        foreach (var o in owned)
        {
            if (o.appId <= 0) continue;
            if (map.TryGetValue(o.appId, out var old))
            {
                // 已有：名字优先取非空，时长取更大的（社区页的累计时长常比 API 少）
                var nm = string.IsNullOrWhiteSpace(o.name) ? old.name : o.name;
                map[o.appId] = (nm, Math.Max(old.minutes, o.minutes));
            }
            else
            {
                map[o.appId] = (string.IsNullOrWhiteSpace(o.name) ? ("AppID " + o.appId) : o.name, o.minutes);
            }
        }
        if (map.Count > 0)
        {
            // 引用整体替换 + 加锁：后台线程写、UI 线程读，直接改同一个 Dictionary 会抛
            // "Operations that change non-concurrent collections must have exclusive access"
            lock (_ownedLock) { _owned = map; }
            Invalidate();   // 已购变了，LoadAll 的缓存要作废

            // 落盘：以前 _owned 只在内存里，重启就没了 —— 于是「先点库页才有 406、直接来估值就只有 24」，
            // 而且不同来源（API 406 / 社区页 401）先后到达时数字会来回跳。落盘后每次启动都有稳定基线。
            try
            {
                var file = System.IO.Path.Combine(AppPaths.Root, "owned.tsv");
                System.IO.Directory.CreateDirectory(AppPaths.Root);
                var sb = new System.Text.StringBuilder();
                foreach (var kv in map)
                    sb.Append(kv.Key).Append('\t').Append(kv.Value.name.Replace('\t', ' ')).Append('\t').Append(kv.Value.minutes).Append('\n');
                System.IO.File.WriteAllText(file, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    private static List<GameEntry>? _cache;
    private static DateTime _cacheAt;

    /// <summary>清掉 LoadAll 的缓存（已购列表变化时调用）。</summary>
    public static void Invalidate() { _cache = null; }

    /// <summary>
    /// 换账号 / 注销时清空「已购」缓存（内存 + 落盘的 owned.tsv）。
    /// 过去 _owned 只增不减，切换账号后旧账号的游戏仍被算成已购，库 = 两个账号的并集、估值虚高。
    /// </summary>
    public static void ClearOwnedCache()
    {
        lock (_ownedLock) { _owned = new Dictionary<long, (string name, int minutes)>(); }
        Invalidate();
        try
        {
            var file = System.IO.Path.Combine(AppPaths.Root, "owned.tsv");
            if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
        }
        catch { }
    }

    private static bool _retriedAfterEmpty;

    public static List<GameEntry> LoadAll()
    {
        // 缓存分钟数：设置里 0 表示「每次都重读」，过去 Math.Max(1, …) 会把它悄悄变成 1 分钟
        var ttl = App.Settings.Data.DataCacheMinutes;
        if (_cache != null && ttl > 0 && (DateTime.Now - _cacheAt).TotalMinutes < ttl) return _cache;

        // 启动先把上次落盘的已购读回来（只读一次，之后由 API / 社区页更新）
        if (_owned.Count == 0)
        {
            try
            {
                var file = System.IO.Path.Combine(AppPaths.Root, "owned.tsv");
                if (System.IO.File.Exists(file))
                {
                    var dict = new Dictionary<long, (string name, int minutes)>();
                    foreach (var line in System.IO.File.ReadAllLines(file))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length < 3) continue;
                        if (!long.TryParse(parts[0], out var id) || id <= 0) continue;
                        int.TryParse(parts[2], out var mins);
                        dict[id] = (parts[1], mins);
                    }
                    if (dict.Count > 0) lock (_ownedLock) { _owned = dict; }
                }
            }
            catch { }
        }

        var list = new List<GameEntry>();
        var roots = GetLibraryRoots();
        var local = LoadPlaytimeMap();

        foreach (var root in roots)
        {
            var appsDir = System.IO.Path.Combine(root, "steamapps");
            if (!Directory.Exists(appsDir)) continue;

            foreach (var acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
            {
                try
                {
                    var d = Vdf.ParseFile(acf);
                    var state = Vdf.Obj(d, "AppState");
                    if (state == null) continue;

                    var appId = Vdf.Long(state, "appid");
                    if (appId <= 0) continue;

                    var entry = new GameEntry
                    {
                        AppId = appId,
                        Name = Vdf.Str(state, "name"),
                        InstallDir = Vdf.Str(state, "installdir"),
                        LibraryRoot = root,
                        Installed = true,
                        SizeOnDisk = Vdf.Long(state, "SizeOnDisk"),
                        LastPlayedUnix = Vdf.Long(state, "LastPlayed"),
                        LastUpdatedUnix = Vdf.Long(state, "LastUpdated"),
                        StateFlags = (int)Vdf.Long(state, "StateFlags"),
                        BytesDownloaded = Vdf.Long(state, "BytesDownloaded"),
                        BytesToDownload = Vdf.Long(state, "BytesToDownload"),
                        AddedAt = File.GetCreationTime(acf)
                    };

                    if (local.TryGetValue(appId, out var pl))
                    {
                        entry.PlaytimeMinutes = pl.minutes;
                        if (entry.LastPlayedUnix == 0) entry.LastPlayedUnix = pl.lastPlayed;
                    }
                    list.Add(entry);
                }
                catch
                {
                    // 单个 manifest 坏了不影响其它游戏
                }
            }
        }

        // 同一 appid 可能出现在两个库目录里（移动过安装位置，旧目录残留 appmanifest）：
        // 过去这里不去重，库数量 / 估值 / 统计都会翻倍，列表里出现两张一样的卡。
        // 按「最近更新」留一条，其余丢弃。
        if (list.Count > 0)
        {
            list = list
                .GroupBy(g => g.AppId)
                .Select(g => g.OrderByDescending(x => x.LastUpdatedUnix).First())
                .ToList();
        }

        // 把 Web API 的已购并进来（没安装的也算进库）：库页自己会按 Installed 区分，
        // 但估值 / 统计 / 我的页以前只看到已安装的那 24 个，就是缺了这一步。
        Dictionary<long, (string name, int minutes)> ownedSnap;
        lock (_ownedLock) { ownedSnap = _owned; }

        if (ownedSnap.Count > 0)
        {
            // 用字典索引代替 list.FirstOrDefault（400+ 条时这里是 O(n²)）
            var byId = new Dictionary<long, GameEntry>(list.Count + ownedSnap.Count);
            foreach (var g in list) byId[g.AppId] = g;

            foreach (var kv in ownedSnap)
            {
                if (byId.TryGetValue(kv.Key, out var exist))
                {
                    // 已安装的游戏原本只用本地解析出来的时长，实测比 Steam 客户端少一截
                    // （三角洲：本地 1710.5h / API 1838.8h）。两者取大，别让本地口径把时长吃掉。
                    if (kv.Value.minutes > exist.PlaytimeMinutes)
                        exist.PlaytimeMinutes = kv.Value.minutes;
                    continue;
                }

                var entry = new GameEntry
                {
                    AppId = kv.Key,
                    Name = kv.Value.name,
                    PlaytimeMinutes = kv.Value.minutes,
                    Installed = false
                };
                list.Add(entry);
                byId[kv.Key] = entry;
            }
        }


        // 一条已安装都没解析到，多半是 Steam 路径在启动早期还没就绪：
        // 重载路径并跳过缓存重建一次，免得「已安装 0 个」被缓存住。
        if (!_retriedAfterEmpty && list.Count > 0 && list.All(g => !g.Installed))
        {
            _retriedAfterEmpty = true;
            try { SteamContext.Reload(); } catch { }
            _cache = null;
            var retry = LoadAll();
            _retriedAfterEmpty = false;
            if (retry.Any(g => g.Installed)) return retry;
            _cache = retry; _cacheAt = DateTime.Now;
            return retry;
        }

        _cache = list; _cacheAt = DateTime.Now;
        return list;
    }

    public static List<string> GetLibraryRoots()
    {
        var roots = new List<string>();
        var main = SteamContext.SteamPath;
        if (string.IsNullOrEmpty(main)) return roots;

        var file = System.IO.Path.Combine(main, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(file)) { roots.Add(main); return roots; }

        try
        {
            var root = Vdf.ParseFile(file);
            if (root.TryGetValue("libraryfolders", out var lf) && lf is Dictionary<string, object> folders)
            {
                foreach (var (key, value) in folders)
                {
                    if (value is not Dictionary<string, object> lib) continue;
                    var path = Vdf.Str(lib, "path");
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    path = path.Replace("\\\\", "\\");
                    if (Directory.Exists(path)) roots.Add(path);
                }
            }
        }
        catch
        {
            // 解析失败就退回主目录
        }

        if (roots.Count == 0) roots.Add(main);
        return roots;
    }

    public static Dictionary<long, (int minutes, long lastPlayed)> LoadPlaytimeMapPublic() => LoadPlaytimeMap();

    private static Dictionary<long, (int minutes, long lastPlayed)> LoadPlaytimeMap()
    {
        var map = new Dictionary<long, (int, long)>();
        var path = SteamContext.LocalConfigPath;
        if (!File.Exists(path)) return map;

        try
        {
            var root = Vdf.ParseFile(path);
            var store = Vdf.Obj(root, "UserLocalConfigStore") ?? root;
            var software = Vdf.Obj(store, "Software");
            var valve = software != null ? Vdf.Obj(software, "Valve") : null;
            var steam = valve != null ? Vdf.Obj(valve, "Steam") : null;
            var apps = steam != null ? Vdf.Obj(steam, "apps") : null;
            if (apps == null) return map;

            foreach (var (key, value) in apps)
            {
                if (!long.TryParse(key, out var appId)) continue;
                if (value is not Dictionary<string, object> app) continue;
                var minutes = (int)Vdf.Long(app, "Playtime");
                var last = Vdf.Long(app, "LastPlayed");
                map[appId] = (minutes, last);
            }
        }
        catch
        {
            // 本地配置读不出来时，游玩时长显示为 0
        }
        return map;
    }

    public static void RefreshDownloadProgress(List<GameEntry> games)
    {
        foreach (var g in games)
        {
            if (!g.Installed) continue;
            var acf = System.IO.Path.Combine(g.LibraryRoot, "steamapps", $"appmanifest_{g.AppId}.acf");
            if (!File.Exists(acf)) continue;
            try
            {
                var d = Vdf.ParseFile(acf);
                var s = Vdf.Obj(d, "AppState");
                if (s == null) continue;
                g.BytesDownloaded = Vdf.Long(s, "BytesDownloaded");
                g.BytesToDownload = Vdf.Long(s, "BytesToDownload");
                g.StateFlags = (int)Vdf.Long(s, "StateFlags");
                g.SizeOnDisk = Vdf.Long(s, "SizeOnDisk");
            }
            catch
            {
                // 正在写入的 manifest 可能读失败，跳过这一秒
            }
        }
    }

    public static string? FindExecutable(GameEntry g)
    {
        if (!Directory.Exists(g.Path)) return null;
        try
        {
            var exes = Directory.EnumerateFiles(g.Path, "*.exe", SearchOption.AllDirectories)
                .Where(p => !Path.GetFileName(p).Contains("unins", StringComparison.OrdinalIgnoreCase))
                .Where(p => !Path.GetFileName(p).Contains("vcredist", StringComparison.OrdinalIgnoreCase))
                .Where(p => !p.Contains("\\_CommonRedist\\", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (exes.Count == 0) return null;

            var normalized = new string(g.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var best = exes.FirstOrDefault(p =>
            {
                var f = new string(Path.GetFileNameWithoutExtension(p).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                return f.Length > 2 && (f == normalized || normalized.Contains(f) || f.Contains(normalized));
            });
            if (best != null) return best;

            return exes.OrderByDescending(p => new FileInfo(p).Length).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}

// ───────────────────────── HTTP ─────────────────────────
public static class Http
{
    private static readonly HttpClient Direct = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(6)
    })
    { Timeout = TimeSpan.FromSeconds(10) };

    private static readonly HttpClient LocalProxy = CreateLocalProxy();

    private static HttpClient CreateLocalProxy()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            ConnectCallback = async (ctx, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(new DnsEndPoint("127.0.0.1", 443), ct);
                return new NetworkStream(socket, true);
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                TargetHost = "store.steampowered.com"
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public static async Task<string?> GetStringAsync(string url, TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            return await Direct.GetStringAsync(url, cts.Token);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]?> GetBytesAsync(string url, TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            return await Direct.GetByteArrayAsync(url, cts.Token);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>商店接口：直连不通时借本机 Steam++ 的 443 反代（若有）。</summary>
    /// <summary>带 Cookie 的 GET：先借本机 443 反代，失败再直连。</summary>
    public static async Task<string?> ProxyGetAsync(string url, string cookie, TimeSpan timeout, bool ajax = false)
    {
        var uri = new Uri(url);

        HttpClient MakeClient(bool viaProxy)
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(4)
            };
            if (viaProxy)
            {
                handler.ConnectCallback = async (ctx, ct) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    await socket.ConnectAsync(new DnsEndPoint("127.0.0.1", 443), ct);
                    return new NetworkStream(socket, true);
                };
                handler.SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    TargetHost = uri.Host
                };
            }
            return new HttpClient(handler) { Timeout = timeout };
        }

        foreach (var viaProxy in new[] { true, false })
        {
            try
            {
                using var client = MakeClient(viaProxy);
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                // cookie 可能是「只有 steamLoginSecure 的值」，也可能是抓下来的整串 Cookie
                var cookieHeader = cookie.Contains("=", StringComparison.Ordinal)
                    ? cookie
                    : $"steamLoginSecure={cookie}";

                // Steam 的商店接口大多要求 sessionid 这个 Cookie 存在，缺了会被当成未登录
                if (!cookieHeader.Contains("sessionid", StringComparison.OrdinalIgnoreCase))
                    cookieHeader += "; sessionid=" + Session.SessionIdPlaceholder;

                if (!cookieHeader.Contains("steamCountry", StringComparison.OrdinalIgnoreCase))
                    cookieHeader += "; steamCountry=CN%7C" + Convert.ToHexString(Guid.NewGuid().ToByteArray()).Substring(0, 32);

                req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
                if (ajax)
                {
                    // 愿望单等接口只有在“看起来像 XHR”时才回 JSON，否则给整页 HTML
                    req.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
                    req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                    req.Headers.TryAddWithoutValidation("Referer", "https://store.steampowered.com/wishlist/");
                }
                req.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) continue;
                var text = await resp.Content.ReadAsStringAsync();
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
            catch
            {
                // 换下一种方式
            }
        }
        return null;
    }

    public static async Task<string?> StoreGetAsync(string pathAndQuery, TimeSpan timeout)
    {
        var direct = await GetStringAsync("https://store.steampowered.com" + pathAndQuery, TimeSpan.FromSeconds(4));
        if (direct != null) return direct;
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            return await LocalProxy.GetStringAsync("https://store.steampowered.com" + pathAndQuery, cts.Token);
        }
        catch
        {
            return null;
        }
    }
}

// ───────────────────────── 成就 ─────────────────────────
public static class Achievements
{
    public static async Task<(int unlocked, int total)> GetAsync(long appId, string key, long steamId)
    {
        if (string.IsNullOrWhiteSpace(key) || steamId <= 0) return (0, 0);
        var json = await Http.GetStringAsync(
            $"https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v1/?key={key}&steamid={steamId}&appid={appId}&l=schinese",
            TimeSpan.FromSeconds(12));
        if (json == null) return (0, 0);

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("playerstats", out var ps)) return (0, 0);
            if (ps.TryGetProperty("success", out var ok) && !ok.GetBoolean()) return (0, 0);
            if (!ps.TryGetProperty("achievements", out var list) || list.ValueKind != JsonValueKind.Array) return (0, 0);

            int total = 0, unlocked = 0;
            foreach (var a in list.EnumerateArray())
            {
                total++;
                if (a.TryGetProperty("achieved", out var got) && got.GetInt32() == 1) unlocked++;
            }
            return (unlocked, total);
        }
        catch
        {
            return (0, 0);
        }
    }
}

// ───────────────────────── 商店信息 ─────────────────────────
public class AppDetails
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public string ShortDescription { get; set; } = "";
    public string DetailedDescription { get; set; } = "";
    public string HeaderImage { get; set; } = "";
    public string Developers { get; set; } = "";
    public string Publishers { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string Genres { get; set; } = "";
    public string Categories { get; set; } = "";
    public string Price { get; set; } = "";
    public string OriginalPrice { get; set; } = "";
    public int DiscountPercent { get; set; }
    public string PackageId { get; set; } = "";
    public string StoreUrl => $"https://store.steampowered.com/app/{AppId}";
    public bool Loaded { get; set; }
}

public static class StoreService
{
    // 并发字典：取详情是 8 路并发，UI 线程同时读；普通 Dictionary 并发写会坏掉（偶发崩溃 / 缓存永远不更新）
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, AppDetails> Cache = new();
    private static readonly string CacheFile = Path.Combine(AppPaths.CacheDir, "appdetails.json");

    static StoreService()
    {
        try
        {
            AppPaths.Ensure();

            // 标签格式升级到 v2（并入商店「类型 + 分类」）：老缓存直接丢掉重抓一次
            var verFile = Path.Combine(AppPaths.CacheDir, "tags.version3");
            var version = File.Exists(verFile) ? File.ReadAllText(verFile).Trim() : "";
            if (version != "2")
            {
                try { if (File.Exists(TagFile)) File.Delete(TagFile); } catch { }
                try { if (File.Exists(TriedFile)) File.Delete(TriedFile); } catch { }
                try { File.WriteAllText(verFile, "2"); } catch { }
            }
            if (File.Exists(CacheFile))
            {
                var dict = JsonSerializer.Deserialize<Dictionary<long, AppDetails>>(File.ReadAllText(CacheFile));
                if (dict != null) foreach (var (k, v) in dict) Cache[k] = v;
            }
            if (File.Exists(TagFile))
            {
                var tags = JsonSerializer.Deserialize<Dictionary<long, List<string>>>(File.ReadAllText(TagFile));
                if (tags != null) foreach (var (k, v) in tags) TagCache[k] = v;
                if (File.Exists(TriedFile))
                {
                    var tried = JsonSerializer.Deserialize<List<long>>(File.ReadAllText(TriedFile));
                    if (tried != null) foreach (var id in tried) TriedTags.Add(id);
                }
            }
        }
        catch
        {
            // 缓存坏了重建
        }
    }

    public static AppDetails? GetCached(long appId) => Cache.TryGetValue(appId, out var d) ? d : null;

    public static async Task<AppDetails> GetAsync(long appId, bool force = false)
    {
        if (!force && Cache.TryGetValue(appId, out var cached) && cached.Loaded) return cached;

        var json = await Http.StoreGetAsync($"/api/appdetails?appids={appId}&l=schinese&cc=cn", TimeSpan.FromSeconds(9));
        var result = new AppDetails { AppId = appId };
        if (json != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement.GetProperty(appId.ToString());
                if (root.TryGetProperty("success", out var ok) && ok.GetBoolean() &&
                    root.TryGetProperty("data", out var data))
                {
                    result.Name = Str(data, "name");
                    result.ShortDescription = Str(data, "short_description");
                    result.DetailedDescription = StripHtml(Str(data, "detailed_description"));
                    result.HeaderImage = Str(data, "header_image");
                    result.Developers = Join(data, "developers");
                    result.Publishers = Join(data, "publishers");
                    if (data.TryGetProperty("release_date", out var rd)) result.ReleaseDate = Str(rd, "date");
                    result.Genres = JoinNames(data, "genres");
                    result.Categories = JoinNames(data, "categories");
                    if (data.TryGetProperty("price_overview", out var po))
                    {
                        result.Price = Str(po, "final_formatted");
                        result.OriginalPrice = Str(po, "initial_formatted");
                        if (po.TryGetProperty("discount_percent", out var dp) && dp.TryGetInt32(out var pv))
                            result.DiscountPercent = pv;
                    }
                    else if (data.TryGetProperty("is_free", out var free) && free.GetBoolean())
                        result.Price = "免费";
                    if (data.TryGetProperty("package_groups", out var pg) &&
                        pg.ValueKind == JsonValueKind.Array && pg.GetArrayLength() > 0 &&
                        pg[0].TryGetProperty("subs", out var subs) &&
                        subs.ValueKind == JsonValueKind.Array && subs.GetArrayLength() > 0 &&
                        subs[0].TryGetProperty("packageid", out var pid))
                    {
                        result.PackageId = pid.ValueKind == JsonValueKind.Number
                            ? pid.GetInt64().ToString()
                            : pid.GetString() ?? "";
                    }

                    result.Loaded = true;
                }
            }
            catch
            {
                // 结构不符就当没取到
            }
        }

        Cache[appId] = result;
        _ = SaveCacheAsync();
        return result;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Join(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? string.Join("、", v.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)))
            : "";

    private static string JoinNames(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? string.Join("、", v.EnumerateArray().Select(x => Str(x, "description")).Where(x => x != ""))
            : "";

    // 抓标签是多线程写、界面同时在读：用 ConcurrentDictionary，避免枚举时被改坏
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, List<string>> TagCache = new();

    /// <summary>标签名 → Steam tagid（从商店页 InitAppTagModal 里抓到的）。按标签检索时用得上。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TagIdMap = new(StringComparer.OrdinalIgnoreCase);

    private static string TagIdFile => Path.Combine(AppPaths.CacheDir, "tags-ids.json");

    /// <summary>把标签名换成 tagid；没有就回 0。</summary>
    public static int GetTagId(string name)
    {
        LoadTagIdsOnce();
        return TagIdMap.TryGetValue(name.Trim(), out var id) ? id : 0;
    }

    private static bool _tagIdsLoaded;

    private static void LoadTagIdsOnce()
    {
        if (_tagIdsLoaded) return;
        _tagIdsLoaded = true;
        try
        {
            if (!File.Exists(TagIdFile)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(TagIdFile));
            if (map == null) return;
            foreach (var (k, v) in map) if (v > 0) TagIdMap[k] = v;
        }
        catch { }
    }

    /// <summary>标签池落盘时顺带存 tagid 表。</summary>
    private static void SaveTagIds()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.CacheDir);
            var snapshot = TagIdMap.ToDictionary(kv => kv.Key, kv => kv.Value);
            if (snapshot.Count == 0) return;
            _ = Task.Run(() =>
            {
                try { File.WriteAllText(TagIdFile, JsonSerializer.Serialize(snapshot)); } catch { }
            });
        }
        catch { }
    }
    private static readonly string TagFile = Path.Combine(AppPaths.CacheDir, "tags.json");
    private static readonly string TriedFile = Path.Combine(AppPaths.CacheDir, "tags-tried.json");
    private static readonly HashSet<long> TriedTags = new();

    /// <summary>这个 appid 是否已经抓过一次（成功或失败都算，避免反复重试同一条死链）。</summary>
    public static bool HasTriedTags(long appId) => TriedTags.Contains(appId);

    public static IReadOnlyList<string> GetCachedTags(long appId)
        => TagCache.TryGetValue(appId, out var t) ? t : Array.Empty<string>();

    /// <summary>抓商店页的社区标签（appdetails 不返回，只能解析页面上的 app_tag）。</summary>
    public static async Task<List<string>> GetTagsAsync(long appId, bool force = false)
    {
        if (!force && TagCache.TryGetValue(appId, out var cached)) return cached;

        var tags = new List<string>();
        var html = await Http.StoreGetAsync($"/app/{appId}/?l=schinese", TimeSpan.FromSeconds(9));
        if (html != null)
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         html, "<a[^>]*class=[\"']app_tag[\"']?[^>]*>\\s*([^<]{1,40}?)\\s*</a>"))
            {
                var tag = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                if (tag.Length is > 0 and < 30 && !tags.Contains(tag)) tags.Add(tag);
            }
        }

        // 社区标签真正在页面的 InitAppTagModal(...) 里（app_tag 的 a 标签常常是空的），
        // 这里专门把那一段里的 name 抽出来，才是「第一人称射击 / 立体声」这类真标签。
        if (html != null)
        {
            try
            {
                var at = html.IndexOf("InitAppTagModal", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    var seg = html.Substring(at, Math.Min(30000, html.Length - at));

                    // 这一段里既有 tagid 也有 name，成对抓下来存进 tags-ids.json：
                    // 之后「按标签检索」就能直接用 tagid 打 Steam 的 tags= 参数，比关键词准
                    foreach (System.Text.RegularExpressions.Match pair in System.Text.RegularExpressions.Regex.Matches(
                        seg, "\"tagid\"\\s*:\\s*(\\d{1,9})[^}]*?\"name\"\\s*:\\s*\"([^\"]{1,40})\""))
                    {
                        if (int.TryParse(pair.Groups[1].Value, out var tagId) && tagId > 0)
                        {
                            var rawName = pair.Groups[2].Value;
                            var decoded = System.Text.RegularExpressions.Regex.Replace(rawName, @"\\\\u([0-9a-fA-F]{4})",
                                mm => ((char)Convert.ToInt32(mm.Groups[1].Value, 16)).ToString());
                            decoded = WebUtility.HtmlDecode(decoded).Trim();
                            if (decoded.Length is > 0 and < 40 && !decoded.Contains("\\u"))
                                TagIdMap[decoded] = tagId;
                        }
                    }
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                        seg, "\"name\"\\s*:\\s*\"([^\"]{1,30})\""))
                    {
                        var raw = m.Groups[1].Value;
                        var tag = System.Text.RegularExpressions.Regex.Replace(raw, @"\\\\u([0-9a-fA-F]{4})", mm => ((char)Convert.ToInt32(mm.Groups[1].Value, 16)).ToString());
                        tag = WebUtility.HtmlDecode(tag).Trim();
                        if (tag.Length is > 0 and < 30 && !tag.Contains("\\u") && !tags.Contains(tag)) tags.Add(tag);
                    }
                }
            }
            catch { }
        }

        // 无论社区标签有没有抓到，都把商店详情的「类型 + 分类」并进来：
        // 分类筛选（单人/多人/VR/支持手柄/包含成就）依赖这些词，只有社区标签时它永远匹配不到。
        try
        {
            var d = await GetAsync(appId);
            foreach (var part in (d.Genres + "、" + d.Categories)
                         .Split('、', StringSplitOptions.RemoveEmptyEntries))
            {
                var extra = part.Trim();
                if (extra.Length is > 0 and < 30 && !tags.Contains(extra)) tags.Add(extra);
            }
        }
        catch
        {
            // 详情取不到就只用社区标签
        }

        TagCache[appId] = tags;
        _ = SaveTagsAsync();
        return tags;
    }

    private static async Task SaveTagsAsync()
    {
        try
        {
            AppPaths.Ensure();
            // 序列化 + 落盘放后台：标签可能有几百个游戏 × 十几个标签，
            // 在 UI 线程上序列化会直接把界面卡住（"抓标签卡死"就是这个）
            var snapshot = TagCache.ToDictionary(kv => kv.Key, kv => kv.Value);
            _ = Task.Run(() =>
            {
                try { File.WriteAllText(TagFile, JsonSerializer.Serialize(snapshot)); }
                catch { }
            });
            await File.WriteAllTextAsync(TriedFile, JsonSerializer.Serialize(TriedTags.ToList()));
        }
        catch
        {
            // 缓存写不进去不影响筛选
        }
    }

    public static string StripHtml(string html)    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = System.Text.RegularExpressions.Regex.Replace(html, "<br\\s*/?>", "\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, "<.*?>", "");
        text = WebUtility.HtmlDecode(text);
        text = System.Text.RegularExpressions.Regex.Replace(text, "\n{3,}", "\n\n");
        return text.Trim();
    }

    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private static DateTime _lastSave = DateTime.MinValue;

    private static async Task SaveCacheAsync()
    {
        // 防抖 + 串行：每取一个 appdetails 就整表写一次，400 个游戏会写几百次、互相覆盖。
        // 现在最多每 2 秒写一次，且同一时刻只有一个写线程。
        if ((DateTime.Now - _lastSave).TotalSeconds < 2) return;
        if (!await SaveGate.WaitAsync(0)) return;
        try
        {
            _lastSave = DateTime.Now;
            AppPaths.Ensure();
            var snapshot = Cache.ToDictionary(kv => kv.Key, kv => kv.Value);
            var json = JsonSerializer.Serialize(snapshot);
            var tmp = CacheFile + ".tmp";
            await File.WriteAllTextAsync(tmp, json);
            File.Move(tmp, CacheFile, true);   // 原子替换：写一半退出不会留下坏缓存
        }
        catch
        {
            // 缓存写不进去不影响功能
        }
        finally
        {
            SaveGate.Release();
        }
    }
}
