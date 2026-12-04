// CdpClient.cs — 最小 CDP WebSocket 客户端（RDCdpCookieImporter 语义）：
//   连接浏览器/WebView2 的 DevTools 端点，Storage.getCookies 导出、Network.setCookie 注入。
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Miliu.Infra;

public sealed class CdpClient : IDisposable
{
    private System.Net.WebSockets.ClientWebSocket? _ws;
    private int _seq;

    /// 连接 http://127.0.0.1:{port}/json/version 的浏览器级 WebSocket。
    ///   注意：本机端点必须绕过系统代理直连，且短超时（连接不上立刻重试而非挂死）。
    public async Task ConnectAsync(int port, CancellationToken ct = default)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(2) };
        string info = "";
        for (int i = 0; i < 3; i++)
        {
            try
            {
                info = await http.GetStringAsync($"http://127.0.0.1:{port}/json/version", ct);
                break;
            }
            catch (Exception) when (i < 2)
            {
                await Task.Delay(300, ct);
            }
        }
        if (string.IsNullOrEmpty(info)) throw new InvalidOperationException("CDP 端点不可达");
        using var doc = JsonDocument.Parse(info);
        var wsUrl = doc.RootElement.GetProperty("webSocketDebuggerUrl").GetString()
            ?? throw new InvalidOperationException("无 webSocketDebuggerUrl");
        _ws = new System.Net.WebSockets.ClientWebSocket();
        await _ws.ConnectAsync(new Uri(wsUrl), ct);
    }

    /// 调用 CDP 方法并等待同 id 响应（含 error 时抛出）。
    public async Task<JsonElement> CallAsync(string method, object? parameters = null, int timeoutSec = 15, CancellationToken ct = default)
    {
        if (_ws == null) throw new InvalidOperationException("未连接");
        var id = ++_seq;
        var req = JsonSerializer.Serialize(new { id, method, @params = parameters ?? new { } });
        var bytes = Encoding.UTF8.GetBytes(req);
        await _ws.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, ct);

        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        var buf = new byte[4 * 1024 * 1024];
        while (DateTime.UtcNow < deadline)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            var sb = new StringBuilder();
            while (true)
            {
                var seg = System.Net.WebSockets.WebSocket.CreateClientBuffer(1024, 1024);
                var res = await _ws.ReceiveAsync(seg, cts.Token);
                sb.Append(Encoding.UTF8.GetString(seg.Array!, 0, res.Count));
                if (res.EndOfMessage) break;
            }
            using var msg = JsonDocument.Parse(sb.ToString());
            var root = msg.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.GetInt32() == id)
            {
                if (root.TryGetProperty("error", out var err))
                    throw new InvalidOperationException("CDP error: " + err.GetRawText());
                return root.GetProperty("result").Clone();
            }
            // 非本 id 的事件：继续收
        }
        throw new TimeoutException($"CDP {method} 超时");
    }

    public void Dispose()
    {
        try { _ws?.Dispose(); } catch { }
    }
}

public static class CookieJson
{
    /// Storage.getCookies 结果 → 统一 cookies 数组 JSON 文本。
    public static string Normalize(JsonElement result)
    {
        if (result.TryGetProperty("cookies", out var arr)) return arr.GetRawText();
        return result.GetRawText();
    }
}
