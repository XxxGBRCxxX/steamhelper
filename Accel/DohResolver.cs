using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace SteamHelper.Accel;

/// <summary>一个候选地址：Hits = 有几个 DoH 端点独立返回了它（0 = 来自系统 DNS）。</summary>
public sealed record DohIp(string Ip, int Hits);

/// <summary>
/// DoH（DNS over HTTPS）解析：拿「没被本地 DNS 污染」的候选 IP。
///
/// 三个端点并发查，**同一个 IP 被几个端点返回**就是可信度（Hits）：
/// 只被一个端点认的地址可能是该端点自己的 CDN 就近结果，甚至是被投毒的答案。
/// 最终仍以「实测能不能完成 TLS 握手、证书对不对」为准。
/// </summary>
public static class DohResolver
{
    private sealed record CacheEntry(List<DohIp> Ips, DateTime At);
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    private static readonly (string Name, string Url)[] Endpoints =
    {
        ("aliyun", "https://dns.alidns.com/resolve?type=A&name="),
        ("cloudflare", "https://cloudflare-dns.com/dns-query?type=A&name="),
        ("dnspod", "https://doh.pub/dns-query?type=A&name="),
    };

    /// <summary>直连、不走系统代理：DoH 就是用来绕开本地 DNS 的，走代理会回到同一层。</summary>
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
    })
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    public static async Task<List<DohIp>> ResolveAsync(
        string host, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (Cache.TryGetValue(host, out var hit) && DateTime.Now - hit.At < Ttl)
            return hit.Ips;

        var hits = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // 三个端点并发：最长的那个决定耗时，比串行快 3 倍
        await Task.WhenAll(Endpoints.Select(async ep =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, ep.Url + Uri.EscapeDataString(host));
                req.Headers.TryAddWithoutValidation("accept", "application/dns-json");
                using var resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("Answer", out var answers) ||
                    answers.ValueKind != JsonValueKind.Array) return;

                foreach (var a in answers.EnumerateArray())
                {
                    if (a.TryGetProperty("type", out var t) && t.GetInt32() != 1) continue;   // 只要 A 记录
                    if (!a.TryGetProperty("data", out var d)) continue;
                    var ip = d.GetString();
                    if (IsUsableIPv4(ip)) hits.AddOrUpdate(ip!, 1, (_, v) => v + 1);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* 这个端点不可用，其余端点照旧 */ }
        })).ConfigureAwait(false);

        var result = hits.Select(kv => new DohIp(kv.Key, kv.Value))
            .OrderByDescending(x => x.Hits)
            .ToList();

        // 兜底：系统 DNS。可能被污染 ⇒ Hits = 0，排在最后，探测阶段还可能被证书判据淘汰。
        if (result.Count == 0)
        {
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                foreach (var a in addrs)
                {
                    if (a.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = a.ToString();
                    if (IsUsableIPv4(ip) && result.All(r => r.Ip != ip)) result.Add(new DohIp(ip, 0));
                }
            }
            catch { }
        }

        if (result.Count > 0)
            progress?.Report($"{host} → {result.Count} 个候选（最高可信度 {result[0].Hits}/3）");

        Cache[host] = new CacheEntry(result, DateTime.Now);
        return result;
    }

    /// <summary>只要可用的 IPv4 公网地址：回环 / 私有段 / 保留段 / 0.0.0.0 一律不要。</summary>
    public static bool IsUsableIPv4(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        if (!IPAddress.TryParse(ip, out var addr)) return false;
        if (addr.AddressFamily != AddressFamily.InterNetwork) return false;

        var b = addr.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] >= 224) return false;
        return true;
    }

    public static void ClearCache() => Cache.Clear();
}
