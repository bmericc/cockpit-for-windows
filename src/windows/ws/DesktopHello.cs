// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Net;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

internal sealed class DesktopHello
{
    private static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(2);
    private readonly string _ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string _host = $"cockpit-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}.localhost";
    private readonly DateTimeOffset _expiry = DateTimeOffset.UtcNow + TicketLifetime;
    private readonly CancellationTokenSource _lifetime = new();
    private int _redeemed;

    // Cookies are scoped by host, not port. Use a new loopback hostname for each session.
    private string Authority(int port) => $"{_host}:{port}";

    public bool IsLocalRequest(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
        string.Equals(context.Request.Host.Value, Authority(context.Connection.LocalPort), StringComparison.OrdinalIgnoreCase);

    public async Task RunAsync(WebApplication app)
    {
        using (_lifetime)
        await using (app)
        {
            await app.StartAsync();
            var boundAddress = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var port = new Uri(boundAddress).Port;
            var remaining = _expiry - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                await app.StopAsync();
                return;
            }
            _lifetime.CancelAfter(remaining);
            using var shutdown = _lifetime.Token.Register(app.Lifetime.StopApplication);
            WindowsLoginDialog.OpenBrowser($"http://{Authority(port)}/#{_ticket}");
            await app.WaitForShutdownAsync();
        }
    }

    public IResult Redeem(HttpContext context, SessionStore sessions, TimeSpan sessionTtl)
    {
        var origin = $"http://{Authority(context.Connection.LocalPort)}";
        var candidate = context.Request.Headers["X-Cockpit-Hello"].ToString();
        if (!IsLocalRequest(context) || context.Request.Headers.Origin.ToString() != origin ||
            candidate.Length != _ticket.Length || DateTimeOffset.UtcNow >= _expiry ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(_ticket)) ||
            Interlocked.Exchange(ref _redeemed, 1) != 0)
            return Results.Unauthorized();

        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is null)
            return Results.Unauthorized();
        SessionStore.SetCookie(context, sessions.CreateForProcessIdentity(identity.Name));
        _lifetime.CancelAfter(sessionTtl);
        return Results.NoContent();
    }
}
