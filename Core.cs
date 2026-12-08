using System.IO;

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace SteamHelper;

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SteamHelper");

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string HostsBackupDir => Path.Combine(Root, "hosts-backup");
    public static string CacheDir => Path.Combine(Root, "cache");

    public static void Ensure()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(HostsBackupDir);
        Directory.CreateDirectory(CacheDir);
    }
}

// ───────────────────────── 设置 ─────────────────────────
public class FakeGame
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Note { get; set; } = "";
    public string Manifest { get; set; } = "";
}

public class IdleEntry
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "Always";   // Always | Hours | UntilTotal
    public double Hours { get; set; } = 2;
    public double TargetHours { get; set; } = 10;
    public double AccruedMinutes { get; set; }
}

public class AppSettings
{
    public string ThemeMode { get; set; } = "System";     // Light | Dark | System
    public string Accent { get; set; } = "#3F7DF6";
    public string Background { get; set; } = "";          // 空 = 跟随主题
    public bool Acrylic { get; set; } = true;
    public bool ShowSidebar { get; set; } = true;
    public string ApiKey { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string PersonaName { get; set; } = "";
    public string PowerAction { get; set; } = "None";     // None | Shutdown | Sleep | Hibernate
    public bool AutoRestoreHosts { get; set; } = true;
    public bool AutoBoost { get; set; }
    public List<string> BoostLines { get; set; } = new();
    public bool KeepAwake { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool RestoreHostsOnExit { get; set; } = true;   // 退出时把 hosts 还原（去掉本程序写的段）
    public bool AskCloseOnce { get; set; } = true;   // 第一次关闭时问「托盘还是退出」
    public bool SystemNotifications { get; set; }
    public double BackgroundOpacity { get; set; } = 0.9;
    public string BackgroundImage { get; set; } = "";
    public bool AccentFollowSystem { get; set; }
    public string UiFont { get; set; } = "";
    public string SteamLaunchArgs { get; set; } = "";
    public bool BlockSteamAutoUpdate { get; set; }
    public string AiBaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string AiKey { get; set; } = "";
    public string AiModel { get; set; } = "deepseek-chat";
    public int Launches { get; set; }          // 启动次数
    /// <summary>启动后自动补标签 / 分类 / 成就（默认开）。</summary>
    public bool AutoFetchOnStart { get; set; } = true;
    /// <summary>分类与收藏里游戏行是否显示封面与时长（false = 只显示名字）。</summary>
    public bool CollectionsDetailed { get; set; } = false;   // 默认简洁模式（只有名字）
        public bool AutoCollapsePrefix { get; set; } = true;     // 收藏夹列表按 A/B 前缀自动折叠
        public bool AutoSyncAccount { get; set; } = true;        // 每 30 分钟自动同步一次余额 / 点数
        public int DataCacheMinutes { get; set; } = 30;          // 游戏库等数据的缓存时长（分钟）
        public bool DealsHideOwned { get; set; } = true;         // 购买页默认隐藏已拥有的游戏
        public int PriceAlertPercent { get; set; } = 50;         // 愿望单降价多少 % 才提醒
        public bool HotKeysEnabled { get; set; } = true;         // 全局热键 Ctrl+Alt+S/R/C
        public bool RandomPickUntouchedOnly { get; set; } = true;  // 「随机一个」是否只在没玩过的游戏里挑
        public string BackgroundEffect { get; set; } = "None";      // 窗口背景特效：None/Transparent/Blur/Acrylic/Mica
    public long UsageMinutes { get; set; }     // 累计使用分钟
    public int LibraryPageSize { get; set; } = 50;   // 库每页数量（0 = 不分页）
    public bool Onboarded { get; set; }
    /// <summary>「加入群聊」弹窗是否已经自动弹过（首次启动弹一次）。</summary>
    public bool GroupInviteShown { get; set; }
    public bool StartupSync { get; set; }   // 启动时自动同步（默认关）
    public bool RunAsAdmin { get; set; }   // 默认普通权限；需要时在设置里打开或让操作单独提权   // default: start elevated
    public bool HeadlessRender { get; set; } = true;
    /// <summary>允许用无界面浏览器读余额/点数（关掉就只走纯 HTTP，读不到直接显示提示）。</summary>
    public bool HeadlessBalance { get; set; } = true;
    public bool BgMusicEnabled { get; set; }
    public double MusicVolume { get; set; } = 0.5;
    public string MusicMode { get; set; } = "顺序";
    public List<string> MusicFiles { get; set; } = new();
    public int MusicIndex { get; set; }
    public double WindowOpacity { get; set; } = 0.8;
    public bool HostsApplied { get; set; }

    /// <summary>加速页勾选的分组（AccelGroup.Key）。空 = 用各分组的默认值。</summary>
    public List<string> AccelGroups { get; set; } = new();
    public bool HideOnHosts { get; set; }
    public Dictionary<string, string> Renamed { get; set; } = new();
    public Dictionary<string, string> Covers { get; set; } = new();
    public List<long> HiddenApps { get; set; } = new();
    public List<FakeGame> FakeGames { get; set; } = new();
    public List<IdleEntry> IdleGames { get; set; } = new();

    // ---- 网络守护 / 校园网守护（9.7.2） ----

    /// <summary>后台网络守护：周期探测外网与认证服务器，变化时通知。</summary>
    public bool NetGuardEnabled { get; set; } = true;
    /// <summary>探测周期（秒），最小 10。</summary>
    public int NetGuardIntervalSec { get; set; } = 30;
    /// <summary>掉线 / 恢复时弹通知（下载页与托盘都看这个开关）。</summary>
    public bool DownloadWatchNotify { get; set; } = true;
    /// <summary>校园网守护：外网断但认证服务器通时自动重登。</summary>
    public bool CampusGuardEnabled { get; set; }
    /// <summary>认证服务器（深澜 SRun 门户）地址，默认与 08-campus-net 一致。</summary>
    public string CampusServer { get; set; } = "172.16.154.130";
    public string CampusUser { get; set; } = "";
    public string CampusPass { get; set; } = "";
    /// <summary>srun_login.js 的路径；空 = 自动在 tools/ 与 campus/ 下找。</summary>
    public string CampusScript { get; set; } = "";
    /// <summary>node.exe 的路径；空 = 走 PATH。</summary>
    public string CampusNode { get; set; } = "";
    /// <summary>两次自动重登的最小间隔（分钟），防止把认证服务器打成风控。</summary>
    public int CampusRetryMinutes { get; set; } = 60;
}

public class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string FilePath => AppPaths.SettingsFile;
    public AppSettings Data { get; private set; } = new();

    public static SettingsStore Load()
    {
        AppPaths.Ensure();
        var s = new SettingsStore();
        try
        {
            if (File.Exists(FilePath))
                s.Data = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch
        {
            s.Data = new AppSettings();
        }
        return s;
    }

    public void Save()
    {
        try
        {
            AppPaths.Ensure();
            // 原子写：先写临时文件再替换，写到一半被杀掉也不会留下半份 settings.json
            // （半份 JSON 会导致下次启动所有设置回落默认值，用户会以为「设置没保存」）。
            var json = JsonSerializer.Serialize(Data, Json);
            var tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, FilePath, true);
        }
        catch
        {
            // 设置写失败不应让界面崩
        }
    }

    /// <summary>恢复默认设置（清除个人数据时用）。</summary>
    public void Reset()
    {
        Data = new AppSettings();
    }

    /// <summary>
    /// 从磁盘重新读一遍（导入迁移包之后必须调用）。
    /// 过去导入只覆盖了 settings.json 文件，内存里还是旧值，下一次任意 Save() 又把它写回去，
    /// 用户看到的「导入成功」几秒后就被静默撤销。
    /// </summary>
    public void Reload()
    {
        try
        {
            var fresh = Load();
            Data = fresh.Data;
        }
        catch
        {
            // 读不出来就保留当前内存值（至少不会把界面弄崩）
        }
    }
}

// ───────────────────────── 主题 ─────────────────────────
public static class ThemeManager
{
    public static bool IsDarkNow { get; private set; }
    public static event Action? ThemeChanged;

    public static bool SystemUsesDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var v = key?.GetValue("AppsUseLightTheme");
        return v is int i && i == 0;
    }

    public static void Apply(AppSettings s)
    {
        bool dark = s.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => SystemUsesDark()
        };
        IsDarkNow = dark;

        var accent = s.AccentFollowSystem
            ? SystemAccent(dark ? Color.FromRgb(0x5B, 0x8C, 0xFF) : Color.FromRgb(0x3F, 0x7D, 0xF6))
            : ParseColor(s.Accent, dark ? Color.FromRgb(0x5B, 0x8C, 0xFF) : Color.FromRgb(0x3F, 0x7D, 0xF6));

        Color bg = dark ? Color.FromRgb(0x17, 0x18, 0x1D) : Color.FromRgb(0xF2, 0xF3, 0xF8);
        Color panel = dark ? Color.FromRgb(0x22, 0x23, 0x29) : Colors.White;
        Color card = dark ? Color.FromRgb(0x2A, 0x2B, 0x33) : Colors.White;
        Color text = dark ? Color.FromRgb(0xF0, 0xF1, 0xF5) : Color.FromRgb(0x1B, 0x1B, 0x22);
        Color sub = dark ? Color.FromRgb(0x9A, 0x9B, 0xA8) : Color.FromRgb(0x6C, 0x6C, 0x7A);
        Color border = dark ? Color.FromRgb(0x3A, 0x3B, 0x46) : Color.FromRgb(0xE3, 0xE4, 0xEC);
        Color hover = dark ? Color.FromRgb(0x2F, 0x30, 0x39) : Color.FromRgb(0xEE, 0xF0, 0xF7);

        if (!string.IsNullOrWhiteSpace(s.Background))
            bg = ParseColor(s.Background, bg);

        var selected = Blend(bg, accent, dark ? 0.28 : 0.14);

        Set("AppBg", WithAlpha(bg, s.BackgroundOpacity));
        Set("PanelBg", WithAlpha(panel, s.Acrylic ? 0.80 : 1.0));
        Set("CardBg", WithAlpha(card, s.Acrylic ? 0.88 : 1.0));
        Set("DialogBg", panel);
        Set("TextPrimary", text);
        Set("TextSecondary", sub);
        Set("BorderSoft", border);
        Set("HoverBg", hover);
        Set("SelectedBg", selected);
        Set("AccentBrush", accent);
        Set("AccentSoft", WithAlpha(accent, 0.22));
        Set("ScrollThumb", WithAlpha(sub, dark ? 0.42 : 0.30));

        ThemeChanged?.Invoke();
    }

    private static void Set(string key, Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    public static Color ParseColor(string? hex, Color fallback)    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6)
                return Color.FromRgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16));
            if (s.Length == 8)
                return Color.FromArgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16),
                    Convert.ToByte(s[4..6], 16), Convert.ToByte(s[6..8], 16));
        }
        catch
        {
            // 非法色值回退
        }
        return fallback;
    }

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)(a * 255), c.R, c.G, c.B);

    /// <summary>读 Windows 强调色（DWM 里是 ABGR）。</summary>
    public static Color SystemAccent(Color fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int v)
            {
                var b = (byte)(v & 0xFF);
                var g = (byte)((v >> 8) & 0xFF);
                var r = (byte)((v >> 16) & 0xFF);
                if (r + g + b > 30) return Color.FromRgb(r, g, b);
            }
        }
        catch
        {
            // 读不到就用默认
        }
        return fallback;
    }

    public static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));
}

// ───────────────────────── 窗口特效 ─────────────────────────
public static class Backdrop
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(IntPtr hwnd, bool acrylic)
    {
        try
        {
            int round = 2;                                  // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

            int dark = ThemeManager.IsDarkNow ? 1 : 0;      // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            if (acrylic)
            {
                int type = 2;                               // DWMSBT_MAINWINDOW (Mica)
                DwmSetWindowAttribute(hwnd, 38, ref type, sizeof(int));
            }
            else
            {
                int type = 1;                               // DWMSBT_NONE
                DwmSetWindowAttribute(hwnd, 38, ref type, sizeof(int));
            }
        }
        catch
        {
            // 老系统不支持就算了，圆角退化为直角
        }
    }
}

// ───────────────────────── VDF 解析 ─────────────────────────
public static class Vdf
{
    public static Dictionary<string, object> ParseFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static Dictionary<string, object> Parse(string text)
    {
        int i = 0;
        return ParseBlock(text, ref i);
    }

    private static Dictionary<string, object> ParseBlock(string s, ref int i)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        string? pendingKey = null;
        while (i < s.Length)
        {
            SkipWhite(s, ref i);
            if (i >= s.Length) break;
            char c = s[i];

            if (c == '}')
            {
                i++;
                return result;
            }

            if (c == '{')
            {
                i++;
                var child = ParseBlock(s, ref i);
                if (pendingKey != null) result[pendingKey] = child;
                pendingKey = null;
                continue;
            }

            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }

            // 引号包起来的空串（"label" ""）是合法的「空值」，不能当成「没有 token」丢掉 ——
            // 丢掉之后 pendingKey 还挂在那儿，下一个键名（"contentid"）就会被当成 label 的值。
            bool quoted = c == '"';
            string token = ReadToken(s, ref i);
            if (token.Length == 0 && !quoted) { i++; continue; }

            if (pendingKey == null) pendingKey = token;
            else
            {
                result[pendingKey] = token;
                pendingKey = null;
            }
        }
        return result;
    }

    private static void SkipWhite(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static string ReadToken(string s, ref int i)
    {
        SkipWhite(s, ref i);
        if (i >= s.Length) return "";
        var sb = new StringBuilder();
        if (s[i] == '"')
        {
            i++;
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', _ => s[i] });
                }
                else sb.Append(s[i]);
                i++;
            }
            i++;
            return sb.ToString();
        }
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}')
        {
            sb.Append(s[i]);
            i++;
        }
        return sb.ToString();
    }

    public static string Str(Dictionary<string, object> d, string key, string def = "")
        => d.TryGetValue(key, out var v) && v is string s ? s : def;

    public static long Long(Dictionary<string, object> d, string key, long def = 0)
        => d.TryGetValue(key, out var v) && v is string s && long.TryParse(s, out var n) ? n : def;

    public static Dictionary<string, object>? Obj(Dictionary<string, object> d, string key)
        => d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;
}
