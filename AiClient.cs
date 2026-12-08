using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SteamHelper;

/// <summary>OpenAI 兼容接口的极简客户端（DeepSeek / 豆包 / 其它都适用）。</summary>
public static class AiClient
{
    private static HttpClient NewClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
    }

    private static string BaseUrl => (App.Settings.Data.AiBaseUrl ?? "").Trim().TrimEnd('/');

    public static bool IsConfigured =>
        !string.IsNullOrWhiteSpace(App.Settings.Data.AiKey) && !string.IsNullOrWhiteSpace(BaseUrl);

    /// <summary>拉取可用模型列表（GET /models）。</summary>
    public static async Task<(List<string> models, string error)> ListModelsAsync()
    {
        if (!IsConfigured) return (new List<string>(), "还没填 API Key 或接口地址");

        try
        {
            using var client = NewClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", App.Settings.Data.AiKey.Trim());

            using var resp = await client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return (new List<string>(), $"HTTP {(int)resp.StatusCode}：{Trim(body)}");

            using var doc = JsonDocument.Parse(body);
            var list = new List<string>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var m in data.EnumerateArray())
                    if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name)
                        list.Add(name);

            return list.Count > 0 ? (list, "") : (new List<string>(), "接口没返回模型列表");
        }
        catch (Exception ex)
        {
            return (new List<string>(), ex.Message);
        }
    }

    /// <summary>一次对话（POST /chat/completions），返回纯文本内容。</summary>
    public static async Task<(string content, string error)> ChatAsync(string system, string user)
    {
        if (!IsConfigured) return ("", "还没填 API Key 或接口地址");

        var model = string.IsNullOrWhiteSpace(App.Settings.Data.AiModel) ? "deepseek-chat" : App.Settings.Data.AiModel.Trim();

        try
        {
            using var client = NewClient();
            var payload = JsonSerializer.Serialize(new
            {
                model,
                messages = new object[]
                {
                    new { role = "system", content = system },
                    new { role = "user", content = user }
                },
                temperature = 0.2,
                stream = false
            });

            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", App.Settings.Data.AiKey.Trim());

            using var resp = await client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return ("", $"HTTP {(int)resp.StatusCode}：{Trim(body)}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array)
            {
                var first = choices.EnumerateArray().FirstOrDefault();
                if (first.ValueKind == JsonValueKind.Object &&
                    first.TryGetProperty("message", out var msg) &&
                    msg.TryGetProperty("content", out var content))
                    return (content.GetString() ?? "", "");
            }

            return ("", "返回里没有 choices[0].message.content");
        }
        catch (Exception ex)
        {
            return ("", ex.Message);
        }
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
