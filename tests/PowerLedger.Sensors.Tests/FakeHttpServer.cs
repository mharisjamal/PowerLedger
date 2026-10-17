using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PowerLedger.Sensors.Tests;

/// <summary>A request as the fake HTTP server read it.</summary>
internal sealed record FakeHttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>What the fake HTTP server answers.</summary>
internal sealed record FakeHttpResponse(int Status, string Body, IReadOnlyDictionary<string, string>? Headers = null)
{
    public static FakeHttpResponse Json(string body) => new(200, body);
}

/// <summary>
/// A small HTTP/1.1 server on the loopback interface for the plug tests (Plan AG): it reads GET requests, keeps a connection
/// open between them as HttpClient expects, and answers each with what the test's handler says, or 404. It can be told to read
/// requests and never answer, as a plug that has hung.
/// </summary>
internal sealed class FakeHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<FakeHttpRequest, FakeHttpResponse?> _handler;
    private readonly Task _accepting;

    public FakeHttpServer(Func<FakeHttpRequest, FakeHttpResponse?> handler)
    {
        _handler = handler;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>"127.0.0.1:port", as a plug's address is typed.</summary>
    public string Address => $"127.0.0.1:{Port}";

    /// <summary>Every request, in order.</summary>
    public ConcurrentQueue<FakeHttpRequest> Requests { get; } = new();

    public IEnumerable<string> Paths => Requests.Select(request => request.Path);

    /// <summary>Reads requests but never answers.</summary>
    public bool Silent { get; set; }

    /// <summary>How long each answer waits before it goes, as a plug busy with something else makes it.</summary>
    public TimeSpan Delay { get; set; }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            await _accepting.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Stopping.
        }
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (!_stop.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(line)) return;
                var parts = line.Split(' ');
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { Length: > 0 } header)
                {
                    var colon = header.IndexOf(':');
                    if (colon > 0) headers[header[..colon].Trim()] = header[(colon + 1)..].Trim();
                }
                var request = new FakeHttpRequest(parts[0], parts[1], headers);
                Requests.Enqueue(request);
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, _stop.Token).ConfigureAwait(false);
                if (Silent)
                {
                    await Task.Delay(Timeout.Infinite, _stop.Token).ConfigureAwait(false);
                    return;
                }
                var response = _handler(request) ?? new FakeHttpResponse(404, """{"message":"Not found"}""");
                var body = Encoding.UTF8.GetBytes(response.Body);
                var head = new StringBuilder()
                    .Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(Reason(response.Status)).Append("\r\n")
                    .Append("Content-Type: application/json\r\n")
                    .Append("Content-Length: ").Append(body.Length).Append("\r\n");
                foreach (var (name, value) in response.Headers ?? new Dictionary<string, string>()) head.Append(name).Append(": ").Append(value).Append("\r\n");
                head.Append("\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), _stop.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The client went, or the server is stopping.
        }
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        301 => "Moved Permanently",
        401 => "Unauthorized",
        404 => "Not Found",
        500 => "Internal Server Error",
        _ => "Status",
    };
}
