// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

// Windows 10 lacks IUserConsentVerifierInterop. Ask the OS platform
// authenticator directly, never a browser, remote client or external key.
// The credential ID is a selector, not proof of identity. Only a fresh,
// locally verified Windows API result can authorize the desktop worker.
internal static unsafe class Windows10Hello
{
    private const string RpId = "cockpit.windows.localhost";
    private const string Cache = @"HKEY_CURRENT_USER\Software\CockpitForWindows";
    private const string IdName = "WindowsHelloCredential";
    private const uint Platform = 1, Required = 1, None = 1;
    private const int MaxId = 1024;

    public static bool Verify(nint owner)
    {
        if (WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(out var available) != 0 || !available)
            return false;
        var id = Registry.GetValue(Cache, IdName, null) as byte[];
        bool create = id is not { Length: > 0 and <= MaxId };
        var challenge = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var json = JsonSerializer.SerializeToUtf8Bytes(new {
            type = create ? "webauthn.create" : "webauthn.get", challenge, origin = "https://" + RpId
        });
        fixed (byte* bytes = json)
        fixed (char* hash = "SHA-256", kind = "public-key", rp = RpId)
        {
            var client = new Data { Version = 1, Length = (uint)json.Length, Bytes = bytes, Text = hash };
            if (!create)
            {
                fixed (byte* selector = id)
                {
                    var credential = new Data { Version = 1, Length = (uint)id!.Length, Bytes = selector, Text = kind };
                    var options = new GetOptions { Version = 1, Timeout = 90000, Attachment = Platform,
                        Verification = Required, Credentials = new ListHeader { Count = 1, Entries = &credential } };
                    var result = WebAuthNAuthenticatorGetAssertion(owner, rp, &client, &options, out var assertion);
                    try
                    {
                        return result == 0 && assertion != null && Verified(assertion->Bytes, assertion->Length);
                    }
                    finally { if (assertion != null) WebAuthNFreeAssertion(assertion); }
                }
            }

            fixed (char* name = "Cockpit for Windows", account = Environment.UserName)
            fixed (byte* userId = RandomNumberGenerator.GetBytes(32))
            {
                var relyingParty = new Party { Version = 1, Id = rp, Name = name };
                var user = new User { Version = 1, Length = 32, Id = userId, Name = account, Display = account };
                // Some Windows 10 platform authenticators only support RS256.
                Algorithm* choices = stackalloc Algorithm[2];
                choices[0] = new Algorithm { Version = 1, Type = kind, Id = -257 };
                choices[1] = new Algorithm { Version = 1, Type = kind, Id = -7 };
                var algorithms = new ListHeader { Count = 2, Entries = choices };
                var options = new MakeOptions { Version = 1, Timeout = 90000, Attachment = Platform,
                    Verification = Required, Attestation = None };
                var result = WebAuthNAuthenticatorMakeCredential(owner, &relyingParty, &user, &algorithms,
                    &client, &options, out var attestation);
                try
                {
                    if (result != 0 || attestation == null || !Verified(attestation->Bytes, attestation->Length)
                        || attestation->Id == null || attestation->IdLength is 0 or > MaxId)
                        return false;
                    Registry.SetValue(Cache, IdName, new ReadOnlySpan<byte>(attestation->Id, (int)attestation->IdLength).ToArray());
                    return true;
                }
                finally { if (attestation != null) WebAuthNFreeCredentialAttestation(attestation); }
            }
        }
    }

    // authenticatorData starts with SHA256(rpId), flags and a four-byte counter.
    private static bool Verified(byte* data, uint size) => data != null && size >= 37 &&
        HasUserVerification(new ReadOnlySpan<byte>(data, 37));

    internal static bool HasUserVerification(ReadOnlySpan<byte> data) =>
        data.Length >= 37 && (data[32] & 0x05) == 0x05 &&
        data[..32].SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)));

    // webauthn.h v1 layouts. Output structures only include the fields read here.
    [StructLayout(LayoutKind.Sequential)]
    private struct Party { public uint Version; public char *Id, Name, Icon; }
    [StructLayout(LayoutKind.Sequential)]
    private struct User { public uint Version, Length; public byte* Id; public char *Name, Icon, Display; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Data { public uint Version, Length; public byte* Bytes; public char* Text; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Algorithm { public uint Version; public char* Type; public int Id; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ListHeader { public uint Count; public void* Entries; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MakeOptions
    {
        public uint Version, Timeout;
        public ListHeader Credentials, Extensions;
        public uint Attachment, Resident, Verification, Attestation, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct GetOptions
    {
        public uint Version, Timeout;
        public ListHeader Credentials, Extensions;
        public uint Attachment, Verification, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Attestation
    {
        public uint Version;
        public char* Format;
        public uint Length;
        public byte* Bytes;
        public uint EncodedLength;
        public byte* Encoded;
        public uint DecodeType;
        public void* Decoded;
        public uint ObjectLength;
        public byte* Object;
        public uint IdLength;
        public byte* Id;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Assertion { public uint Version, Length; public byte* Bytes; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(out bool available);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNAuthenticatorMakeCredential(nint owner, Party* party, User* user,
        ListHeader* algorithms, Data* client, MakeOptions* options, out Attestation* result);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNAuthenticatorGetAssertion(nint owner, char* rp, Data* client,
        GetOptions* options, out Assertion* result);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern void WebAuthNFreeCredentialAttestation(Attestation* value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern void WebAuthNFreeAssertion(Assertion* value);
}
