// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.WebSockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

internal sealed class LocalHello(string key, string? workerSid = null)
{
    private const string Protocol = "cockpit1";
    private const byte SignIn = 1;
    private const byte OpenSocket = 2;
    private const int S4uHandshakeTimeoutMs = 3000;
    private const int HelloConnectTimeoutMs = 750;
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(30);
    private readonly byte[] _key = Convert.FromHexString(key);
    private readonly string _pipeName = "CockpitHello-" +
        Convert.ToHexString(SHA256.HashData(Convert.FromHexString(key)));

    public static bool IsKey(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    public bool MatchesKey(string value) => IsKey(value) &&
        CryptographicOperations.FixedTimeEquals(_key, Convert.FromHexString(value));

    // Use the actual TCP peer, never forwarded headers. Service LAN listeners
    // are bound individually to configured private IPv4 interfaces.
    public static bool IsLocalPage(HttpContext context)
    {
        if (!context.Request.IsHttps || context.Connection.LocalPort != 9090 ||
            context.Connection.LocalIpAddress is not { } local ||
            context.Connection.RemoteIpAddress is not { } remote)
            return false;
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (!local.Equals(remote)) return false;
        var host = context.Request.Host.Value;
        if (IPAddress.IsLoopback(local) && string.Equals(host, "localhost:9090", StringComparison.OrdinalIgnoreCase))
            return true;
        return host == new HostString(local.ToString(), 9090).Value;
    }

    public static bool IsLocal(HttpContext context) => IsLocalPage(context) &&
        context.Request.Headers.Origin.ToString().Equals("https://" + context.Request.Host.Value,
            StringComparison.OrdinalIgnoreCase);

    public async Task RunAsync(TimeSpan sessionTtl, Action? openBrowser,
        Func<WebSocket, Session, CancellationToken, Action?, Task> handle)
    {
        using var lifetime = workerSid is null
            ? new CancellationTokenSource(TimeSpan.FromMinutes(2)) : new CancellationTokenSource();
        using var capacity = new SemaphoreSlim(7);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing desktop user.");
        if (workerSid is not null && user.Value != workerSid)
            throw new InvalidOperationException("The worker is running under the wrong Windows account.");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize |
            PipeAccessRights.ReadPermissions, AccessControlType.Allow));
        var session = new Session
        {
            User = identity.Name,
            Domain = null,
            Password = null,
            IsProcessIdentity = true,
            Expiry = DateTimeOffset.UtcNow + sessionTtl,
        };
        var accepted = 0;
        var active = new List<Task>();
        var ready = false;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await capacity.WaitAsync(lifetime.Token);
                var pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, 8,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                try
                {
                    if (!ready)
                    {
                        ready = true;
                        openBrowser?.Invoke();
                    }
                    await pipe.WaitForConnectionAsync(lifetime.Token);
                }
                catch
                {
                    await pipe.DisposeAsync();
                    throw;
                }
                active.RemoveAll(task => task.IsCompletedSuccessfully);
                active.Add(ServeAsync(pipe));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(active);
        }

        async Task ServeAsync(NamedPipeServerStream pipe)
        {
            await using (pipe)
            {
                try
                {
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    handshake.CancelAfter(workerSid is null ? 2000 : S4uHandshakeTimeoutMs);
                    var token = handshake.Token;
                    var challenge = RandomNumberGenerator.GetBytes(32);
                    await pipe.WriteAsync(challenge, token);
                    var message = new byte[33];
                    await pipe.ReadExactlyAsync(message, token);
                    var action = message[0];
                    if (!CryptographicOperations.FixedTimeEquals(message.AsSpan(1), Proof(challenge, action)))
                        return;
                    if (action == SignIn && workerSid is null && Interlocked.CompareExchange(ref accepted, 1, 0) == 0)
                    {
                        lifetime.CancelAfter(sessionTtl);
                        await pipe.WriteAsync(Proof(challenge, action, response: true), token);
                    }
                    else if (action == OpenSocket && (workerSid is not null || Volatile.Read(ref accepted) == 1))
                    {
                        await pipe.WriteAsync(Proof(challenge, action, response: true), token);
                        using var socket = WebSocket.CreateFromStream(pipe, true, Protocol, KeepAlive);
                        var signedOut = false;
                        try
                        {
                            await handle(socket, session, lifetime.Token, workerSid is null ? () => signedOut = true : null);
                        }
                        finally
                        {
                            if (signedOut)
                            {
                                // Let the gateway invalidate its cookie before Shell reloads.
                                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "logout", timeout.Token); }
                                finally { lifetime.Cancel(); }
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or WebSocketException) { }
                finally { capacity.Release(); }
            }
        }
    }

    public async Task<string?> RedeemAsync(CancellationToken token)
    {
        await using var pipe = await ConnectAsync(SignIn, token);
        return pipe?.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value;
    }

    public async Task ForwardAsync(HttpContext context, CancellationToken revoked = default, ILogger? logger = null,
        Action? logout = null)
    {
        await using var pipe = await ConnectAsync(OpenSocket, context.RequestAborted, logger);
        if (pipe is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using var inner = WebSocket.CreateFromStream(pipe, false, Protocol, KeepAlive);
        using var outer = await context.WebSockets.AcceptWebSocketAsync(Protocol);
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, revoked);
        var upstream = CopyAsync(outer, inner, relay.Token);
        var downstream = CopyAsync(inner, outer, relay.Token, logout);
        await Task.WhenAny(upstream, downstream);
        await relay.CancelAsync();
        await Task.WhenAll(upstream, downstream);
    }

    private async Task<NamedPipeClientStream?> ConnectAsync(byte action, CancellationToken token, ILogger? logger = null)
    {
        var started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeoutMs = workerSid is null ? HelloConnectTimeoutMs : S4uHandshakeTimeoutMs;
        timeout.CancelAfter(timeoutMs);
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        var stage = "connect";
        string? failure = null;
        int? hresult = null;
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            stage = "check owner";
            if (workerSid is not null && pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value != workerSid)
            {
                failure = "worker owner mismatch";
                return null;
            }
            var challenge = new byte[32];
            stage = "read challenge";
            await pipe.ReadExactlyAsync(challenge, timeout.Token);
            var message = new byte[33];
            message[0] = action;
            Proof(challenge, action).CopyTo(message, 1);
            stage = "write proof";
            await pipe.WriteAsync(message, timeout.Token);
            var response = new byte[32];
            stage = "read response";
            await pipe.ReadExactlyAsync(response, timeout.Token);
            stage = "verify response";
            if (CryptographicOperations.FixedTimeEquals(response, Proof(challenge, action, response: true)))
                return pipe;
            failure = "invalid worker proof";
        }
        catch (OperationCanceledException)
        {
            failure = token.IsCancellationRequested ? "request canceled" : "handshake timeout";
        }
        catch (UnauthorizedAccessException e)
        {
            failure = "access denied";
            hresult = e.HResult;
        }
        catch (EndOfStreamException e)
        {
            failure = "pipe closed before handshake completed";
            hresult = e.HResult;
        }
        catch (IOException e)
        {
            failure = "pipe I/O error";
            hresult = e.HResult;
        }
        finally
        {
            if (failure is not null)
            {
                await pipe.DisposeAsync();
                logger?.LogWarning("Cockpit app password WebSocket rejected during the S4U handshake. " +
                    "Stage: {Stage}. Reason: {Reason}. Elapsed: {ElapsedMs} ms. Timeout: {TimeoutMs} ms. HRESULT: {HResult}.",
                    stage, failure, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, timeoutMs, hresult);
            }
        }
        return null;
    }

    private byte[] Proof(byte[] challenge, byte action, bool response = false)
    {
        var message = new byte[34];
        challenge.CopyTo(message, 0);
        message[32] = action;
        message[33] = response ? (byte)1 : (byte)0;
        return HMACSHA256.HashData(_key, message);
    }

    private static async Task CopyAsync(WebSocket source, WebSocket target, CancellationToken token, Action? logout = null)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await source.ReceiveAsync(buffer.AsMemory(), token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (source.CloseStatus == WebSocketCloseStatus.NormalClosure && source.CloseStatusDescription == "logout")
                        logout?.Invoke();
                    await target.CloseOutputAsync(source.CloseStatus ?? WebSocketCloseStatus.NormalClosure, null, token);
                    return;
                }
                await target.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, token);
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException) { }
    }
}
