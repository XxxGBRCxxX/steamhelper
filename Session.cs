using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamHelper;

/// <summary>
/// 网页登录态（steamLoginSecure）取数据，优先于 Web API Key。
/// 请求先走本机 127.0.0.1:443 的 Steam++ 反代；没有反代时退回直连（大概率被墙，返回 null）。
/// </summary>
public static class Session
{
    public static bool HasCookie => !string.IsNullOrWhiteSpace(App.Settings.Data.Cookie);

    /// <summary>最近一次抓取的逐条记录（给「诊断 Cookie」和日志用）。</summary>
    public static List<string> Diagnostics { get; } = new();

    /// <summary>最近一次愿望单来源：官方接口 / 网页 / 缺少 token / 失败。</summary>
    public static string WishlistSource { get; private set; } = "";

    /// <summary>最近一次的原始响应，供保存成文件排查。</summary>
    public static Dictionary<string, string> RawResponses { get; } = new();

    /// <summary>Steam 的 GET 接口大多只要求 sessionid 这个 Cookie 存在，值本身不校验。</summary>
    public static string SessionIdPlaceholder { get; } =
        Convert.ToHexString(Guid.NewGuid().ToByteArray())[..24].ToLowerInvariant();

    /// <summary>从 steamLoginSecure 里解析出账号的 SteamID64（值形如 7656...||token）。</summary>
    public static long CookieSteamId
    {
        get
        {
            var raw = App.Settings.Data.Cookie ?? "";
            var idx = raw.IndexOf("steamLoginSecure=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) raw = raw[(idx + "steamLoginSecure=".Length)..];
            var end = raw.IndexOf(';');
            if (end >= 0) raw = raw[..end];

            // Cookie 里也可能是 %7C%7C（浏览器复制出来的编码形态），先解码再切。
            // 过去没解码 → 解析失败 → 悄悄退回本机当前账号 ⇒「用 A 账号的 Cookie 看 B 账号的库」。
            var decoded = Uri.UnescapeDataString(raw.Trim());
            var bar = decoded.IndexOf("||", StringComparison.Ordinal);
            if (bar > 0) decoded = decoded[..bar];

            var idText = decoded.Trim().Trim('"');
            return long.TryParse(idText, out var id) && id > 76561197960265728L ? id : 0;
        }
    }

    /// <summary>steamLoginSecure 里 || 后面那段就是网页 access_token，可以当 OAuth token 用。</summary>
    public static string AccessToken
    {
        get
        {
            var raw = App.Settings.Data.Cookie ?? "";
            var idx = raw.IndexOf("steamLoginSecure=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) raw = raw[(idx + "steamLoginSecure=".Length)..];
            var end = raw.IndexOf(';');
            if (end > 0) raw = raw[..end];

            // Cookie 里可能是 %7C%7C，先解码再切
            var decoded = Uri.UnescapeDataString(raw.Trim());
            var bar = decoded.IndexOf("||", StringComparison.Ordinal);
            if (bar < 0) return "";
            return decoded[(bar + 2)..].Trim();
        }
    }

    /// <summary>带 access_token 的官方接口 GET。</summary>
    public static async Task<string?> GetApiAsync(string urlWithToken, TimeSpan? timeout = null)
    {
        // 必须走和网页请求同一条链路（127.0.0.1:443 反代），直连 api.steampowered.com 在墙内会直接被掐成 null
        var text = await Http.ProxyGetAsync(urlWithToken, App.Settings.Data.Cookie, timeout ?? TimeSpan.FromSeconds(12));
        AddDiagnostic($"{urlWithToken.Split('?')[0]} → {(text == null ? "null" : text.Length + " 字符")}");
        RawResponses[urlWithToken.Split('?')[0]] = text ?? "";
        TrimRawResponses();
        return text;
    }
    public static async Task<string?> GetAsync(string url, TimeSpan? timeout = null, bool ajax = false)
    {
        if (!HasCookie) return null;
        var text = await Http.ProxyGetAsync(url, App.Settings.Data.Cookie, timeout ?? TimeSpan.FromSeconds(12), ajax);
        AddDiagnostic($"{url} → {(text == null ? "null" : text.Length + " 字符")}");
        RawResponses[url] = text ?? "";
        TrimRawResponses();
        return text;
    }

    /// <summary>诊断列表限长（会话跑一天会攒几千条，界面一渲染就卡）。</summary>
    private static void AddDiagnostic(string line)
    {
        Diagnostics.Add(line);
        if (Diagnostics.Count > 300) Diagnostics.RemoveRange(0, Diagnostics.Count - 300);
    }

    /// <summary>原始响应只留最近 5 个 key（整页 HTML 很占内存）。</summary>
    private static void TrimRawResponses()
    {
        while (RawResponses.Count > 5)
        {
            var first = RawResponses.Keys.FirstOrDefault();
            if (first == null) break;
            RawResponses.Remove(first);
        }
    }

    /// <summary>dynamicstore/userdata：一次拿到已购、愿望单、忽略列表，最省事。</summary>
    public static async Task<(List<long> owned, List<long> wishlist)?> GetStoreUserDataAsync()
    {
        var sid = CookieSteamId;
        if (sid <= 0) return null;

        var text = await GetAsync($"https://store.steampowered.com/dynamicstore/userdata/?id={sid}&cc=cn&l=schinese");
        if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith("{")) return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var owned = ReadIds(doc.RootElement, "rgOwnedApps");
            var wishlist = ReadIds(doc.RootElement, "rgWishlist");
            if (owned.Count == 0 && wishlist.Count == 0)
            {
                var viaApi = await GetOwnedViaApiAsync();
                if (viaApi.Count > 0) { Diagnostics.Add($"IPlayerService 兜底 → {viaApi.Count} 个游戏"); return (viaApi, new List<long>()); }
                return null;
            }
            return (owned, wishlist);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>用 access_token 拉已购游戏（官方 IPlayerService），页面上拿不到时的兜底。</summary>
    public static async Task<List<long>> GetOwnedViaApiAsync()
    {
        var list = new List<long>();
        var token = AccessToken;
        if (string.IsNullOrEmpty(token))
        {
            WishlistSource = "缺少 access token（Cookie 不完整，请重新抓取）";
            return new List<long>();
        }
        if (string.IsNullOrEmpty(token)) return list;

        var text = await GetApiAsync(
            $"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?access_token={Uri.EscapeDataString(token)}&include_appinfo=0&include_played_free_games=1");
        if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith("{")) return list;

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("response", out var resp) &&
                resp.TryGetProperty("games", out var games) && games.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in games.EnumerateArray())
                    if (g.TryGetProperty("appid", out var a) && a.ValueKind == JsonValueKind.Number)
                        list.Add(a.GetInt64());
            }
        }
        catch
        {
            // 返回空表
        }

        return list;
    }
    private static List<long> ReadIds(JsonElement root, string name)
    {
        var list = new List<long>();
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number) list.Add(item.GetInt64());
            else if (item.ValueKind == JsonValueKind.String && long.TryParse(item.GetString(), out var v)) list.Add(v);
        }
        return list;
    }

    private static string _vanity = "";

    /// <summary>解析账号的自定义 URL（g_strVanityUrl），解析不到就回空。</summary>
    public static async Task<string> VanityAsync()
    {
        if (!string.IsNullOrEmpty(_vanity)) return _vanity;

        var sid = CookieSteamId;
        if (sid <= 0) return "";

        var html = await GetAsync($"https://steamcommunity.com/profiles/{sid}/?l=schinese");
        if (string.IsNullOrWhiteSpace(html)) return "";

        var m = Regex.Match(html, "g_strVanityUrl\\s*=\\s*\"([^\"]+)\"");
        if (m.Success && m.Groups[1].Value.Length > 0)
        {
            _vanity = m.Groups[1].Value;
            return _vanity;
        }
        // 新版资料页不一定带 g_strVanityUrl，用 canonical 链接兜底
        var canonical = Regex.Match(html, "steamcommunity\\.com/id/([A-Za-z0-9_\\-\\.]+)");
        if (canonical.Success)
        {
            _vanity = canonical.Groups[1].Value;
            return _vanity;
        }
        return "";
    }

    /// <summary>成就：社区统计页里数达成条目（API Key 那条路由 Achievements 负责）。</summary>
    public static async Task<(int unlocked, int total)> GetAchievementsAsync(long appId)
    {
        var html = await GetAsync($"https://steamcommunity.com/stats/{appId}/achievements/?l=schinese");
        if (string.IsNullOrWhiteSpace(html)) return (0, 0);

        var total = Regex.Matches(html, "class=\"achieveRow\"").Count;
        if (total == 0) total = Regex.Matches(html, "class=\"achieve[ \"]").Count;

        var unlocked = Regex.Matches(html, "achieveUnlockTime").Count;
        if (unlocked == 0) unlocked = Regex.Matches(html, "class=\"achieveRow unlock").Count;

        return (unlocked, total);
    }

    /// <summary>账号下的全部游戏（rgGames），本地没装的也在里面。</summary>
    public static async Task<List<(long appId, string name, int minutes)>> GetGamesListAsync()
    {
        var sid = CookieSteamId;
        var list = new List<(long, string, int)>();
        if (sid <= 0) return list;

        var html = await GetAsync($"https://steamcommunity.com/profiles/{sid}/games/?tab=all&l=schinese");
        if (string.IsNullOrWhiteSpace(html)) return list;

        var m = Regex.Match(html, "var rgGames\\s*=\\s*(\\[[\\s\\S]*?\\]);");
        if (!m.Success) return list;

        try
        {
            using var doc = JsonDocument.Parse(m.Groups[1].Value);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("appid", out var appId)) continue;
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

                // hours_forever 是 "1,234.5" 这种带小数与千分位的字符串：
                // 过去 int.TryParse 必失败，于是成批退回 playtime_forever（社区页常常没有这个字段 → 0），
                // 表现就是「Cookie 通道的游戏时长全是 0」。这里按浮点解析再四舍五入到分钟。
                var minutes = 0;
                if (item.TryGetProperty("hours_forever", out var h) && h.ValueKind == JsonValueKind.String)
                {
                    var hs = (h.GetString() ?? "").Replace(",", "").Trim();
                    if (double.TryParse(hs, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var hours) && hours >= 0)
                        minutes = (int)Math.Round(hours * 60);
                }
                if (minutes == 0 && item.TryGetProperty("playtime_forever", out var pf) && pf.ValueKind == JsonValueKind.Number)
                    minutes = pf.GetInt32();

                list.Add((appId.GetInt64(), name, minutes));
            }
        }
        catch
        {
            // 解析失败就返回空表
        }

        return list;
    }

    /// <summary>好友数：个人资料页里的好友块。</summary>
    public static async Task<int?> GetFriendCountAsync()
    {
        var sid = CookieSteamId;
        if (sid <= 0) return null;

        var html = await GetAsync($"https://steamcommunity.com/profiles/{sid}/friends/?l=schinese");
        if (string.IsNullOrWhiteSpace(html)) return null;

        var m = Regex.Match(html, "([\\d,]+)\\s*(?:个)?好友");
        if (m.Success) return ParseInt(m.Groups[1].Value);

        var n = Regex.Matches(html, "class=\"selectable friend_block\"").Count;
        if (n == 0) n = Regex.Matches(html, "class=\"friend_block").Count;
        return n > 0 ? n : null;
    }

    /// <summary>把「¥ 45.00 / $12.34」这类文本转成数字。</summary>
    public static double? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = new string(text.Where(c => char.IsDigit(c) || c == '.' || c == '-' || c == ',').ToArray()).Replace(",", "");
        return double.TryParse(cleaned, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }
    public static int? ParseInt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var v) ? v : null;
    }

    /// <summary>昵称与头像。</summary>
    public static async Task<(string name, string avatar)?> GetProfileAsync()
    {
        var sid = CookieSteamId;
        if (sid <= 0) return null;

        var html = await GetAsync($"https://steamcommunity.com/profiles/{sid}/?l=schinese");
        if (string.IsNullOrWhiteSpace(html)) return null;

        var name = Regex.Match(html, "<span class=\"actual_persona_name\">([^<]+)</span>").Groups[1].Value;
        var avatar = Regex.Match(html, "class=\"playerAvatar[^\"]*\">\\s*<img src=\"([^\"]+)\"").Groups[1].Value;
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(avatar)) return null;

        return (WebUtility.HtmlDecode(name).Trim(), avatar);
    }

    /// <summary>点数：页面是 JS 渲染的，只能靠无界面浏览器读可见文本。</summary>
    public static async Task<string?> GetPointsAsync()
    {
        // 点数余额在左侧栏，由 AJAX 后填；第一次渲染常常还没有这一行，所以重试一次
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                BpLog($"开始取点数（第 {attempt + 1} 次）…");
                var text = await Headless.RenderTextAsync("https://store.steampowered.com/points/shop/?l=schinese", 12000);
                BpLog($"点数页可见文本={(text == null ? "null" : text.Length.ToString())} 字");
                if (string.IsNullOrWhiteSpace(text)) continue;

                try
                {
                    var dir = System.IO.Path.Combine(AppPaths.Root, "logs");
                    System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "points-text.txt"), text, System.Text.Encoding.UTF8);
                }
                catch { }

                BpLog($"诊断：含996={text.Contains("996")} 含点数余额={text.Contains("点数余额")} 含点数={text.Contains("点数")}");
                var m = Regex.Match(text, @"点数余额[\s\S]{0,40}?([\d,]{2,9})");

                if (!m.Success) m = Regex.Match(text, @"可用点数[\s\S]{0,20}?([\d,]{2,9})");
                if (m.Success)
                {
                    var val = m.Groups[1].Value.Replace(",", "");
                    BpLog("点数命中：" + val);
                    return val;
                }
                BpLog("点数页没有「点数余额」字样，可能还没登录或侧栏未加载");
            }
            catch (Exception ex)
            {
                BpLog("取点数异常：" + ex.Message);
            }
        }

        // 文本里找不到就走 DOM：把带 points / balance / wallet 的元素文本与「点数」附近的上下文抓出来
        try
        {
            BpLog("文本没命中，开始扫 DOM…");
            var raw = await Headless.RenderScriptAsync("https://store.steampowered.com/points/shop/?l=schinese", PointsDomScript, 14000);
            var dom = Unquote(raw);
            if (!string.IsNullOrWhiteSpace(dom))
            {
                try
                {
                    var dir = System.IO.Path.Combine(AppPaths.Root, "logs");
                    System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "points-dom.txt"), dom, System.Text.Encoding.UTF8);
                }
                catch { }

                // 侧栏结构形如「您的点数余额 = 996」或「CTX = 您的点数余额 996 …」
                var hit = Regex.Match(dom, @"点数余额[^\d]{0,12}([\d,]{2,9})");
                if (!hit.Success) hit = Regex.Match(dom, @"=\s*([\d,]{2,9})\s*$", RegexOptions.Multiline);
                if (hit.Success)
                {
                    var val = hit.Groups[1].Value.Replace(",", "");
                    if (val is not ("0" or ""))
                    {
                        BpLog("DOM 命中点数：" + val);
                        return val;
                    }
                }
                BpLog("DOM 扫描也没取到点数，详见 logs\\points-dom.txt");
            }
            else
            {
                BpLog("DOM 脚本没有返回内容");
            }
        }
        catch (Exception ex)
        {
            BpLog("扫 DOM 异常：" + ex.Message);
        }

        return null;
    }

    /// <summary>点数页 DOM 扫描脚本：只挑可能装点数的元素，外加「点数」附近的一段正文。</summary>
    private const string PointsDomScript =
        "(function(){var out=[];var nodes=document.querySelectorAll('[class*=points],[id*=points],[class*=Points],[id*=Points],[class*=balance],[id*=balance],[class*=wallet],[id*=wallet]');" +
        "for(var i=0;i<nodes.length&&out.length<40;i++){var el=nodes[i];var t=(el.innerText||String()).replace(/\\s+/g,String.fromCharCode(32)).trim();" +
        "if(t&&t.length<50)out.push((el.className||el.id||String())+' = '+t);}" +
        "var body=(document.body&&document.body.innerText)||String();var idx=body.indexOf('点数');" +
        "if(idx>=0)out.push('CTX = '+body.substring(Math.max(0,idx-30),Math.min(body.length,idx+80)).replace(/\\s+/g,String.fromCharCode(32)));" +
        "return out.join(String.fromCharCode(10));})()";

    /// <summary>钱包对象脚本：wallet_balance 单位是「分」，wallet_currency 是币种号。</summary>
    private const string WalletScript =
        "(function(){var w=window.g_rgWalletInfo;if(!w)return String();" +
        "return String(w.wallet_balance===undefined?String():w.wallet_balance)+'|'+String(w.wallet_currency||String());})()";
    /// <summary>ExecuteScriptAsync 回来的是带引号的 JSON 字符串，这里解成原文。</summary>
    private static string Unquote(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        try { return System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? raw!; }
        catch { return raw!; }
    }

    /// <summary>余额：同样只能读渲染后的文本。</summary>
    public static async Task<string?> GetBalanceAsync()
    {
        try
        {
            BpLog("开始取余额…");
            var text = await Headless.RenderTextAsync("https://store.steampowered.com/account/?l=schinese", 12000);
            BpLog($"账户页可见文本={(text == null ? "null" : text.Length.ToString())} 字");
            try
            {
                var dir = System.IO.Path.Combine(AppPaths.Root, "logs");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "account-text.txt"), text ?? "(null)", System.Text.Encoding.UTF8);
            }
            catch { }
            if (string.IsNullOrWhiteSpace(text)) return null;
            BpLog($"诊断：含¥={text.Contains("¥")} 含0.00={text.Contains("0.00")} 含余额={text.Contains("余额")}");
            var m = Regex.Match(text, @"余额[\s\S]{0,30}?[¥￥]\s*([\d,]+\.\d{1,2})");
            if (!m.Success) m = Regex.Match(text, @"[¥￥]\s*([\d,]+\.\d{2})");
            if (m.Success) return "¥" + m.Groups[1].Value.Replace(",", "");

            // 文本里没有金额就走钱包对象：g_rgWalletInfo.wallet_balance 是「分」
            var raw = await Headless.RenderScriptAsync("https://store.steampowered.com/account/?l=schinese", WalletScript, 12000);
            var dom = Unquote(raw);
            BpLog("钱包对象=" + (string.IsNullOrWhiteSpace(dom) ? "(无)" : dom));
            var wm = Regex.Match(dom, @"^(\d{1,12})");
            if (wm.Success && long.TryParse(wm.Groups[1].Value, out var fen))
                return "¥" + (fen / 100.0).ToString("0.00");
            return null;
        }
        catch { return null; }
    }

    /// <summary>余额/点数排查：把每次取到的结果（或失败）写进 logs 目录的 bp.log。</summary>
    private static void BpLog(string msg)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppPaths.Root, "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "bp.log"),
                $"[{DateTime.Now:MM-dd HH:mm:ss}] {msg}{Environment.NewLine}", System.Text.Encoding.UTF8);
        }
        catch { }
    }}
