using System.Windows;

namespace SteamHelper;

/// <summary>
/// 存下 Cookie 之后自动把"只有登录态才拿得到"的数据拉一遍：
/// 库、愿望单、余额、点数、好友数、个人资料。结果只用于刷新界面与提示，不额外落盘。
/// </summary>
public static class CookieSync
{
    public static bool Running { get; private set; }
    public static string Summary { get; private set; } = "";
    public static DateTime LastAt { get; private set; } = DateTime.MinValue;

    public static event Action<string>? Finished;

    /// <summary>同步进度：已完成步数 / 总步数 / 当前在取什么。</summary>
    public static event Action<int, int, string>? Progress;

    // 最近一次同步到的值：页面在自身请求失败时用它们兜底
    public static int? Friends { get; private set; }
    public static int? Points { get; private set; }
    public static string Balance { get; private set; } = "";
    public static int GamesCount { get; private set; }
    public static int WishlistCount { get; private set; }

    public static async Task RunAsync()
    {
        if (!Session.HasCookie || Running) return;

        Running = true;
        try
        {
            var parts = new List<string>();

            try
            {
                var games = await Session.GetGamesListAsync();
                GamesCount = games.Count;
                if (games.Count > 0) parts.Add($"库 {games.Count}");
            }
            catch { /* 单项失败不影响其它 */ }


            try
            {
                var friends = await Session.GetFriendCountAsync();
                Friends = friends;
                if (friends.HasValue) parts.Add($"好友 {friends}");
            }
            catch { }

            try
            {
                var profile = await Session.GetProfileAsync();
                if (profile.HasValue && !string.IsNullOrWhiteSpace(profile.Value.name))
                    parts.Add(profile.Value.name);
            }
            catch { }

            Summary = parts.Count > 0
                ? "已同步：" + string.Join(" · ", parts)
                : "Cookie 已保存，但这些数据暂时没取到（可能需要重新登录或网络不通）";

            LastAt = DateTime.Now;
            Finished?.Invoke(Summary);
        }
        finally
        {
            Running = false;
        }
    }
}
