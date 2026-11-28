using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scanpult.Core;

/// <summary>Commands the control server can trigger; implemented by the main view model (on the UI thread).</summary>
public interface IRemoteControl
{
    object GetState();
    Task<object> ExecuteAsync(string command, IReadOnlyDictionary<string, string> args);
}

/// <summary>
/// Local remote control for testing and automation: http://localhost:PORT/ with header "X-Scanpult-Token".
/// Listens on the loopback interface only; the token lives in %LOCALAPPDATA%\Scanpult\control-token.
///   GET  /state                      -> device state, documents, busy flags
///   POST /cmd/{name}?key=value       -> duplex | simplex | platen | book-finish | cancel | rename (id,name) | show | quit
/// </summary>
public sealed class ControlServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly IRemoteControl _target;
    private readonly string _token;
    private readonly CancellationTokenSource _cts = new();

    public int Port { get; }

    public ControlServer(int port, IRemoteControl target)
    {
        Port = port;
        _target = target;
        _token = LoadOrCreateToken();
        _listener.Prefixes.Add($"http://localhost:{port}/");
    }

    /// <summary>Returns false when the port is taken (another Scanpult is running).</summary>
    public bool TryStart()
    {
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            EventLog.Write("control.unavailable", new { Port, ex.Message });
            return false;
        }
        _ = Task.Run(LoopAsync);
        EventLog.Write("control.listening", new { url = $"http://localhost:{Port}/" });
        return true;
    }

    /// <summary>Asks an already running instance to come to the front. Used for single-instance behaviour.</summary>
    public static bool TryShowExisting(int port)
    {
        try
        {
            var token = File.Exists(AppPaths.TokenFile) ? File.ReadAllText(AppPaths.TokenFile).Trim() : "";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}/cmd/show");
            req.Headers.Add("X-Scanpult-Token", token);
            return http.Send(req).IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static string LoadOrCreateToken()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        if (File.Exists(AppPaths.TokenFile))
        {
            var t = File.ReadAllText(AppPaths.TokenFile).Trim();
            if (t.Length >= 32) return t;
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        File.WriteAllText(AppPaths.TokenFile, token);
        return token;
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch
            {
                return; // listener stopped
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        int status = 200;
        object body;
        try
        {
            if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address))
            {
                status = 403;
                body = new { error = "loopback only" };
            }
            else if (req.Headers["X-Scanpult-Token"] != _token)
            {
                status = 401;
                body = new { error = "missing or wrong X-Scanpult-Token" };
            }
            else
            {
                var path = req.Url!.AbsolutePath.Trim('/');
                var args = req.QueryString.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => req.QueryString[k] ?? "");
                if (req.HttpMethod == "GET" && path == "state")
                {
                    body = _target.GetState();
                }
                else if (req.HttpMethod == "POST" && path.StartsWith("cmd/", StringComparison.Ordinal))
                {
                    var cmd = path[4..];
                    EventLog.Write("control", new { cmd, args });
                    body = await _target.ExecuteAsync(cmd, args);
                }
                else
                {
                    status = 404;
                    body = new { error = "unknown endpoint", endpoints = new[] { "GET /state", "POST /cmd/{duplex|simplex|platen|book-finish|cancel|rename|show|quit}" } };
                }
            }
        }
        catch (Exception ex)
        {
            status = 500;
            body = new { error = ex.Message };
        }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true }));
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch
        {
            // client went away
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
