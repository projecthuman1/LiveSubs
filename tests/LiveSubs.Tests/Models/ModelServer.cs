using System.Net;
using System.Net.Sockets;

namespace LiveSubs.Tests.Models;

/// <summary>A small local download server that can misbehave.</summary>
sealed class ModelServer : IDisposable
{
    readonly HttpListener _listener = new();
    public string Url { get; }
    public Dictionary<string, byte[]> Files { get; } = [];
    /// <summary>Requests as "name from-byte", in order.</summary>
    public List<string> Requests { get; } = [];
    /// <summary>Breaks the connection after this many bytes, once per entry.</summary>
    public Queue<int> CutAfter { get; } = new();
    public Queue<HttpStatusCode> Errors { get; } = new();
    public bool IgnoreRange { get; set; }
    /// <summary>Between ten pieces of the file.</summary>
    public TimeSpan Pause { get; set; }
    /// <summary>Sends some bytes and then nothing more.</summary>
    public bool Hang { get; set; }

    public ModelServer()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); }
                catch (Exception) { return; }
                _ = Task.Run(() => AnswerAsync(c));
            }
        });
    }

    async Task AnswerAsync(HttpListenerContext c)
    {
        try
        {
            string name = c.Request.Url!.AbsolutePath.TrimStart('/');
            int from = c.Request.Headers["Range"] is { } r ? int.Parse(r["bytes=".Length..^1]) : 0;
            lock (Requests) Requests.Add($"{name} {from}");
            if (Errors.TryDequeue(out var error) || !Files.ContainsKey(name))
            {
                c.Response.StatusCode = error == 0 ? 404 : (int)error;
                c.Response.Close();
                return;
            }
            byte[] body = Files[name];
            if (from > 0 && !IgnoreRange)
            {
                c.Response.StatusCode = 206;
                c.Response.Headers["Content-Range"] = $"bytes {from}-{body.Length - 1}/{body.Length}";
                body = body[from..];
            }
            c.Response.ContentLength64 = body.Length;
            if (c.Request.HttpMethod == "HEAD") { c.Response.Close(); return; }
            for (var piece = body.Length / 10 + 1; Pause > TimeSpan.Zero && body.Length > 0; body = body[Math.Min(piece, body.Length)..])
            {
                await c.Response.OutputStream.WriteAsync(body.AsMemory(0, Math.Min(piece, body.Length)));
                await c.Response.OutputStream.FlushAsync();
                await Task.Delay(Pause);
            }
            bool cut = CutAfter.TryDequeue(out int count);
            await c.Response.OutputStream.WriteAsync(body.AsMemory(0, cut ? count : Hang ? body.Length / 2 : body.Length));
            await c.Response.OutputStream.FlushAsync();
            if (Hang) await Task.Delay(Timeout.Infinite);
            if (cut) c.Response.Abort(); else c.Response.Close();
        }
        catch (Exception) { }   // the client left
    }

    public void Dispose() => _listener.Close();
}
