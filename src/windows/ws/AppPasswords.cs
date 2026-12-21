// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

internal sealed class AppPasswords(string root)
{
    public const string Prefix = "cockpit-app-";
    private readonly ConcurrentDictionary<string, Account> _accounts = new(StringComparer.OrdinalIgnoreCase);

    public static string Root => Path.Combine(AppContext.BaseDirectory, "AppPasswords");

    public static bool IsClient(HttpRequest request) =>
        !request.Headers.Keys.Any(name => name.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase));

    public static bool IsAccountSid(string sid) =>
        sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && sid.Length < 110 &&
        sid.AsSpan(2).IndexOfAnyExcept("0123456789-") < 0;

    public static LocalHello WorkerFor(string sid)
    {
        if (!IsAccountSid(sid))
            throw new ArgumentException("Invalid Windows account SID.", nameof(sid));
        var key = File.ReadAllText(Path.Combine(Root, sid, "pipe.key")).Trim();
        if (!LocalHello.IsKey(key))
            throw new InvalidDataException("Invalid app password worker configuration.");
        return new LocalHello(key, sid);
    }

    public Grant? Authenticate(string user, string password, out string reason)
    {
        if (!password.StartsWith(Prefix, StringComparison.Ordinal) ||
            !LocalHello.IsKey(password[Prefix.Length..]))
        {
            reason = "invalid app password format";
            return null;
        }
        reason = "no matching configured Windows account";
        if (!Directory.Exists(root))
            return null;
        var digest = Digest(password);
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var account = Find(Path.GetFileName(folder));
            if (account is null || !account.MatchesUser(user))
                continue;
            if (account.Authenticate(digest, out var configured) is { } grant)
                return grant;
            reason = configured ? "app password did not match" : "app password not set";
        }
        return null;
    }

    public IResult Manage(HttpContext context, Session? session, bool statusOnly = false)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!LocalHello.IsLocal(context) || session is null || session.AppPassword is not null)
            return Results.Unauthorized();
        var account = Find(session.WindowsSid);
        if (account is null)
        {
            if (statusOnly && session.Hello is not null && session.WindowsSid is { } sid &&
                IsAccountSid(sid) && File.Exists(Path.Combine(AppContext.BaseDirectory, "configure-app-password.ps1")))
            {
                try
                {
                    var user = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
                    return Results.Json(new { user, enabled = false, setupRequired = true });
                }
                catch (IdentityNotMappedException) { }
            }
            return Results.NotFound();
        }

        if (statusOnly)
            return Results.Json(new { user = account.User, enabled = account.Enabled });
        if (HttpMethods.IsPost(context.Request.Method))
            return Results.Json(new { user = account.User, password = account.Rotate() });
        if (HttpMethods.IsDelete(context.Request.Method))
        {
            account.Revoke();
            return Results.NoContent();
        }
        return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
    }

    private Account? Find(string? sid)
    {
        if (sid is null || !IsAccountSid(sid))
            return null;
        var account = Path.Combine(root, sid);
        if (!File.Exists(Path.Combine(account, "account.txt")) ||
            !File.Exists(Path.Combine(account, "pipe.key")))
        {
            _accounts.TryRemove(sid, out _);
            return null;
        }
        try
        {
            return _accounts.GetOrAdd(sid, key => new Account(
                File.ReadAllText(Path.Combine(account, "account.txt")).Trim(),
                WorkerFor(key), Path.Combine(account, "Credential", "verifier")));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    internal sealed record Grant(string User, LocalHello Worker, CancellationToken Revoked);

    private sealed class Account(string user, LocalHello worker, string verifierPath)
    {
        private readonly object _gate = new();
        private byte[]? _verifier = File.Exists(verifierPath) ? File.ReadAllBytes(verifierPath) : null;
        private CancellationTokenSource _sessions = new();
        public string User => user;
        public bool Enabled { get { lock (_gate) return _verifier is not null; } }

        public bool MatchesUser(string suppliedUser)
        {
            var shortName = user[(user.LastIndexOf('\\') + 1)..];
            return suppliedUser.Equals(user, StringComparison.OrdinalIgnoreCase) ||
                suppliedUser.Equals(shortName, StringComparison.OrdinalIgnoreCase) ||
                suppliedUser.Equals(".\\" + shortName, StringComparison.OrdinalIgnoreCase);
        }

        public Grant? Authenticate(byte[] digest, out bool configured)
        {
            lock (_gate)
            {
                configured = _verifier is not null;
                return _verifier is { } verifier && CryptographicOperations.FixedTimeEquals(verifier, digest)
                    ? new Grant(user, worker, _sessions.Token) : null;
            }
        }

        public string Rotate()
        {
            var password = Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var digest = Digest(password);
            lock (_gate)
            {
                var temporary = verifierPath + ".tmp";
                File.WriteAllBytes(temporary, digest);
                File.Move(temporary, verifierPath, overwrite: true);
                Update(digest);
            }
            return password;
        }

        public void Revoke()
        {
            lock (_gate)
            {
                File.Delete(verifierPath);
                Update(null);
            }
        }

        private void Update(byte[]? digest)
        {
            _verifier = digest;
            _ = _sessions.CancelAsync();
            _sessions = new CancellationTokenSource();
        }
    }
}
