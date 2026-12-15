// SPDX-License-Identifier: LGPL-2.1-or-later
// P0 cockpit-ws replacement spike: loopback, Windows identity and one stdio bridge.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;

const int MaxFrame = 1024 * 1024;
const int Port = 9090;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The Windows gateway requires Windows.");

var python = Environment.GetEnvironmentVariable("COCKPIT_WINDOWS_PYTHON");
var bridge = Environment.GetEnvironmentVariable("COCKPIT_WINDOWS_BRIDGE");
if (string.IsNullOrWhiteSpace(python) || !Path.IsPathFullyQualified(python) || !File.Exists(python) ||
    string.IsNullOrWhiteSpace(bridge) || !Path.IsPathFullyQualified(bridge) || !File.Exists(bridge))
    throw new InvalidOperationException("Set COCKPIT_WINDOWS_PYTHON and COCKPIT_WINDOWS_BRIDGE to existing absolute paths.");

using var processIdentity = WindowsIdentity.GetCurrent();
var processSid = processIdentity.User?.Value ?? throw new InvalidOperationException("Missing process SID.");

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(Port));
builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

app.MapGet("/health", (HttpContext context) =>
    SameProcessUser(context, processSid) ? Results.Ok(new { status = "ok" }) : Results.Forbid());

app.MapGet("/probe", (HttpContext context) =>
{
    if (!SameProcessUser(context, processSid))
        return Results.Forbid();
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'none'; script-src 'unsafe-inline'; connect-src ws://localhost:9090 ws://127.0.0.1:9090";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    return Results.Content(ProbeHtml(), "text/html; charset=utf-8");
});

app.MapGet("/cockpit/socket", async context =>
{
    if (!SameProcessUser(context, processSid))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (!context.WebSockets.IsWebSocketRequest || !ValidOrigin(context))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var start = new ProcessStartInfo(python)
    {
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
    };
    start.ArgumentList.Add(bridge);
    using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not launch bridge.");
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    var upstream = BridgeToSocket(child.StandardOutput.BaseStream, socket, cancel.Token);
    var downstream = SocketToBridge(socket, child.StandardInput.BaseStream, cancel.Token);
    try
    {
        await Task.WhenAny(upstream, downstream);
        cancel.Cancel();
        await Task.WhenAll(upstream, downstream);
    }
    catch (OperationCanceledException)
    {
        // A disconnect cancels both directions.
    }
    catch (Exception error) when (error is IOException or WebSocketException or InvalidDataException)
    {
        app.Logger.LogWarning("Bridge connection ended: {Error}", error.GetType().Name);
    }
    finally
    {
        if (!child.HasExited)
            child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync();
    }
});

await app.RunAsync();

static bool SameProcessUser(HttpContext context, string processSid) =>
    context.User.Identity is WindowsIdentity identity &&
    identity.IsAuthenticated && identity.User?.Value == processSid;

static bool ValidOrigin(HttpContext context)
{
    var raw = context.Request.Headers.Origin.ToString();
    return Uri.TryCreate(raw, UriKind.Absolute, out var origin) &&
        origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback &&
        string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
}

static async Task BridgeToSocket(Stream source, WebSocket socket, CancellationToken token)
{
    while (socket.State == WebSocketState.Open)
    {
        var length = await ReadLength(source, token);
        if (length is null)
            return;
        var body = new byte[length.Value];
        await source.ReadExactlyAsync(body, token);
        await socket.SendAsync(body, WebSocketMessageType.Binary, true, token);
    }
}

static async Task<int?> ReadLength(Stream source, CancellationToken token)
{
    var value = 0;
    var digits = 0;
    var first = true;
    var one = new byte[1];
    while (true)
    {
        if (await source.ReadAsync(one, token) == 0)
        {
            if (digits == 0)
                return null;
            throw new InvalidDataException("Truncated length.");
        }
        var b = one[0];
        if (b == '\n')
        {
            if (digits == 0 || value < 2 || value > MaxFrame)
                throw new InvalidDataException("Invalid length.");
            return value;
        }
        if (b < '0' || b > '9' || (first && b == '0') || ++digits > 7)
            throw new InvalidDataException("Invalid length.");
        value = checked(value * 10 + b - '0');
        first = false;
    }
}

static async Task SocketToBridge(WebSocket socket, Stream destination, CancellationToken token)
{
    var buffer = new byte[16 * 1024];
    while (socket.State == WebSocketState.Open)
    {
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
            if (message.Length + result.Count > MaxFrame)
                throw new InvalidDataException("WebSocket message too large.");
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        var body = message.ToArray();
        if (Array.IndexOf(body, (byte)'\n') < 0)
            throw new InvalidDataException("Missing channel separator.");
        var prefix = System.Text.Encoding.ASCII.GetBytes(body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        await destination.WriteAsync(prefix, token);
        await destination.WriteAsync(body, token);
        await destination.FlushAsync(token);
    }
}

static string ProbeHtml() => """
<!doctype html>
<html lang="en">
<meta charset="utf-8">
<title>Windows gateway probe</title>
<h1>Windows gateway probe</h1>
<p id="status">Connecting to the authenticated WebSocket…</p>
<pre id="host"></pre>
<script>
const status = document.getElementById("status");
const host = document.getElementById("host");
const socket = new WebSocket(`ws://${location.host}/cockpit/socket`);
socket.binaryType = "arraybuffer";
const encoder = new TextEncoder();
const decoder = new TextDecoder();
socket.onopen = () => {
    socket.send(encoder.encode('\n{"command":"init","version":1}'));
    socket.send(encoder.encode('\n{"command":"open","channel":"host1","payload":"windows-host-info1"}'));
};
socket.onmessage = event => {
    const message = decoder.decode(event.data);
    if (message.startsWith("host1\n")) {
        const info = JSON.parse(message.slice(6));
        host.textContent = JSON.stringify(info, null, 2);
        status.textContent = "Authenticated Cockpit handshake and host information received.";
        socket.close();
    }
};
socket.onerror = () => { status.textContent = "WebSocket failed."; };
socket.onclose = () => {
    if (!host.textContent) status.textContent = "WebSocket closed before host information arrived.";
};
</script>
</html>
""";
