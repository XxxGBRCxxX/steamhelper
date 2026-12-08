using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamHelper.Inv;

public sealed class RecentGame
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public int MinutesTwoWeeks { get; set; }
    public int MinutesForever { get; set; }
}

public sealed class RecentPlayCache
{
    public DateTime At { get; set; }
    public List<RecentGame> Games { get; set; } = new();
}

/// <summary>
/// 最近两周游玩（官方 <c>IPlayerService/GetRecentlyPlayedGames</c>）。
///
/// 为什么单独要这个：本机 manifest 只记「总时长 / 最后启动」，localconfig 里也是累计值，
/// 想回答「这周到底玩了多少」只能靠官方的两周窗口。Web API Key 优先，Cookie 里的
/// access_token 兜底（两者都走 Session 的代理链路，直连 api.steampowered.com 在墙内会是 null）。
/// </summary>
public static class RecentPlay
{
    private static readonly string CacheFile = Path.Combine(AppPaths.CacheDir, "recent-play.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static RecentPlayCache? LoadCache()
    {
        try
        {
            if (!File.Exists(CacheFile)) return null;
            var cache = JsonSerializer.Deserialize<RecentPlayCache>(File.ReadAllText(CacheFile), Json);
            if (cache == null || cache.Games.Count == 0) return null;
            return cache;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 拉一次最近两周。没有 Key 也没有 access_token 时返回 null（调用方要说「未配置」，
    /// 不能拿 0 分钟冒充「这周没玩」）。
    /// </summary>
    public static async Task<(RecentPlayCache? cache, string reason)> FetchAsync()
    {
        var key = (App.Settings.Data.ApiKey ?? "").Trim();
        var sid = SteamContext.SteamId64;
        var token = Session.AccessToken;

        string? url;
        if (!string.IsNullOrEmpty(key) && sid > 0)
            url = $"https://api.steampowered.com/IPlayerService/GetRecentlyPlayedGames/v1/?key={Uri.EscapeDataString(key)}&steamid={sid}&count=40";
        else if (!string.IsNullOrEmpty(token))
            url = $"https://api.steampowered.com/IPlayerService/GetRecentlyPlayedGames/v1/?access_token={Uri.EscapeDataString(token)}&count=40";
        else
            return (null, "需要 API Key 或登录 Cookie（两者都没有，读不到官方两周时长）");

        string? text;
        try
        {
            text = await Session.GetApiAsync(url, TimeSpan.FromSeconds(14));
        }
        catch (Exception ex)
        {
            return (null, "请求失败：" + ex.Message);
        }

        if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith("{"))
            return (null, "没拿到 JSON（多半是没走通加速链路，或 Key / Cookie 失效）");

        var list = new List<RecentGame>();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("response", out var resp))
                return (null, "回包里没有 response 字段");
            if (!resp.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array)
                // 空数组 = 这两周真没玩；调用方要区分「没玩」与「没拿到」
                return (new RecentPlayCache { At = DateTime.Now, Games = new() }, "ok");

            foreach (var g in games.EnumerateArray())
            {
                var item = new RecentGame
                {
                    AppId = g.TryGetProperty("appid", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : 0,
                    Name = g.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? (n.GetString() ?? "") : "",
                    MinutesTwoWeeks = g.TryGetProperty("playtime_2weeks", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0,
                    MinutesForever = g.TryGetProperty("playtime_forever", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0
                };
                if (item.AppId > 0) list.Add(item);
            }
        }
        catch (Exception ex)
        {
            return (null, "解析失败：" + ex.Message);
        }

        var cache = new RecentPlayCache { At = DateTime.Now, Games = list.OrderByDescending(g => g.MinutesTwoWeeks).ToList() };
        try
        {
            Directory.CreateDirectory(AppPaths.CacheDir);
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(cache, Json));
        }
        catch { }
        return (cache, "ok");
    }
}
