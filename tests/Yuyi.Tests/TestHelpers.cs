using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Yuyi.Tests;

internal sealed class TempScope : IDisposable
{
    public TempScope(string prefix = "yuyi-test")
    {
        var root = System.IO.Path.Combine(AppContext.BaseDirectory, "test-temp");
        Directory.CreateDirectory(root);
        Path = System.IO.Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

internal sealed record FakeResponse(int Status, string Body, string ContentType = "application/json");

internal sealed record CapturedRequest(string Method, string Target, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string PathOnly => Target.Split('?', 2)[0];
    public string Query => Target.Contains('?') ? Target.Split('?', 2)[1] : "";
    public string BodyText => Encoding.UTF8.GetString(Body);
}

internal sealed class FakeHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly object _gate = new();

    public FakeHttpServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = $"http://127.0.0.1:{Port}";
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }
    public string Url { get; }
    public List<CapturedRequest> Requests { get; } = new();
    public Func<CapturedRequest, FakeResponse> Handler { get; set; } = _ => new FakeResponse(200, "{}");

    public static FakeResponse Json(object payload) => new(200, JsonSerializer.Serialize(payload));

    public static FakeResponse Json(int status, object payload) => new(status, JsonSerializer.Serialize(payload));

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var headerBytes = new List<byte>();
                var one = new byte[1];
                while (headerBytes.Count < 65536)
                {
                    var n = await stream.ReadAsync(one.AsMemory(0, 1)).ConfigureAwait(false);
                    if (n == 0) return;
                    headerBytes.Add(one[0]);
                    var c = headerBytes.Count;
                    if (c >= 4 && headerBytes[c - 4] == 13 && headerBytes[c - 3] == 10 && headerBytes[c - 2] == 13 && headerBytes[c - 1] == 10) break;
                }

                var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var first = lines[0].Split(' ');
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1))
                {
                    var idx = line.IndexOf(':');
                    if (idx > 0) headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
                }

                var length = headers.TryGetValue("Content-Length", out var lenValue) && int.TryParse(lenValue, out var parsed) ? parsed : 0;
                var body = new byte[length];
                var offset = 0;
                while (offset < length)
                {
                    var read = await stream.ReadAsync(body.AsMemory(offset, length - offset)).ConfigureAwait(false);
                    if (read == 0) break;
                    offset += read;
                }

                var request = new CapturedRequest(first[0], first.Length > 1 ? first[1] : "/", headers, body);
                lock (_gate) Requests.Add(request);
                FakeResponse response;
                try { response = Handler(request); }
                catch (Exception ex) { response = new FakeResponse(500, JsonSerializer.Serialize(new { error = ex.Message })); }
                var payload = Encoding.UTF8.GetBytes(response.Body);
                var reason = response.Status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", _ => "Status" };
                var head = $"HTTP/1.1 {response.Status} {reason}\r\nContent-Type: {response.ContentType}; charset=utf-8\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch
            {
                // Test server only.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
