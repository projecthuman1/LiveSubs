using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiveSubs.Engines.Translate;

/// <summary>One running llama-server.exe and the HTTP client that talks to it. A separate process, so a crash in the
/// graphics driver cannot take the subtitles down with it.</summary>
internal sealed partial class LlamaServer : IAsyncDisposable
{
    private const int KeptLogLines = 60;

    private readonly Process _process;
    private readonly ChildJob _job;
    private readonly HttpClient _http;
    private readonly Queue<string> _log = new();

    public int ProcessId { get; }

    private LlamaServer(string llamaFolder, string ggufFile, string device)
    {
        var port = FreePort();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo(Path.Combine(llamaFolder, LlamaDevices.ServerExe))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = llamaFolder,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        string[] args =
        [
            "-m", ggufFile, "--host", "127.0.0.1", "--port", port.ToString(), "--device", device, "-ngl", "999",
            "--fit", "off", "-c", "4096", "-np", "1", "-t", "4",
            "--cache-ram", "0", // by default it would keep up to 8 GB of old prompts in memory
            "--offline", "--no-ui", "--no-slots", "--log-colors", "off",
        ];
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["LLAMA_API_KEY"] = key; // not on the command line, which any program can read

        _job = new ChildJob();
        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, e) => Keep(e.Data);
        _process.ErrorDataReceived += (_, e) => Keep(e.Data);
        try
        {
            _process.Start();
            _job.Add(_process);
        }
        catch
        {
            _job.Dispose();
            _process.Dispose();
            throw;
        }
        ProcessId = _process.Id;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        // No proxy: some PCs send even 127.0.0.1 through one. The caller sets the time limit with its token.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    /// <summary>Starts the program and waits until the model is loaded.</summary>
    public static async Task<LlamaServer> StartAsync(string llamaFolder, string ggufFile, string device, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var server = new LlamaServer(llamaFolder, ggufFile, device);
            try
            {
                await server.WaitUntilReadyAsync(ct).ConfigureAwait(false);
                return server;
            }
            catch (Exception e)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                // Another program can take the free port in the moment before the server opens it.
                var portTaken = e is TranslatorException && server.LogText.Contains("bind", StringComparison.OrdinalIgnoreCase);
                if (!portTaken || attempt == 3) throw;
            }
        }
    }

    public bool HasExited => _process.HasExited;

    public string LogText { get { lock (_log) return string.Join('\n', _log); } }

    /// <summary>The last error the server wrote, without the "0.00.209.049 E " in front.</summary>
    public string LastError
    {
        get
        {
            string[] lines;
            lock (_log) lines = [.. _log];
            var line = lines.LastOrDefault(l => ErrorLine.IsMatch(l) && !l.Contains("exiting due to")) ?? lines.LastOrDefault();
            return line is null ? "no details" : ErrorLine.Replace(line, "");
        }
    }

    [GeneratedRegex(@"^[\d.]+ E \s*")]
    private static partial Regex ErrorLine { get; }

    public async Task<JsonElement> PostAsync(string path, object body, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(path, body, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new TranslatorException($"The translator refused a sentence ({(int)response.StatusCode}): {detail}");
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
    }

    private async Task WaitUntilReadyAsync(CancellationToken ct)
    {
        while (true)
        {
            if (_process.HasExited)
            {
                await _process.WaitForExitAsync(ct).ConfigureAwait(false); // lets the last log lines arrive
                throw new TranslatorException($"The translator could not start: {LastError}") { Details = LogText };
            }
            try
            {
                using var response = await _http.GetAsync("/health", ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return; // 503 while the model is still loading
            }
            catch (HttpRequestException) { } // not listening yet
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    private void Keep(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_log)
        {
            _log.Enqueue(line);
            if (_log.Count > KeptLogLines) _log.Dequeue();
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        _job.Dispose(); // ends the process
        try { await _process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { } // stuck in the driver: Windows finishes it
        _process.Dispose();
    }
}
