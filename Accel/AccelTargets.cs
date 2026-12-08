namespace SteamHelper.Accel;

/// <summary>加速目标的一个分组（界面上一块勾选区 = 一个分组）。</summary>
public sealed class AccelGroup
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Hint { get; init; } = "";
    public bool DefaultOn { get; init; } = true;

    /// <summary>组内域名：域名 → 该域名的用途（写进结果表，方便用户判断有没有必要留）。</summary>
    public List<AccelHost> Hosts { get; init; } = new();
}

public sealed class AccelHost
{
    public string Host { get; init; } = "";
    public string Note { get; init; } = "";

    /// <summary>
    /// 探测时要不要额外发一次 HTTPS 请求测首字节。
    /// 纯静态资源域名（fonts、avatars）只做 TLS 就够了，省一半时间。
    /// </summary>
    public bool ProbeHttp { get; init; }

    /// <summary>请求路径（ProbeHttp 为 true 时用），默认首页。</summary>
    public string HttpPath { get; init; } = "/";

    public override string ToString() => Host;
}

/// <summary>
/// 加速目标清单。
///
/// 分组参考 Watt Toolkit 的分类（Steam 商店 / 社区 / 下载、GitHub 网页 / 资源 / API），
/// 但本工具只做 hosts 层：能改变的是「解析到哪个边缘 IP」，不是翻墙。
/// 所以清单里只放「直连能通、但经常被解析到远端节点或慢 IP」的域名。
/// </summary>
public static class AccelTargets
{
    public static IReadOnlyList<AccelGroup> Groups { get; } = new List<AccelGroup>
    {
        new()
        {
            Key = "steam-store",
            Name = "Steam 商店",
            Hint = "商店首页、详情页、结算页。钉到最近的边缘节点，点开游戏页要快不少。",
            DefaultOn = true,
            Hosts = new()
            {
                new AccelHost { Host = "store.steampowered.com", Note = "商店主站", ProbeHttp = true },
                new AccelHost { Host = "checkout.steampowered.com", Note = "结算", ProbeHttp = true },
                new AccelHost { Host = "api.steampowered.com", Note = "Web API（价格 / 详情）", ProbeHttp = true, HttpPath = "/ISteamWebAPIUtil/GetServerInfo/v1/" },
                new AccelHost { Host = "login.steampowered.com", Note = "登录", ProbeHttp = true },
                new AccelHost { Host = "help.steampowered.com", Note = "客服 / 找回", ProbeHttp = true },
                new AccelHost { Host = "steamcommunity.com", Note = "社区主站（含个人页）", ProbeHttp = true },
                new AccelHost { Host = "www.steamcommunity.com", Note = "社区主站备用域名", ProbeHttp = true },
                new AccelHost { Host = "steamcdn-a.akamaihd.net", Note = "商店静态资源", ProbeHttp = false },
                new AccelHost { Host = "shared.fastly.steamstatic.com", Note = "商店图片 / JS", ProbeHttp = false },
                new AccelHost { Host = "store.fastly.steamstatic.com", Note = "商店图片 / JS", ProbeHttp = false },
                new AccelHost { Host = "community.fastly.steamstatic.com", Note = "社区图片", ProbeHttp = false },
            }
        },

        new()
        {
            Key = "steam-download",
            Name = "Steam 下载",
            Hint = "内容服务器（下载走的那批 CDN）。只处理解析不通 / 解析到远端的情况。",
            DefaultOn = true,
            Hosts = new()
            {
                new AccelHost { Host = "client-update.akamai.steamstatic.com", Note = "客户端更新", ProbeHttp = false },
                new AccelHost { Host = "media.steampowered.com", Note = "媒体 / 客户端资源", ProbeHttp = false },
                new AccelHost { Host = "cdn.steamstatic.com", Note = "静态资源", ProbeHttp = false },
                new AccelHost { Host = "steamcontent.com", Note = "内容分发（部分线路）", ProbeHttp = false },
            }
        },

        new()
        {
            Key = "github",
            Name = "GitHub 网页 / API",
            Hint = "github.com 与 API。国内多数网络能连但很慢，钉到延迟低的边缘 IP 有明显改善。",
            DefaultOn = true,
            Hosts = new()
            {
                new AccelHost { Host = "github.com", Note = "主站", ProbeHttp = true },
                new AccelHost { Host = "www.github.com", Note = "主站备用域名", ProbeHttp = true },
                new AccelHost { Host = "api.github.com", Note = "REST API", ProbeHttp = true },
                new AccelHost { Host = "gist.github.com", Note = "Gist", ProbeHttp = true },
                new AccelHost { Host = "github.io", Note = "GitHub Pages（部分站点）", ProbeHttp = false },
                new AccelHost { Host = "pages.github.com", Note = "Pages 入口", ProbeHttp = true },
            }
        },

        new()
        {
            Key = "github-raw",
            Name = "GitHub 资源（raw / release）",
            Hint = "raw 文件、Release 下载、头像与静态资源。这几个域名经常解析到境外慢节点。",
            DefaultOn = true,
            Hosts = new()
            {
                new AccelHost { Host = "raw.githubusercontent.com", Note = "raw 文件", ProbeHttp = true },
                new AccelHost { Host = "objects.githubusercontent.com", Note = "Release / 归档下载", ProbeHttp = false },
                new AccelHost { Host = "codeload.github.com", Note = "源码包下载", ProbeHttp = false },
                new AccelHost { Host = "release-assets.githubusercontent.com", Note = "新版 Release 资源", ProbeHttp = false },
                new AccelHost { Host = "avatars.githubusercontent.com", Note = "头像", ProbeHttp = false },
                new AccelHost { Host = "user-images.githubusercontent.com", Note = "Issue 图片", ProbeHttp = false },
                new AccelHost { Host = "github.githubassets.com", Note = "网页 JS / CSS", ProbeHttp = false },
                new AccelHost { Host = "collector.github.com", Note = "统计上报（可选）", ProbeHttp = false },
            }
        },

        new()
        {
            Key = "github-cdn",
            Name = "GitHub 加速镜像（第三方）",
            Hint = "github.com 本身不通时可以试的公共镜像；默认关闭，镜像可用性随时会变。",
            DefaultOn = false,
            Hosts = new()
            {
                new AccelHost { Host = "ghproxy.net", Note = "公共代理（第三方，谨慎）", ProbeHttp = false },
                new AccelHost { Host = "gh-proxy.com", Note = "公共代理（第三方，谨慎）", ProbeHttp = false }
            }
        }
    };

    /// <summary>展开成「域名 → 分组」的扁平表，去重（同一域名只出现一次）。</summary>
    public static List<(AccelGroup Group, AccelHost Host)> Flatten(IEnumerable<string> enabledKeys)
    {
        var keys = new HashSet<string>(enabledKeys, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(AccelGroup, AccelHost)>();

        foreach (var g in Groups)
        {
            if (!keys.Contains(g.Key)) continue;
            foreach (var h in g.Hosts)
            {
                if (!seen.Add(h.Host)) continue;
                list.Add((g, h));
            }
        }
        return list;
    }
}
