using System.Net;
using System.Text;
using System.Text.Json;
using RoseOnlineTool.Core.Engine;

namespace RoseOnlineTool.Core.Web;

/// <summary>
/// Built-in zero-dependency HTTP/JSON remote monitoring & control server,
/// consolidating WineBotRose's WebSocketServer + ASP.NET MVC Web Menu into one self-hosted endpoint.
/// </summary>
public sealed class RemoteControlServer : IDisposable
{
    private readonly BotEngine _engine;
    private readonly int _port;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _listener is { IsListening: true };
    public string BaseUrl => $"http://localhost:{_port}/";
    public event Action<string>? Log;

    public RemoteControlServer(BotEngine engine, int port = 2458)
    {
        _engine = engine;
        _port = port;
    }

    public void Start()
    {
        if (IsRunning) return;
        _listener = new HttpListener();
        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ServeLoopAsync(_cts.Token));
        Log?.Invoke($"Remote Web Dashboard started at {BaseUrl}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        if (_listener is { IsListening: true })
            _listener.Stop();
        _listener?.Close();
        _listener = null;
        Log?.Invoke("Remote Web Dashboard stopped.");
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            try
            {
                var ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(() => HandleRequestAsync(ctx), ct);
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { Log?.Invoke($"Web server error: {ex.Message}"); }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        string path = ctx.Request.Url?.AbsolutePath.ToLowerInvariant() ?? "/";
        try
        {
            if (path == "/api/status")
            {
                var payload = new
                {
                    attached = _engine.Session.IsAttached,
                    pid = _engine.Session.AttachedProcess?.Id,
                    running = _engine.IsRunning,
                    state = _engine.CurrentState.ToString(),
                    mode = _engine.Profile.HuntMode.ToString(),
                    player = _engine.LastPlayerState,
                    target = _engine.CurrentTarget?.ToString(),
                    shopPriceCount = _engine.Session.ShopPrices.Count
                };
                await WriteJsonAsync(ctx.Response, payload);
            }
            else if (path == "/api/start" && ctx.Request.HttpMethod == "POST")
            {
                _engine.Start();
                await WriteJsonAsync(ctx.Response, new { ok = true, state = _engine.CurrentState.ToString() });
            }
            else if (path == "/api/stop" && ctx.Request.HttpMethod == "POST")
            {
                _engine.Stop();
                await WriteJsonAsync(ctx.Response, new { ok = true, state = _engine.CurrentState.ToString() });
            }
            else
            {
                await WriteHtmlAsync(ctx.Response, DashboardHtml);
            }
        }
        catch
        {
            ctx.Response.StatusCode = 500;
            ctx.Response.Close();
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, object data)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    private static async Task WriteHtmlAsync(HttpListenerResponse resp, string html)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(html);
        resp.ContentType = "text/html; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    public void Dispose() => Stop();

    private const string DashboardHtml = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8"><title>Rose Online Tool - Remote Dashboard</title>
<style>
  body { font-family: Segoe UI, sans-serif; background: #14171f; color: #e6ebf5; margin: 24px; }
  .card { background: #1d222e; border: 1px solid #2e364a; border-radius: 10px; padding: 16px; margin-bottom: 16px; max-width: 720px; }
  button { padding: 8px 16px; border: 0; border-radius: 6px; cursor: pointer; font-weight: 600; margin-right: 8px; }
  .start { background: #2ea043; color: #fff; } .stop { background: #da3633; color: #fff; }
  pre { background: #0f1218; padding: 12px; border-radius: 6px; overflow: auto; }
</style>
</head>
<body>
  <h2>Rose Online Tool &mdash; Remote Control</h2>
  <div class="card">
    <button class="start" onclick="cmd('/api/start')">Start Bot</button>
    <button class="stop" onclick="cmd('/api/stop')">Stop Bot</button>
  </div>
  <div class="card">
    <h3>Live Status</h3>
    <pre id="status">Loading...</pre>
  </div>
<script>
async function refresh() {
  const r = await fetch('/api/status');
  document.getElementById('status').textContent = JSON.stringify(await r.json(), null, 2);
}
async function cmd(url) { await fetch(url, { method: 'POST' }); await refresh(); }
setInterval(refresh, 1500); refresh();
</script>
</body>
</html>
""";
}
