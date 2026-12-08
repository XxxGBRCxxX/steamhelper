using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace SteamHelper.Accel;

public sealed record ProbeResult(
    string Host,
    string Ip,
    bool Ok,
    bool CertOk,
    int TcpMs,
    int TlsMs,
    int HttpMs,
    long Score,
    string Error)
{
    public string LatencyText => !Ok ? "不通"
        : HttpMs > 0 ? $"{TcpMs}/{TlsMs}/{HttpMs} ms"
        : $"{TcpMs}/{TlsMs} ms";

    /// <summary>证书没通过（自签 / 主机名不符 / 中间人）—— 这种 IP 即便快也不该优先。</summary>
    public string CertHint => Ok && !CertOk ? "　证书不符（不优先）" : "";
}

/// <summary>
/// 单点探测：对（域名, IP）做 TCP 连接 + TLS 握手（SNI 用真实域名、并校验证书），
/// 可选再发一次 HTTP HEAD 测首字节。
///
/// 为什么不直接 ping：ICMP 经常被丢，也不代表 443 通不通。
/// 为什么不只测 TCP：TCP 能通但 TLS 被重置（被干扰的线路）时，用户看到的是「一直转圈」。
/// 为什么握手后还要看证书：hosts 改的是解析结果，如果某个 IP 是投毒答案，
/// 它可能握手成功但证书不对（自签 / 别人的域名）—— 这种地址会把用户送到中间人手里。
/// 所以证书不通过的候选不淘汰，但重罚分数，只有在没有更好选择时才会被用上，并在界面上写明。
/// </summary>
public static class SniProbe
{
    private static readonly string UserAgent =
        "SteamHelper/" + (typeof(SniProbe).Assembly.GetName().Version?.ToString(3) ?? "1.0");

    private const int TcpTimeoutMs = 1500;
    private const int TlsTimeoutMs = 2500;
    private const int HttpTimeoutMs = 2500;
    private const long CertPenalty = 2500;

    public static async Task<ProbeResult> MeasureAsync(
        string host, string ip, bool probeHttp = false, string path = "/", CancellationToken ct = default)
    {
        var best = new ProbeResult(host, ip, false, false, 0, 0, 0, long.MaxValue, "未测");

        // 两轮取更小：第一次常包含冷启动开销
        for (var round = 0; round < 2; round++)
        {
            ct.ThrowIfCancellationRequested();
            var r = await MeasureOnceAsync(host, ip, probeHttp, path, ct).ConfigureAwait(false);
            if (r.Ok && (!best.Ok || r.Score < best.Score)) best = r;
            if (best.Ok && best.Score < 200) break;
        }

        return best;
    }

    private static async Task<ProbeResult> MeasureOnceAsync(
        string host, string ip, bool probeHttp, string path, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var client = new TcpClient { NoDelay = true };
        var certOk = false;

        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(TcpTimeoutMs);
                await client.ConnectAsync(ip, 443, connectCts.Token).ConfigureAwait(false);
            }

            var tcpMs = (int)sw.ElapsedMilliseconds;

            using var ssl = new SslStream(client.GetStream(), false, (_, _, _, errors) =>
            {
                certOk = errors == SslPolicyErrors.None;
                return true;   // 先放行，用 certOk 记录结果，由评分决定要不要用
            });

            using (var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                tlsCts.CancelAfter(TlsTimeoutMs);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,                    // SNI 必须是真实域名，很多 CDN 靠它选证书
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
                }, tlsCts.Token).ConfigureAwait(false);
            }

            var tlsMs = (int)(sw.ElapsedMilliseconds - tcpMs);

            var httpMs = 0;
            if (probeHttp)
            {
                try
                {
                    var request = $"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: {UserAgent}\r\nConnection: close\r\n\r\n";
                    var bytes = Encoding.ASCII.GetBytes(request);

                    using var httpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    httpCts.CancelAfter(HttpTimeoutMs);

                    await ssl.WriteAsync(bytes, httpCts.Token).ConfigureAwait(false);
                    await ssl.FlushAsync(httpCts.Token).ConfigureAwait(false);

                    var buffer = new byte[1];
                    var read = await ssl.ReadAsync(buffer, httpCts.Token).ConfigureAwait(false);
                    httpMs = read > 0 ? (int)(sw.ElapsedMilliseconds - tcpMs - tlsMs) : HttpTimeoutMs;
                }
                catch
                {
                    httpMs = HttpTimeoutMs;
                }
            }

            // 权重：TLS 占大头（最影响「点开要等多久」），TCP 次之，首字节再其次
            var score = probeHttp
                ? (long)(tcpMs * 0.25 + tlsMs * 0.55 + Math.Max(0, httpMs) * 0.20)
                : (long)(tcpMs * 0.30 + tlsMs * 0.70);

            if (!certOk) score += CertPenalty;

            return new ProbeResult(host, ip, true, certOk, tcpMs, tlsMs, httpMs, score, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProbeResult(host, ip, false, false, (int)sw.ElapsedMilliseconds, 0, 0, long.MaxValue,
                ex is SocketException se ? "TCP " + se.SocketErrorCode : ex.GetType().Name);
        }
        finally
        {
            try { client.Close(); } catch { }
        }
    }
}
