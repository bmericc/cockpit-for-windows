// SPDX-License-Identifier: LGPL-2.1-or-later
// P1 cockpit-ws replacement slice: implements the real cockpit-ws HTTP/WebSocket
// contract used by cockpit clients (GET /cockpit/login with HTTP Basic -> "cockpit"
// cookie; GET /cockpit/socket, subprotocol "cockpit1", server sends "init" first;
// "stream" channel runs spawn argv as the authenticated Windows user and reports
// ready/data/done/close like cockpit-ws). This is a gateway-side spawn, not a port
// of cockpit-bridge: see docs/adr/0003-cockpit-ws-contract.md for the divergences.
//
// Can run interactively, from a scheduled task, or installed as a Windows
// Service (see installer/) -- UseWindowsService() below is a no-op outside
// the Service Control Manager, so none of that changes this file.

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

// ContentRootPath (and from it, the default WebRootPath = <root>/wwwroot)
// otherwise defaults to the caller's current working directory, which for a
// scheduled task or a real Windows Service launch is commonly
// C:\Windows\System32, not this exe's own folder -- there is no wwwroot
// there, so app.Environment.WebRootPath comes back null and every
// Path.Combine(WebRootPath, ...) call below throws ArgumentNullException at
// startup. AppContext.BaseDirectory is always this exe's own directory
// regardless of who launched it or what their working directory was.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
// A no-op unless the Service Control Manager actually launched this process;
// wires up the SCM's stop/shutdown signal and routes logs to the Windows
// Event Log instead of a console nobody will read under a service.
builder.Host.UseWindowsService();
builder.WebHost.ConfigureKestrel(options =>
{
    // ListenAnyIP, not ListenLocalhost: the user explicitly asked to reach
    // this gateway from another machine on the LAN for a one-off manual
    // browser check, which needs a real network interface, not just loopback
    // (127.0.0.1/::1). This is still a self-signed dev certificate with no
    // production hardening behind it (no real TLS trust, no rate-limit
    // review beyond login, no firewall-scope decision) — narrowing this back
    // to loopback, or deciding how it should actually be exposed, is still
    // open before anything beyond this manual check.
    // UseHttps() with no certificate loads ASP.NET Core's own HTTPS
    // development certificate (`dotnet dev-certs https`), which Kestrel's
    // TLS stack is tested against; a hand-rolled self-signed certificate
    // here crashed the process on the first handshake in testing.
    // HTTP/1.1 only: this client never negotiates HTTP/2, and an ALPN/TLS
    // crash reproduced on the test machine regardless of which certificate
    // was used, which disabling HTTP/2 is the standard first thing to rule
    // out for.
    options.ListenAnyIP(Port, listen =>
    {
        listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
        listen.UseHttps();
    });
});

var app = builder.Build();

// Needed so a session-0 Windows Service can still spawn a process onto the
// interactive user's WinSta0/Default desktop (see NativeSpawn below). The
// 0xC0000142 crash this was once blamed for (see git history) turned out to
// be Kaspersky flagging the scheduled-task launch mechanism itself, not this
// code -- confirmed by a trivial `whoami` scheduled task crashing the exact
// same way with Kaspersky active and working with it disabled.
NativeSpawn.GrantSessionAccess(app.Logger);

// Static shell/login pages, not an upstream Cockpit shell port: see
// docs/adr/0003-cockpit-ws-contract.md. wwwroot content is served
// unauthenticated except the shell itself: unlike /cockpit/socket, a plain
// static-file GET has no cookie check of its own, so a direct or
// history-replayed request for /cockpit/shell/* with no valid session
// rendered the real shell UI, which then fails open-ing its own
// session-control channel and shows its "Connection failed" EarlyFailure
// page instead of ever reaching the login form.
app.Use(async (context, next) =>
{
    // The real client requests package pages as "/@<host>/<package>/..."
    // (pkg/shell/util.jsx's compute_frame_url), not "/cockpit/<package>/...";
    // real cockpit-ws's multi-host routing maps the host segment to a
    // specific machine's bridge. This gateway only ever has one host
    // ("localhost"), so the rewrite is just dropping that segment.
    var path = context.Request.Path.Value ?? "";
    if (path.StartsWith("/@", StringComparison.Ordinal))
    {
        var afterHost = path.IndexOf('/', 2);
        if (afterHost > 0)
            context.Request.Path = "/cockpit" + path[afterHost..];
    }

    if (context.Request.Path.StartsWithSegments("/cockpit/shell") &&
        SessionFromCookie(context, sessions) is null)
    {
        context.Response.Redirect("/");
        return;
    }
    await next();
});
// Explicit, and placed right here: with no explicit UseRouting() call at
// all, ASP.NET Core's minimal-hosting model auto-inserts routing at the very
// START of the pipeline -- before the path-rewrite above ever runs -- so
// every endpoint (MapGet routes, MapFallback) was being matched against the
// original "/@host/..." path, never the rewritten one. A dotted path like
// "po.js" or "manifests.json" then matched nothing at all: not the real
// route (wrong path) and not MapFallback either (its implicit route pattern
// excludes anything that looks like a file), producing a bare 404 no matter
// what the path was rewritten to. Only non-dotted fallback paths "worked" by
// accident, via MapFallback's lenient default pattern. Calling UseRouting()
// explicitly here, after the rewrite, makes routing match the final path
// instead.
app.UseRouting();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

// Explicit, not left to UseDefaultFiles: with MapFallback also registered
// (below), that implicit "/" -> "/index.html" rewrite stopped taking
// priority over the fallback route in testing, turning every request for
// "/" into a redirect-to-"/" loop. An explicit route for the exact path
// always outranks a fallback pattern, so this sidesteps that regardless of
// the underlying cause.
app.MapGet("/", async context => await context.Response.SendFileAsync(
    Path.Combine(app.Environment.WebRootPath!, "index.html")));

app.MapGet("/cockpit/login", (HttpContext context) => HandleLogin(context, sessions, logins));

// Real cockpit-ws builds these from every installed package's manifest.json
// at request time (src/cockpit/packages.py's load_manifests_js/_json). This
// gateway ships whichever prebuilt packages exist as a subfolder of
// wwwroot/cockpit with their own manifest.json (currently "shell" and
// "system", both copied prebuilt per docs/adr/0003-cockpit-ws-contract.md);
// any page one of them reaches through a backend this slice doesn't have
// (systemd units, networking, users, ...) has nothing real to show, which is
// deliberate, not a bug to fix here.
var cockpitRoot = Path.Combine(app.Environment.WebRootPath, "cockpit");
var manifests = new Dictionary<string, JsonElement>();
foreach (var dir in Directory.EnumerateDirectories(cockpitRoot))
{
    var manifestPath = Path.Combine(dir, "manifest.json");
    if (File.Exists(manifestPath))
        manifests[Path.GetFileName(dir)] = JsonDocument.Parse(File.ReadAllText(manifestPath)).RootElement;
}
var manifestsJson = JsonSerializer.Serialize(manifests);
app.MapGet("/cockpit/manifests.json", () => Results.Text(manifestsJson, "application/json"));
var manifestsJs = $$"""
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
    """;
// Real cockpit-ws serves both from the same handler (src/cockpit/packages.py's
// load_manifests_js), "-i18n" only additionally keying off the client's
// negotiated language -- which doesn't matter here (English only, see the
// po.js route below), so both names get identical content.
app.MapGet("/cockpit/manifests-i18n.js", () => Results.Text(manifestsJs, "text/javascript"));
app.MapGet("/cockpit/manifests.js", () => Results.Text(manifestsJs, "text/javascript"));
// No translation catalog is shipped (English only); this is the same empty
// catalog shape real cockpit-ws falls back to when no better match exists
// for the client's negotiated language. Every package's own index.html
// references this as a same-directory "po.js", e.g. /cockpit/shell/po.js,
// not a single shared path, hence the route parameter.
app.MapGet("/cockpit/{package}/po.js", (string package) => Results.Text(
    """cockpit.locale({ "": { "plural-forms": (n) => (n != 1), "language": "en", "language-direction": "ltr" } })""",
    "text/javascript"));

app.MapGet("/health", (HttpContext context) =>
    SessionFromCookie(context, sessions) is not null ? Results.Ok(new { status = "ok" }) : Results.Unauthorized());

app.MapGet("/cockpit/socket", async context => await HandleSocket(context, sessions, app.Logger));

// Real cockpit-ws keeps the URL bar on a plain path like "/system" or
// "/system/terminal" -- shell.js's own client-side router (pkg/shell/base-
// index-pages.jsx) reads window.location.pathname itself to decide what to
// show; the server's only job is to serve the same shell/index.html however
// it was asked, so this is the catch-all for any path that isn't an actual
// file in wwwroot and isn't one of the routes above.
var shellIndexHtml = File.ReadAllText(Path.Combine(app.Environment.WebRootPath!, "cockpit", "shell", "index.html"))
    // shell/index.html's own asset tags (shell.css, cockpit.js, ...) are all
    // relative, written for being served at "/cockpit/shell/index.html".
    // Served instead at a plain path like "/system" (so the URL bar matches
    // the real product, see the fallback below), the browser would resolve
    // them relative to "/" instead and 404 every one of them; a <base> tag
    // fixes that without needing to rewrite each reference.
    .Replace("<head>", "<head>\n  <base href=\"/cockpit/shell/\">");
app.MapFallback(async context =>
{
    if (SessionFromCookie(context, sessions) is null)
    {
        context.Response.Redirect("/");
        return;
    }
    context.Response.ContentType = "text/html";
    await context.Response.WriteAsync(shellIndexHtml);
});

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
    var outbound = Channel.CreateUnbounded<(ReadOnlyMemory<byte> Bytes, bool Text)>();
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
                if (channels.TryGetValue(channelName, out var dataCtx))
                {
                    if (dataCtx.IsDbus)
                        HandleDbusMessage(channelName, payload, outbound.Writer, session!);
                    else
                        // Forwarded to the channel's stdin (the terminal
                        // page's stream channel has one; a one-shot spawn
                        // with nothing writing to it just never drains it).
                        dataCtx.Stdin.TryWrite(Encoding.UTF8.GetBytes(payload));
                }
                continue;
            }

            var message = JsonDocument.Parse(payload).RootElement;
            var command = message.TryGetProperty("command", out var c) ? c.GetString() : null;
            switch (command)
            {
                case "ping":
                    // transport.ts sends this every 30s and force-closes the
                    // whole connection with problem "timeout" if it doesn't
                    // see ANY message back from us in that window -- the
                    // reply's content doesn't matter to it, only that one
                    // arrives, but "pong" is what the real cockpit-ws sends.
                    _ = SendControl(outbound.Writer, "", new { command = "pong" });
                    break;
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

static void HandleOpen(JsonElement message, Session session, ChannelWriter<(ReadOnlyMemory<byte> Bytes, bool Text)> outbound,
    ConcurrentDictionary<string, ChannelContext> channels, CancellationToken linked, ILogger logger)
{
    var channel = message.GetProperty("channel").GetString() ?? "";
    var payload = message.TryGetProperty("payload", out var p) ? p.GetString() : null;
    var channelCancel = CancellationTokenSource.CreateLinkedTokenSource(linked);
    var stdin = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
    channels[channel] = new ChannelContext(channelCancel, stdin.Writer, IsDbus: payload == "dbus-json3");

    if (payload == "session-control")
    {
        // The real shell UI opens exactly one of these per page load, purely
        // to receive idle-timeout "countdown"/"logout" control messages
        // (pkg/shell/session.ts). This gateway does not implement idle
        // timeout, but the shell UI treats this channel closing with any
        // "problem" as a fatal early-boot failure (pkg/shell/shell.tsx:
        // `if (problem && !ready) return <EarlyFailure />`), so it must stay
        // open, not merely be acknowledged. It is closed like any other
        // channel when the socket disconnects.
        _ = SendControl(outbound, "", new { command = "ready", channel });
        return;
    }

    if (payload == "dbus-json3" && message.TryGetProperty("bus", out var busEl) && busEl.GetString() == "internal")
    {
        // The shell's own bootstrap (pkg/shell/state.tsx, machines/machines.js)
        // opens this exact channel to read cockpit.Config and watch
        // cockpit.Machines over Cockpit's client-side-emulated "internal"
        // D-Bus bus -- not a real system/session bus, so no real D-Bus
        // involvement is needed on this side. Machines.set_ready() (and so
        // Shell's own "ready" state, which gates its entire render) only
        // fires once a "cockpit.Machines" proxy for "/machines" receives a
        // property-changed notification, which requires both a "meta"
        // message (so pkg/lib/cockpit.js's DBusProxy.define() knows the
        // "Machines" property exists at all) and the "notify" itself, in
        // that order, on this channel. Without this, the shell never
        // becomes ready and silently renders nothing (no error, just an
        // empty <div id="shell">) forever.
        _ = SendControl(outbound, channel, new
        {
            meta = new Dictionary<string, object>
            {
                ["cockpit.Machines"] = new { properties = new Dictionary<string, object> { ["Machines"] = new { } } },
            },
        });
        _ = SendControl(outbound, channel, new
        {
            notify = new Dictionary<string, object>
            {
                ["/machines"] = new Dictionary<string, object>
                {
                    ["cockpit.Machines"] = new Dictionary<string, object>
                    {
                        ["Machines"] = new Dictionary<string, object>
                        {
                            ["localhost"] = new Dictionary<string, object>
                            {
                                ["visible"] = new { v = true },
                                ["address"] = new { v = "localhost" },
                                ["label"] = new { v = "localhost" },
                            },
                        },
                    },
                },
            },
        });
        return;
    }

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
    ChannelWriter<(ReadOnlyMemory<byte> Bytes, bool Text)> outbound, ChannelReader<byte[]> stdin, CancellationToken token, ILogger logger)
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
    ChannelWriter<(ReadOnlyMemory<byte> Bytes, bool Text)> outbound, ChannelReader<byte[]> stdin, CancellationToken token)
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
            await outbound.WriteAsync((frame, Text: false), token);
        }
        if (pending.Length > 0)
        {
            // End of stream with a still-incomplete trailing sequence: the source
            // produced invalid UTF-8, so send it as-is rather than drop it silently.
            var channelBytes = Encoding.UTF8.GetBytes(channel + "\n");
            var frame = new byte[channelBytes.Length + pending.Length];
            channelBytes.CopyTo(frame, 0);
            pending.CopyTo(frame, channelBytes.Length);
            await outbound.WriteAsync((frame, Text: false), token);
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

// The fake "internal" D-Bus bus's own protocol messages (see HandleOpen's
// dbus-json3 branch): a "call" (e.g. cockpit.Config.GetString) always
// errors as "cockpit.Config.KeyError" -- the one error name
// pkg/shell/state.tsx's #init_config() specifically treats as expected and
// doesn't log -- since no real config store exists here; a "watch" (sent
// by DBusProxy/DBusProxies to track property changes, used for the
// cockpit.Machines proxy) is just acknowledged so its promise resolves
// instead of hanging forever. "add-match"/"remove-match" carry no "id" and
// expect no reply at all.
static void HandleDbusMessage(string channel, string payload, ChannelWriter<(ReadOnlyMemory<byte> Bytes, bool Text)> outbound, Session session)
{
    var message = JsonDocument.Parse(payload).RootElement;
    if (!message.TryGetProperty("id", out var idEl))
        return;
    var id = idEl.GetString();

    if (message.TryGetProperty("call", out var call) && call.ValueKind == JsonValueKind.Array && call.GetArrayLength() >= 3)
    {
        var path = call[0].GetString();
        var method = call[2].GetString();
        if (path == "/user" && method == "GetAll")
        {
            // cockpit.user() (pkg/lib/cockpit.js) -- used by, among others,
            // the real terminal page to pick which shell to spawn -- calls
            // this and otherwise just hangs forever on a rejected promise,
            // which is what an unconditional KeyError here did: the
            // terminal page stayed on its "Loading..." placeholder with no
            // visible error at all.
            _ = SendControl(outbound, channel, new
            {
                reply = new object[]
                {
                    new
                    {
                        Id = new { v = 0 },
                        Gid = new { v = 0 },
                        Name = new { v = session.User },
                        Full = new { v = session.User },
                        Groups = new { v = Array.Empty<string>() },
                        Home = new { v = $"C:\\Users\\{session.User}" },
                        Shell = new { v = "powershell.exe" },
                    },
                },
                id,
            });
            return;
        }
        _ = SendControl(outbound, channel, new { error = new[] { "cockpit.Config.KeyError", "not found" }, id });
    }
    else if (message.TryGetProperty("watch", out _))
    {
        _ = SendControl(outbound, channel, new { reply = new object[] { Array.Empty<object>() }, id });
    }
}

static async Task SendControl(ChannelWriter<(ReadOnlyMemory<byte> Bytes, bool Text)> outbound, string channel, object body)
{
    // "exitStatus" is renamed to the wire's "exit-status" key explicitly because
    // C# property names cannot contain '-'.
    var json = JsonSerializer.Serialize(body).Replace("\"exitStatus\"", "\"exit-status\"");
    var bytes = Encoding.UTF8.GetBytes(channel + "\n" + json);
    // The real client (pkg/lib/cockpit/_internal/transport.ts dispatch_data)
    // rejects a binary frame whose channel prefix is empty ("Received invalid
    // binary message without a channel") -- an empty-channel control message
    // must travel as a WebSocket text frame, never binary.
    await outbound.WriteAsync((bytes, Text: true));
}

static async Task PumpOutbound(WebSocket socket, ChannelReader<(ReadOnlyMemory<byte> Bytes, bool Text)> reader, CancellationToken token)
{
    try
    {
        await foreach (var frame in reader.ReadAllAsync(token))
        {
            if (socket.State != WebSocketState.Open)
                return;
            var type = frame.Text ? WebSocketMessageType.Text : WebSocketMessageType.Binary;
            await socket.SendAsync(frame.Bytes, type, true, token);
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

sealed record ChannelContext(CancellationTokenSource Cancel, ChannelWriter<byte[]> Stdin, bool IsDbus = false);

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

// Cross-user process spawn via LogonUserW + CreateProcessAsUserW, bypassing
// .NET's built-in ProcessStartInfo.UserName/Password path (which goes
// through CreateProcessWithLogonW under the hood and leaves no way to
// target a specific window station/desktop or to run the child under a
// *different* logon than the caller's own session). The original failure
// mode on this path was cmd.exe exiting 0xC0000142 (STATUS_DLL_INIT_FAILED)
// with no output: a console-subsystem child cannot initialize across a
// session boundary (see docs/adr/0003-cockpit-ws-contract.md). Running the
// gateway itself in session 1 (the scheduled-task workaround used for every
// test so far) sidesteps that entirely; CreateProcessAsUserW targeting
// "winsta0\\default" plus GrantSessionAccess()'s ACL grant is what instead
// makes this work from *session 0* -- a real Windows Service -- too.
static class NativeSpawn
{
    private const int StartfUseStdHandles = 0x100;
    private const int CreateNoWindow = 0x08000000;
    private const int CreateUnicodeEnvironment = 0x00000400;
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

    // CreateProcessWithLogonW (the original approach here) always launches
    // through a fresh logon that inherits the *caller's* session -- when the
    // caller is itself in session 0 (a real Windows Service, not this one's
    // scheduled-task/interactive-session workaround), a console-subsystem
    // child fails to start under it (STATUS_DLL_INIT_FAILED; see ADR 0003 /
    // docs/progress.md). CreateProcessAsUserW with an explicit token does not
    // have that restriction, but unlike CreateProcessWithLogonW it does not
    // grant the new logon access to a window station/desktop, build the
    // user's environment block, or load their profile on its own -- Start()
    // below does all three explicitly, the same way PsExec and Microsoft's
    // own KB165194 ("How to make a window station and desktop accessible
    // after a service is installed") do it.
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUserW(string userName, string? domain, string password,
        int logonType, int logonProvider, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string? applicationName, string commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, int creationFlags,
        IntPtr environment, string currentDirectory, ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    private const int Logon32LogonInteractive = 2;
    private const int Logon32ProviderDefault = 0;

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProfileInfo
    {
        public int Size;
        public int Flags;
        public string UserName;
        public string? ProfilePath;
        public string? DefaultPath;
        public string? ServerName;
        public string? PolicyPath;
        public IntPtr Profile;
    }

    [DllImport("userenv.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LoadUserProfileW(IntPtr token, ref ProfileInfo profileInfo);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool UnloadUserProfile(IntPtr token, IntPtr profile);

    // --- window station / default desktop access grant (KB165194 approach) ---

    private const uint WinstaAllAccess = 0x37F;
    private const uint DesktopAllAccess = 0x1FF; // STANDARD_RIGHTS_REQUIRED | all DESKTOP_* bits
    private const int AclRevision = 2;
    private const int DaclSecurityInformation = 4;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenWindowStationW(string name, bool inherit, uint desiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseWindowStation(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenDesktopW(string name, uint flags, bool inherit, uint desiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetUserObjectSecurity(IntPtr handle, ref int securityInformation,
        IntPtr securityDescriptor, uint length, out uint lengthNeeded);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetUserObjectSecurity(IntPtr handle, ref int securityInformation,
        IntPtr securityDescriptor);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool InitializeSecurityDescriptor(IntPtr securityDescriptor, uint revision);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorDacl(IntPtr securityDescriptor, out bool daclPresent,
        out IntPtr dacl, out bool daclDefaulted);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetSecurityDescriptorDacl(IntPtr securityDescriptor, bool daclPresent,
        IntPtr dacl, bool daclDefaulted);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool InitializeAcl(IntPtr acl, uint length, int revision);

    [StructLayout(LayoutKind.Sequential)]
    private struct AclSizeInformation
    {
        public uint AceCount;
        public uint AclBytesInUse;
        public uint AclBytesFree;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAclInformation(IntPtr acl, ref AclSizeInformation info, uint infoLength, int infoClass);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAce(IntPtr acl, uint aceIndex, out IntPtr ace);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AddAce(IntPtr acl, int aclRevision, uint startingAceIndex, IntPtr aceList, uint aceListLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AddAccessAllowedAce(IntPtr acl, int aclRevision, uint accessMask, IntPtr sid);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSidToSidW(string stringSid, out IntPtr sid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    // Adds an Everyone ACE to WinSta0's and its Default desktop's DACL, same
    // as every interactive session already implicitly grants its own logon
    // access to. Idempotent in effect (a duplicate ACE just means another
    // redundant allow), called once at startup, not per-spawn: this is what
    // lets a *session-0* CreateProcessAsUserW child reach a real window
    // station/desktop pair instead of failing to initialize.
    public static void GrantSessionAccess(ILogger logger)
    {
        if (!ConvertStringSidToSidW("S-1-1-0", out var everyoneSid)) // Everyone
        {
            logger.LogWarning("Could not resolve the Everyone SID ({Error}); spawned processes may fail " +
                "to start if this gateway is ever run as a session-0 Windows Service.", Marshal.GetLastWin32Error());
            return;
        }
        try
        {
            var winsta = OpenWindowStationW("WinSta0", false, 0x000F0000 /* READ_CONTROL */ | 0x00040000 /* WRITE_DAC */);
            if (winsta != IntPtr.Zero)
            {
                try { GrantAccess(winsta, everyoneSid, WinstaAllAccess, logger, "WinSta0"); }
                finally { CloseWindowStation(winsta); }
            }
            else
            {
                logger.LogWarning("Could not open WinSta0 ({Error}).", Marshal.GetLastWin32Error());
            }

            var desktop = OpenDesktopW("Default", 0, false, 0x000F0000 | 0x00040000);
            if (desktop != IntPtr.Zero)
            {
                try { GrantAccess(desktop, everyoneSid, DesktopAllAccess, logger, "WinSta0\\Default"); }
                finally { CloseDesktop(desktop); }
            }
            else
            {
                logger.LogWarning("Could not open the Default desktop ({Error}).", Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            LocalFree(everyoneSid);
        }
    }

    private static void GrantAccess(IntPtr handle, IntPtr sid, uint accessMask, ILogger logger, string what)
    {
        var info = 0;
        GetUserObjectSecurity(handle, ref info, IntPtr.Zero, 0, out var needed);
        var sd = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!GetUserObjectSecurity(handle, ref info, sd, needed, out needed))
            {
                logger.LogWarning("Could not read the security descriptor for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                return;
            }
            if (!GetSecurityDescriptorDacl(sd, out _, out var oldAcl, out _))
            {
                logger.LogWarning("Could not read the DACL for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                return;
            }

            var aceCount = 0u;
            var oldBytesInUse = 0u;
            if (oldAcl != IntPtr.Zero)
            {
                var aclInfo = new AclSizeInformation();
                GetAclInformation(oldAcl, ref aclInfo, (uint)Marshal.SizeOf<AclSizeInformation>(), 2 /* AclSizeInformation */);
                aceCount = aclInfo.AceCount;
                oldBytesInUse = aclInfo.AclBytesInUse;
            }

            // ACCESS_ALLOWED_ACE is a 4-byte ACE_HEADER + 4-byte Mask + the
            // SID itself (which already starts with its own 4-byte header);
            // -4 because ACCESS_ALLOWED_ACE's declared SidStart overlaps the
            // SID's own first DWORD.
            var sidLength = GetLengthSid(sid);
            var newAceSize = 8 + sidLength;
            var newAclSize = oldBytesInUse + newAceSize + 8; // headroom for alignment
            var newAcl = Marshal.AllocHGlobal((int)newAclSize);
            var newSd = Marshal.AllocHGlobal((int)SecurityDescriptorMinLength);
            try
            {
                if (!InitializeAcl(newAcl, newAclSize, AclRevision))
                {
                    logger.LogWarning("Could not initialize a new ACL for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                    return;
                }
                for (var i = 0u; i < aceCount; i++)
                {
                    if (!GetAce(oldAcl, i, out var ace))
                        continue;
                    var aceSize = (uint)Marshal.ReadInt16(ace, 2); // ACE_HEADER.AceSize
                    AddAce(newAcl, AclRevision, 0xFFFFFFFF, ace, aceSize);
                }
                if (!AddAccessAllowedAce(newAcl, AclRevision, accessMask, sid))
                {
                    logger.LogWarning("Could not add the Everyone ACE for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                    return;
                }
                if (!InitializeSecurityDescriptor(newSd, 1 /* SECURITY_DESCRIPTOR_REVISION */))
                {
                    logger.LogWarning("Could not initialize a security descriptor for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                    return;
                }
                if (!SetSecurityDescriptorDacl(newSd, true, newAcl, false))
                {
                    logger.LogWarning("Could not attach the new DACL for {What} ({Error}).", what, Marshal.GetLastWin32Error());
                    return;
                }
                var setInfo = DaclSecurityInformation;
                if (!SetUserObjectSecurity(handle, ref setInfo, newSd))
                    logger.LogWarning("Could not apply the new DACL to {What} ({Error}).", what, Marshal.GetLastWin32Error());
            }
            finally
            {
                Marshal.FreeHGlobal(newAcl);
                Marshal.FreeHGlobal(newSd);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(sd);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint GetLengthSid(IntPtr sid);

    private const int SecurityDescriptorMinLength = 20; // SECURITY_DESCRIPTOR_MIN_LENGTH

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
        public required IntPtr Token { private get; init; }
        public required IntPtr ProfileHandle { private get; init; }
        public required IntPtr EnvironmentBlock { private get; init; }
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
            // Unload the profile and destroy the environment block before
            // closing the token they were both opened against; PsExec-style
            // tools do this in the same order (profile/env first, token
            // last) since UnloadUserProfile needs the token to still be
            // valid.
            if (ProfileHandle != IntPtr.Zero)
                UnloadUserProfile(Token, ProfileHandle);
            if (EnvironmentBlock != IntPtr.Zero)
                DestroyEnvironmentBlock(EnvironmentBlock);
            CloseHandle(Token);
            Stdout.Dispose();
            Stderr.Dispose();
            Stdin.Dispose();
        }
    }

    public static Result Start(string[] argv, string workingDirectory, string user, string? domain, string password)
    {
        if (!LogonUserW(user, domain, password, Logon32LogonInteractive, Logon32ProviderDefault, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var profileInfo = new ProfileInfo { Size = Marshal.SizeOf<ProfileInfo>(), UserName = user };
        var environmentBlock = IntPtr.Zero;
        try
        {
            // Ignored on failure: a profile that is already loaded (another
            // concurrent spawn for the same user) returns false with
            // ERROR_ALREADY_LOADED-ish semantics in practice without
            // actually preventing the child from running; a genuine failure
            // here just means %USERPROFILE%/HKCU are not fully set up for
            // the child, not that it cannot start at all.
            LoadUserProfileW(token, ref profileInfo);

            // CreateProcessAsUserW, unlike CreateProcessWithLogonW, inherits
            // the *caller's* environment if lpEnvironment is NULL rather than
            // building one for the target user -- build it explicitly.
            if (!CreateEnvironmentBlock(out environmentBlock, token, false))
                environmentBlock = IntPtr.Zero;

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
                // Not "" (the caller's own current window station/desktop):
                // a session-0 caller's own desktop is not a usable target for
                // a console-subsystem child. "winsta0\\default" is the
                // station/desktop GrantSessionAccess() (called once at
                // startup) has already granted Everyone access to.
                Desktop = "winsta0\\default",
                Flags = StartfUseStdHandles,
                StdInput = stdinRead.DangerousGetHandle(),
                StdOutput = stdoutWrite.DangerousGetHandle(),
                StdError = stderrWrite.DangerousGetHandle(),
            };

            var commandLine = QuoteCommandLine(argv);
            var ok = CreateProcessAsUserW(token, null, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                CreateNoWindow | CreateUnicodeEnvironment, environmentBlock, workingDirectory, ref startupInfo,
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
            var result = new Result
            {
                Pid = processInfo.ProcessId,
                ProcessHandle = processInfo.Process,
                Token = token,
                ProfileHandle = profileInfo.Profile,
                EnvironmentBlock = environmentBlock,
                Stdout = new FileStream(stdoutRead, FileAccess.Read, 4096, isAsync: true),
                Stderr = new FileStream(stderrRead, FileAccess.Read, 4096, isAsync: true),
                Stdin = new FileStream(stdinWrite, FileAccess.Write, 4096, isAsync: false),
            };
            token = IntPtr.Zero; // ownership moved into result, see catch below
            environmentBlock = IntPtr.Zero;
            profileInfo.Profile = IntPtr.Zero;
            return result;
        }
        catch
        {
            if (profileInfo.Profile != IntPtr.Zero)
                UnloadUserProfile(token, profileInfo.Profile);
            if (environmentBlock != IntPtr.Zero)
                DestroyEnvironmentBlock(environmentBlock);
            if (token != IntPtr.Zero)
                CloseHandle(token);
            throw;
        }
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

