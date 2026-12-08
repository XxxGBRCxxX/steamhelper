using System.Net;
using System.Net.Sockets;

namespace SteamHelper;

/// <summary>
/// 网络延迟测量。注意：hosts 里 api.steampowered.com 常被加速工具指到 127.0.0.1，
/// 直接连它会得到 1ms 的假数据，所以这里优先量真实的内容 CDN。
/// </summary>
public static class NetworkLatency
{
    private static readonly (string host, int port, string label)[] Targets =
    {
        ("st.dl.eccdnx.com", 80, "下载节点"),
        ("dl.steam.clngaa.com", 80, "下载节点"),
        ("store.steampowered.com", 443, "商店"),
        ("api.steampowered.com", 443, "API"),
    };

    public static async Task<(long ms, string label, string host)> MeasureAsync()
    {
        foreach (var (host, port, label) in Targets)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host);
                var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null) continue;
                if (IPAddress.IsLoopback(ip)) continue;   // 被 hosts 劫持到本机，量了也是 1ms

                var sw = System.Diagnostics.Stopwatch.StartNew();
                using var client = new TcpClient();
                var task = client.ConnectAsync(ip, port);
                var done = await Task.WhenAny(task, Task.Delay(3000));
                sw.Stop();
                if (done != task || !client.Connected) continue;

                return (sw.ElapsedMilliseconds, label, host);
            }
            catch
            {
                // 换下一个目标
            }
        }

        return (-1, "", "");
    }
}
