// SPDX-License-Identifier: LGPL-2.1-or-later
// P1 cockpit-ws replacement slice: implements the real cockpit-ws HTTP/WebSocket
// contract used by cockpit clients (GET /cockpit/login with HTTP Basic -> "cockpit"
// cookie; GET /cockpit/socket, subprotocol "cockpit1", server sends "init" first;
// "stream" channel runs spawn argv as the authenticated Windows user and reports
// ready/data/done/close like cockpit-ws). This is a gateway-side spawn, not a port
// of cockpit-bridge: see docs/adr/0003-cockpit-ws-contract.md for the divergences.
//
// Loopback only in this slice. Binding to a network interface is a deliberate,
// separate, explicitly-approved step (firewall + TLS review), not done here.

using System.ComponentModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Win32.SafeHandles;

const int MaxFrame = 1024 * 1024;
const int Port = 9090;
var SessionTtl = TimeSpan.FromHours(8);

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The Windows gateway requires Windows.");

var sessions = new SessionStore(SessionTtl);
var logins = new LoginThrottle();

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    // Loopback only: this slice is local development, not a remote listener.
    // ListenLocalhost covers both 127.0.0.1 and ::1 (relevant when reached
    // through an SSH tunnel, which Windows sshd may forward over ::1).
    // UseHttps() with no certificate loads ASP.NET Core's own HTTPS
    // development certificate (`dotnet dev-certs https`), which Kestrel's
    // TLS stack is tested against; a hand-rolled self-signed certificate
    // here crashed the process on the first handshake in testing.
    // HTTP/1.1 only: this client never negotiates HTTP/2, and an ALPN/TLS
    // crash reproduced on the test machine regardless of which certificate
    // was used, which disabling HTTP/2 is the standard first thing to rule
    // out for.
    options.ListenLocalhost(Port, listen =>
    {
        listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
        listen.UseHttps();
    });
});

var app = builder.Build();
// Minimal browser UI (login + a terminal page over the stream channel), not
// an upstream Cockpit shell port: see docs/adr/0003-cockpit-ws-contract.md.
// wwwroot content is served unauthenticated (this is loopback-only, and
// terminal.html cannot do anything without a valid "cockpit" cookie, since
// /cockpit/socket itself still requires one).
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

app.MapGet("/cockpit/login", (HttpContext context) => HandleLogin(context, sessions, logins));

// Real cockpit-ws builds these from every installed package's manifest.json
// at request time (src/cockpit/packages.py's load_manifests_js/_json). This
// gateway ships exactly one package (the "shell" UI, copied prebuilt into
// wwwroot/cockpit/shell per docs/adr/0003-cockpit-ws-contract.md); any page
// shell.js would normally reach through another package's manifest (system
// info, services, users, ...) has nothing to show, which is deliberate: this
// slice has no backend for those, not a bug to fix here.
var shellManifest = JsonDocument.Parse(File.ReadAllText(
    Path.Combine(app.Environment.WebRootPath, "cockpit", "shell", "manifest.json"))).RootElement;
var manifestsJson = JsonSerializer.Serialize(new { shell = shellManifest });
app.MapGet("/cockpit/manifests.json", () => Results.Text(manifestsJson, "application/json"));
app.MapGet("/cockpit/manifests-i18n.js", () => Results.Text($$"""
    (function (root, data) {
        if (typeof define === 'function' && define.amd) {
            define(data);
        }
        if (typeof cockpit === 'object') {
            cockpit.manifests = data;
        } else {
            root.manifests = data;
        }
    }(this, {{manifestsJson}}))
    """, "text/javascript"));
// No translation catalog is shipped (English only); this is the same empty
// catalog shape real cockpit-ws falls back to when no better match exists
// for the client's negotiated language.
app.MapGet("/cockpit/po.js", () => Results.Text(
    """cockpit.locale({ "": { "plural-forms": (n) => (n != 1), "language": "en", "language-direction": "ltr" } })""",
    "text/javascript"));

app.MapGet("/health", (HttpContext context) =>
    SessionFromCookie(context, sessions) is not null ? Results.Ok(new { status = "ok" }) : Results.Unauthorized());

app.MapGet("/cockpit/socket", async context => await HandleSocket(context, sessions, app.Logger));

await app.RunAsync();

static IResult HandleLogin(HttpContext context, SessionStore sessions, LoginThrottle logins)
{
    var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    var header = context.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Basic ", StringComparison.Ordinal))
        return Results.Unauthorized();

    string user, password;
    try
    {
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..]));
        var sep = decoded.IndexOf(':');
        if (sep < 0) return Results.Unauthorized();
        user = decoded[..sep];
        password = decoded[(sep + 1)..];
    }
    catch (FormatException)
    {
        return Results.Unauthorized();
    }

    if (!logins.Allow(remote, user))
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);

    // "." = local account database. A UPN-style name ("user@domain", no
    // backslash) must instead carry no separate domain argument at all.
    string? domain = ".";
    var splitIndex = user.IndexOf('\\');
    if (splitIndex >= 0)
    {
        domain = user[..splitIndex];
        user = user[(splitIndex + 1)..];
    }
    else if (user.Contains('@'))
    {
        domain = null;
    }

    if (!NativeLogon.Validate(user, domain, password, out var identitySid))
    {
        logins.RecordFailure(remote, user);
        return Results.Unauthorized();
    }
    logins.RecordSuccess(remote, user);

    var token = sessions.Create(user, domain, password, identitySid);
    context.Response.Cookies.Append("cockpit", token, new CookieOptions
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
    });
    return Results.Json(new { user });
}

static Session? SessionFromCookie(HttpContext context, SessionStore sessions)
{
    if (!context.Request.Cookies.TryGetValue("cockpit", out var token) || token is null)
        return null;
    return sessions.Get(token);
}

static bool ValidOrigin(HttpContext context)
{
    var raw = context.Request.Headers.Origin.ToString();
    if (!Uri.TryCreate(raw, UriKind.Absolute, out var origin))
        return false;
    return string.Equals(origin.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
}

static async Task HandleSocket(HttpContext context, SessionStore sessions, ILogger logger)
{
    var session = SessionFromCookie(context, sessions);
    if (session is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (!context.WebSockets.IsWebSocketRequest || !ValidOrigin(context) ||
        !context.WebSockets.WebSocketRequestedProtocols.Contains("cockpit1"))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync("cockpit1");
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    var outbound = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
    var writer = PumpOutbound(socket, outbound.Reader, cancel.Token);

    try
    {
        await SendControl(outbound.Writer, "", new { command = "init", version = 1, host = "localhost" });

        var initRaw = await ReceiveMessage(socket, cancel.Token);
        if (initRaw is null)
            return;
        var (initChannel, initPayload) = Split(initRaw);
        if (initChannel != "" || !JsonDocument.Parse(initPayload).RootElement.TryGetProperty("command", out var cmd) ||
            cmd.GetString() != "init")
        {
            // The response has already been upgraded; there is no HTTP status
            // left to set. Closing the socket is the only signal available.
            return;
        }

        var channels = new ConcurrentDictionary<string, ChannelContext>();
        while (true)
        {
            var raw = await ReceiveMessage(socket, cancel.Token);
            if (raw is null)
                break;
            var (channelName, payload) = Split(raw);
            if (channelName != "")
            {
                // Forwarded to the channel's stdin, if it has one open (the
                // terminal page's stream channel does; a one-shot spawn with
                // nothing writing to it just never drains the queue).
                if (channels.TryGetValue(channelName, out var dataCtx))
                    dataCtx.Stdin.TryWrite(Encoding.UTF8.GetBytes(payload));
                continue;
            }

            var message = JsonDocument.Parse(payload).RootElement;
            var command = message.TryGetProperty("command", out var c) ? c.GetString() : null;
            switch (command)
            {
                case "open":
                    HandleOpen(message, session!, outbound.Writer, channels, cancel.Token, logger);
                    break;
                case "close" when message.TryGetProperty("channel", out var closeChannel):
                    if (channels.TryRemove(closeChannel.GetString() ?? "", out var toCancel))
                    {
                        toCancel.Stdin.TryComplete();
                        toCancel.Cancel.Cancel();
                    }
                    break;
                case "done" when message.TryGetProperty("channel", out var doneChannel):
                    // The client has no more input to send; let the forwarder
                    // close the process's stdin instead of discarding this.
                    if (channels.TryGetValue(doneChannel.GetString() ?? "", out var doneCtx))
                        doneCtx.Stdin.TryComplete();
                    break;
                default:
                    break;
            }
        }

        foreach (var ctx in channels.Values)
        {
            ctx.Stdin.TryComplete();
            ctx.Cancel.Cancel();
        }
    }
    catch (OperationCanceledException)
    {
        // Disconnect.
    }
    catch (Exception error) when (error is IOException or WebSocketException or JsonException or InvalidDataException)
    {
        logger.LogWarning("Cockpit socket ended: {Error}", error.GetType().Name);
    }
    catch (Exception error)
    {
        // Anything else here would otherwise escape as an unhandled exception
        // on an already-upgraded connection, which has no HTTP status left to
        // report and so just looks like the TCP connection dying to the
        // client. Logging it is strictly better than that even though this
        // slice has no more specific handling for it yet.
        logger.LogError(error, "Cockpit socket ended on an unexpected exception");
    }
    finally
    {
        cancel.Cancel();
        outbound.Writer.TryComplete();
        await writer;
    }
}

static void HandleOpen(JsonElement message, Session session, ChannelWriter<ReadOnlyMemory<byte>> outbound,
    ConcurrentDictionary<string, ChannelContext> channels, CancellationToken linked, ILogger logger)
{
    var channel = message.GetProperty("channel").GetString() ?? "";
    var payload = message.TryGetProperty("payload", out var p) ? p.GetString() : null;
    var channelCancel = CancellationTokenSource.CreateLinkedTokenSource(linked);
    var stdin = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
    channels[channel] = new ChannelContext(channelCancel, stdin.Writer);

    if (payload != "stream")
    {
        _ = SendControl(outbound, "", new { command = "close", channel, problem = "not-supported" });
        channels.TryRemove(channel, out _);
        return;
    }

    if (!message.TryGetProperty("spawn", out var spawnElement) || spawnElement.ValueKind != JsonValueKind.Array)
    {
        _ = SendControl(outbound, "", new { command = "close", channel, problem = "protocol-error" });
        channels.TryRemove(channel, out _);
        return;
    }
    var argv = spawnElement.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();

    var superuser = message.TryGetProperty("superuser", out var su) && su.GetString() == "require";
    if (superuser)
    {
        // No privilege-elevation model exists in this slice (ADR 0003). Fail the
        // same way a user without sudo rights would upstream, so cockpit-mcp-gateway's
        // existing hint text ("needs sudo rights") applies.
        _ = SendControl(outbound, "", new { command = "close", channel, problem = "terminated",
            message = "Elevation is not implemented by this Windows gateway slice." });
        channels.TryRemove(channel, out _);
        return;
    }

    _ = Task.Run(() => RunSpawn(channel, argv, session, outbound, stdin.Reader, channelCancel.Token, logger)
        .ContinueWith(t => channels.TryRemove(channel, out _)), channelCancel.Token);
}

static async Task RunSpawn(string channel, string[] argv, Session session,
    ChannelWriter<ReadOnlyMemory<byte>> outbound, ChannelReader<byte[]> stdin, CancellationToken token, ILogger logger)
{
    try
    {
        await RunSpawnCore(channel, argv, session, outbound, stdin, token);
    }
    catch (ChannelClosedException)
    {
        // The socket closed while this channel's process was still running;
        // there is nowhere left to report the result.
    }
}

static async Task RunSpawnCore(string channel, string[] argv, Session session,
    ChannelWriter<ReadOnlyMemory<byte>> outbound, ChannelReader<byte[]> stdin, CancellationToken token)
{
    if (argv.Length == 0)
    {
        await SendControl(outbound, "", new { command = "close", channel, problem = "protocol-error" });
        return;
    }

    // The gateway's own cwd (its launcher's Temp dir) is often unreadable by
    // the target user; System32 is readable by every account.
    var workingDirectory = Environment.SystemDirectory;

    // Cross-user spawn only when the authenticated user differs from the gateway
    // process identity; same-identity spawn avoids the cross-user desktop-ACL
    // failure handled below. Both branches are wrapped as ISpawnedProcess:
    // Process.GetProcessById for a cross-user PID was tried and dropped —
    // waiting on it never completed, seemingly for the same reason (a Secondary
    // Logon service RPC boundary) that cross-user pipes don't signal EOF below.
    // The native CreateProcessWithLogonW handle is used directly instead.
    ISpawnedProcess child;
    Stream stdoutSource;
    Func<CancellationToken, Task<string>> readStderr;
    if (session.IsProcessIdentity)
    {
        var start = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var a in argv.Skip(1))
            start.ArgumentList.Add(a);
        Process managed;
        try
        {
            managed = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned null.");
        }
        catch (Win32Exception error)
        {
            await SendControl(outbound, "", new { command = "close", channel, problem = ProblemFor(error), message = error.Message });
            return;
        }
        _ = ForwardStdin(stdin, managed.StandardInput.BaseStream, token);
        stdoutSource = managed.StandardOutput.BaseStream;
        readStderr = t => managed.StandardError.ReadToEndAsync(t);
        child = new ManagedSpawnedProcess(managed);
    }
    else
    {
        NativeSpawn.Result spawned;
        try
        {
            spawned = NativeSpawn.Start(argv, workingDirectory, session.User, session.Domain, session.Password);
        }
        catch (Win32Exception error)
        {
            await SendControl(outbound, "", new { command = "close", channel, problem = ProblemFor(error), message = error.Message });
            return;
        }
        _ = ForwardStdin(stdin, spawned.Stdin, token);
        stdoutSource = spawned.Stdout;
        // Not StreamReader.ReadToEndAsync: on the cancellation this path relies
        // on (see drainCts below) it discards everything read so far instead
        // of returning it.
        readStderr = async t =>
        {
            using var ms = new MemoryStream();
            var buf = new byte[4096];
            try
            {
                int n;
                while ((n = await spawned.Stderr.ReadAsync(buf, t)) > 0)
                    ms.Write(buf, 0, n);
            }
            catch (OperationCanceledException) { /* return what was captured */ }
            return Encoding.UTF8.GetString(ms.ToArray());
        };
        child = spawned;
    }

    using var childDisposable = child;
    // Process pipe reads are not true async I/O on Windows: a cancelled token
    // alone will not unblock a pending ReadAsync. Kill the process directly.
    using var killOnCancel = token.Register(() =>
    {
        try { if (!child.HasExited) child.Kill(); }
        catch (InvalidOperationException) { /* already exited */ }
        catch (Win32Exception) { /* no permission to signal a different user's process */ }
    });

    await SendControl(outbound, "", new { command = "ready", channel, pid = child.Id });

    // CreateProcessWithLogonW's pipes (cross-user spawn) can fail to signal
    // EOF even after the process has exited: that API goes through the
    // Secondary Logon service, which appears to keep its own duplicate of the
    // write handle, so the OS never sees every write handle closed. Racing
    // the read loop against a short grace period after the process exits
    // avoids hanging forever on an EOF that will never arrive; by then any
    // output the process produced is already sitting in the pipe buffer, so
    // the grace period just has to be long enough to drain it, not to wait
    // for more output.
    using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(token);
    _ = Task.Run(async () =>
    {
        try { await child.WaitForExitAsync(token); }
        catch (OperationCanceledException) { return; }
        catch (InvalidOperationException) { return; }
        try { await Task.Delay(TimeSpan.FromSeconds(2), token); }
        catch (OperationCanceledException) { return; }
        drainCts.Cancel();
    }, token);

    var stderrTask = readStderr(drainCts.Token);
    var pending = Array.Empty<byte>();
    try
    {
        var buffer = new byte[16 * 1024];
        var stdout = stdoutSource;
        int read;
        while ((read = await stdout.ReadAsync(buffer.AsMemory(), drainCts.Token)) > 0)
        {
            // A chunk boundary can split a multi-byte UTF-8 character; the client
            // decodes each WebSocket message independently with errors="replace",
            // so a split character would otherwise come through corrupted. Hold
            // back any trailing incomplete sequence for the next read.
            var combined = pending.Length == 0 ? buffer.AsSpan(0, read).ToArray() : Concat(pending, buffer.AsSpan(0, read).ToArray());
            var completeLength = LastCompleteUtf8Boundary(combined);
            pending = combined[completeLength..];
            if (completeLength == 0)
                continue;
            var channelBytes = Encoding.UTF8.GetBytes(channel + "\n");
            var frame = new byte[channelBytes.Length + completeLength];
            channelBytes.CopyTo(frame, 0);
            Array.Copy(combined, 0, frame, channelBytes.Length, completeLength);
            await outbound.WriteAsync(frame, token);
        }
        if (pending.Length > 0)
        {
            // End of stream with a still-incomplete trailing sequence: the source
            // produced invalid UTF-8, so send it as-is rather than drop it silently.
            var channelBytes = Encoding.UTF8.GetBytes(channel + "\n");
            var frame = new byte[channelBytes.Length + pending.Length];
            channelBytes.CopyTo(frame, 0);
            pending.CopyTo(frame, channelBytes.Length);
            await outbound.WriteAsync(frame, token);
        }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested)
    {
        if (!child.HasExited) child.Kill();
    }
    catch (OperationCanceledException)
    {
        // Only the drain grace period elapsed; the process had already
        // exited by the time this fired, so there is nothing left to kill.
    }

    string stderrText;
    try { stderrText = await stderrTask; }
    catch { stderrText = ""; }

    await child.WaitForExitAsync(CancellationToken.None);
    await SendControl(outbound, "", new { command = "done", channel });
    await SendControl(outbound, "", new { command = "close", channel, exitStatus = child.ExitCode, message = stderrText });
}

static string ProblemFor(Win32Exception error) => error.NativeErrorCode switch
{
    2 or 3 => "not-found",        // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND
    5 or 1326 => "access-denied", // ERROR_ACCESS_DENIED / ERROR_LOGON_FAILURE
    _ => "internal-error",
};

// Drains the channel's inbound data frames into the process's stdin, for a
// terminal-style channel where the client keeps typing after the process
// starts. A one-shot spawn with nothing writing to its stdin channel just
// never has this do anything until the channel closes, which completes the
// reader and closes the stream below.
static async Task ForwardStdin(ChannelReader<byte[]> stdin, Stream target, CancellationToken token)
{
    try
    {
        await foreach (var chunk in stdin.ReadAllAsync(token))
        {
            await target.WriteAsync(chunk, token);
            await target.FlushAsync(token);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
    finally
    {
        try { target.Close(); } catch (IOException) { }
    }
}

static byte[] Concat(byte[] first, byte[] second)
{
    var result = new byte[first.Length + second.Length];
    first.CopyTo(result, 0);
    second.CopyTo(result, first.Length);
    return result;
}

// Returns how many leading bytes of `buffer` form complete UTF-8 sequences,
// so a continuation byte for a not-yet-fully-read multi-byte character is
// never sent in a frame by itself.
static int LastCompleteUtf8Boundary(byte[] buffer)
{
    var len = buffer.Length;
    for (var back = 1; back <= 4 && back <= len; back++)
    {
        var b = buffer[len - back];
        if ((b & 0b1100_0000) != 0b1000_0000)
        {
            // b starts a sequence: 0xxxxxxx (1 byte), 110xxxxx (2),
            // 1110xxxx (3), 11110xxx (4).
            var sequenceLength = b < 0x80 ? 1 : b < 0xE0 ? 2 : b < 0xF0 ? 3 : 4;
            return back < sequenceLength ? len - back : len;
        }
    }
    return len;
}

static async Task SendControl(ChannelWriter<ReadOnlyMemory<byte>> outbound, string channel, object body)
{
    // "exitStatus" is renamed to the wire's "exit-status" key explicitly because
    // C# property names cannot contain '-'.
    var json = JsonSerializer.Serialize(body).Replace("\"exitStatus\"", "\"exit-status\"");
    var bytes = Encoding.UTF8.GetBytes(channel + "\n" + json);
    await outbound.WriteAsync(bytes);
}

static async Task PumpOutbound(WebSocket socket, ChannelReader<ReadOnlyMemory<byte>> reader, CancellationToken token)
{
    try
    {
        await foreach (var frame in reader.ReadAllAsync(token))
        {
            if (socket.State != WebSocketState.Open)
                return;
            await socket.SendAsync(frame, WebSocketMessageType.Binary, true, token);
        }
    }
    catch (OperationCanceledException)
    {
        // Disconnect.
    }
}

static (string channel, string payload) Split(string raw)
{
    var idx = raw.IndexOf('\n');
    return idx < 0 ? (raw, "") : (raw[..idx], raw[(idx + 1)..]);
}

static async Task<string?> ReceiveMessage(WebSocket socket, CancellationToken token)
{
    var buffer = new byte[16 * 1024];
    using var message = new MemoryStream();
    while (true)
    {
        WebSocketReceiveResult result;
        try
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
        }
        catch (WebSocketException)
        {
            return null;
        }
        if (result.MessageType == WebSocketMessageType.Close)
            return null;
        if (message.Length + result.Count > MaxFrame)
            throw new InvalidDataException("WebSocket message too large.");
        message.Write(buffer, 0, result.Count);
        if (result.EndOfMessage)
            return Encoding.UTF8.GetString(message.ToArray());
    }
}

sealed record ChannelContext(CancellationTokenSource Cancel, ChannelWriter<byte[]> Stdin);

// Same-identity spawn uses .NET's own Process (full fidelity: real async pipe
// reads, reliable exit detection). Cross-user spawn (NativeSpawn.Result) uses
// a directly-held CreateProcessWithLogonW process handle instead of
// Process.GetProcessById, which was tried and does not reliably report exit
// for a process spawned as a different user on this platform.
interface ISpawnedProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    void Kill();
    Task WaitForExitAsync(CancellationToken token);
}

sealed class ManagedSpawnedProcess(Process process) : ISpawnedProcess
{
    public int Id => process.Id;
    public bool HasExited => process.HasExited;
    public int ExitCode => process.ExitCode;
    public void Kill() => process.Kill(entireProcessTree: true);
    public Task WaitForExitAsync(CancellationToken token) => process.WaitForExitAsync(token);
    public void Dispose() => process.Dispose();
}

sealed class Session
{
    public required string User { get; init; }
    public required string? Domain { get; init; }
    public required string Password { get; init; }
    public required bool IsProcessIdentity { get; init; }
    public required DateTimeOffset Expiry { get; init; }
}

sealed class SessionStore(TimeSpan ttl)
{
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    public string Create(string user, string? domain, string password, string? identitySid)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var isProcessIdentity = identitySid is not null && identitySid == CurrentProcessSid();
        _sessions[token] = new Session
        {
            User = user,
            Domain = domain,
            Password = password,
            IsProcessIdentity = isProcessIdentity,
            Expiry = DateTimeOffset.UtcNow + ttl,
        };
        return token;
    }

    public Session? Get(string token)
    {
        if (!_sessions.TryGetValue(token, out var session))
            return null;
        if (session.Expiry < DateTimeOffset.UtcNow)
        {
            _sessions.TryRemove(token, out _);
            return null;
        }
        return session;
    }

    private static string CurrentProcessSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? "";
    }
}

sealed class LoginThrottle
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Reset)> _failures = new();

    public bool Allow(string remote, string user)
    {
        var key = remote + "|" + user;
        if (_failures.TryGetValue(key, out var entry) && entry.Reset > DateTimeOffset.UtcNow)
            return entry.Count < MaxFailures;
        return true;
    }

    public void RecordFailure(string remote, string user)
    {
        var key = remote + "|" + user;
        _failures.AddOrUpdate(key,
            _ => (1, DateTimeOffset.UtcNow + Window),
            (_, old) => old.Reset > DateTimeOffset.UtcNow ? (old.Count + 1, old.Reset) : (1, DateTimeOffset.UtcNow + Window));
    }

    public void RecordSuccess(string remote, string user) => _failures.TryRemove(remote + "|" + user, out _);
}

// Cross-user process spawn via CreateProcessWithLogonW, bypassing .NET's
// built-in ProcessStartInfo.UserName/Password path. That path leaves
// STARTUPINFO.lpDesktop unset, so the child inherits (or tries to use) the
// gateway's interactive window station/desktop, which a different Windows
// account is not ACL'd to use; the observed failure was cmd.exe exiting
// 0xC0000142 (STATUS_DLL_INIT_FAILED) with no output at all. Setting
// lpDesktop to an empty string (not null) is the documented fix: it tells
// Windows to give the new process its own, non-interactive desktop instead.
static class NativeSpawn
{
    private const int StartfUseStdHandles = 0x100;
    private const int CreateNoWindow = 0x08000000;
    private const int CreateUnicodeEnvironment = 0x00000400;
    private const int LogonWithProfile = 1;
    private const int HandleFlagInherit = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithLogonW(string userName, string? domain, string password,
        int logonFlags, string? applicationName, string commandLine, int creationFlags,
        IntPtr environment, string currentDirectory, ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle readHandle, out SafeFileHandle writeHandle,
        ref SecurityAttributes pipeAttributes, int size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode,
        uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeoutMs, IntPtr securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint shareMode,
        ref SecurityAttributes securityAttributes, uint creationDisposition, uint flags, IntPtr template);

    private const uint PipeAccessInbound = 0x00000001;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;

    // CreatePipe's anonymous pipes cannot be opened overlapped: a FileStream
    // built on one with isAsync:true silently falls back to a blocking
    // ReadFile on a thread-pool thread, which a CancellationToken cannot
    // actually interrupt (it only takes effect between reads). That alone
    // would just be a missed-cancellation bug; combined with
    // CreateProcessWithLogonW's pipes not reliably signaling EOF on this
    // platform (see RunSpawnCore's drainCts comment), a pending read on an
    // anonymous pipe can never be unblocked at all. A named pipe created
    // with FILE_FLAG_OVERLAPPED supports real overlapped I/O, so .NET's
    // cancellation actually cancels the pending read via CancelIoEx.
    private static (SafeFileHandle server, SafeFileHandle client) CreateOverlappedPipePair()
    {
        var name = $@"\\.\pipe\cockpit-ws-{Guid.NewGuid():N}";
        var server = CreateNamedPipeW(name, PipeAccessInbound | FileFlagOverlapped, 0, 1, 0, 4096, 0, IntPtr.Zero);
        if (server.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var inheritable = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = 1 };
        var client = CreateFileW(name, GenericWrite, 0, ref inheritable, OpenExisting, 0, IntPtr.Zero);
        if (client.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            server.Dispose();
            throw new Win32Exception(error);
        }
        return (server, client);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, int mask, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr handle, uint exitCode);

    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 0x102;

    // Implements ISpawnedProcess (declared alongside RunSpawnCore) directly
    // on the native CreateProcessWithLogonW handle rather than reattaching
    // via Process.GetProcessById, to avoid relying on .NET's own process
    // machinery for a process this call did not start through Process.Start.
    public sealed class Result : ISpawnedProcess
    {
        public required int Pid { get; init; }
        public required IntPtr ProcessHandle { private get; init; }
        public required FileStream Stdout { get; init; }
        public required FileStream Stderr { get; init; }
        public required FileStream Stdin { get; init; }

        public int Id => Pid;

        public bool HasExited => WaitForSingleObject(ProcessHandle, 0) == WaitObject0;

        public int ExitCode
        {
            get
            {
                GetExitCodeProcess(ProcessHandle, out var code);
                return unchecked((int)code);
            }
        }

        public void Kill() => TerminateProcess(ProcessHandle, unchecked((uint)-1));

        public Task WaitForExitAsync(CancellationToken token) => Task.Run(() =>
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (WaitForSingleObject(ProcessHandle, 200) != WaitTimeout)
                    return;
            }
        }, token);

        public void Dispose()
        {
            CloseHandle(ProcessHandle);
            Stdout.Dispose();
            Stderr.Dispose();
            Stdin.Dispose();
        }
    }

    public static Result Start(string[] argv, string workingDirectory, string user, string? domain, string password)
    {
        var inheritable = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = 1 };

        var (stdoutRead, stdoutWrite) = CreateOverlappedPipePair();
        var (stderrRead, stderrWrite) = CreateOverlappedPipePair();
        // A caller that never writes to Result.Stdin (a one-shot spawn) just
        // leaves the write end open with nothing sent; the child's read of
        // its own stdin blocks, same as it would with a real empty terminal
        // input, until RunSpawnCore's own cancellation kills the process.
        // Plain CreatePipe is fine for the write side: writes rarely block,
        // so the non-cancellable-I/O problem overlapped stdout/stderr work
        // around does not apply here.
        if (!CreatePipe(out var stdinRead, out var stdinWrite, ref inheritable, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        SetHandleInformation(stdinWrite, HandleFlagInherit, 0);

        var startupInfo = new StartupInfo
        {
            Cb = Marshal.SizeOf<StartupInfo>(),
            Desktop = "",
            Flags = StartfUseStdHandles,
            StdInput = stdinRead.DangerousGetHandle(),
            StdOutput = stdoutWrite.DangerousGetHandle(),
            StdError = stderrWrite.DangerousGetHandle(),
        };

        var commandLine = QuoteCommandLine(argv);
        var ok = CreateProcessWithLogonW(user, domain, password, LogonWithProfile, null, commandLine,
            CreateNoWindow | CreateUnicodeEnvironment, IntPtr.Zero, workingDirectory, ref startupInfo,
            out var processInfo);
        var error = Marshal.GetLastWin32Error();
        GC.KeepAlive(stdinRead);
        GC.KeepAlive(stdoutWrite);
        GC.KeepAlive(stderrWrite);

        // The child-side handles must be closed on the parent's side once the
        // child process has them, or the parent's read ends never see EOF.
        // stdinWrite is the parent's side of stdin, not a child-side handle:
        // it stays open so the gateway can still write to it (ForwardStdin).
        stdinRead.Dispose();
        stdoutWrite.Dispose();
        stderrWrite.Dispose();

        if (!ok)
        {
            stdoutRead.Dispose();
            stderrRead.Dispose();
            stdinWrite.Dispose();
            throw new Win32Exception(error);
        }

        CloseHandle(processInfo.Thread);
        return new Result
        {
            Pid = processInfo.ProcessId,
            ProcessHandle = processInfo.Process,
            Stdout = new FileStream(stdoutRead, FileAccess.Read, 4096, isAsync: true),
            Stderr = new FileStream(stderrRead, FileAccess.Read, 4096, isAsync: true),
            Stdin = new FileStream(stdinWrite, FileAccess.Write, 4096, isAsync: false),
        };
    }

    private static string QuoteCommandLine(string[] argv)
    {
        var sb = new StringBuilder();
        foreach (var arg in argv)
        {
            if (sb.Length > 0) sb.Append(' ');
            QuoteArgument(arg, sb);
        }
        return sb.ToString();
    }

    // CommandLineToArgvW-compatible quoting (the inverse of how Windows
    // itself parses a command line back into argv).
    private static void QuoteArgument(string arg, StringBuilder sb)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        for (var i = 0; i < arg.Length; i++)
        {
            var backslashes = 0;
            while (i < arg.Length && arg[i] == '\\')
            {
                backslashes++;
                i++;
            }
            if (i == arg.Length)
            {
                sb.Append('\\', backslashes * 2);
                break;
            }
            if (arg[i] == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(arg[i]);
            }
        }
        sb.Append('"');
    }
}

static class NativeLogon
{
    private const int Logon32LogonNetworkClearText = 8;
    private const int Logon32ProviderDefault = 0;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUser(string lpszUsername, string? lpszDomain, string lpszPassword,
        int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    public static bool Validate(string user, string? domain, string password, out string? sid)
    {
        // "." means the local account database; null means `user` is itself
        // a UPN ("user@domain") and carries no separate domain argument.
        sid = null;
        if (!LogonUser(user, domain, password, Logon32LogonNetworkClearText,
            Logon32ProviderDefault, out var token))
            return false;
        try
        {
            using var identity = new WindowsIdentity(token);
            sid = identity.User?.Value;
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }
}

