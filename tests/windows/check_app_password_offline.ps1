# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
#Requires -RunAsAdministrator
# Run against the installed MSI on an isolated Windows host.
# This test creates and removes a local account, S4U task and service.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$base = 'https://localhost:9090'
$tag = ([guid]::NewGuid().ToString('N')).Substring(0,10)
$name = "cpTest$tag"
$serviceName = "CockpitOfflineTest$tag"
$install = Join-Path $env:ProgramFiles 'Cockpit'
$configure = Join-Path $install 'configure-app-password.ps1'
$tester = $null
$batchGranted = $false
$testService = $null
$dir = Join-Path $install "OfflineTest-$tag"
$http = $null
$socket = $null
$lf = [string][char]10
function Assert-True($Condition,[string]$Message) { if (!$Condition) { throw $Message } }
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

public static class OfflineTestBatchRight
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length, MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr name, ref ObjectAttributes attributes, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")]
    private static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, UnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")]
    private static extern uint LsaRemoveAccountRights(IntPtr policy, byte[] sid, [MarshalAs(UnmanagedType.U1)] bool all, UnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")]
    private static extern uint LsaNtStatusToWinError(uint status);
    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr handle);

    public static void Apply(string value, bool add)
    {
        var sid = new SecurityIdentifier(value);
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var attributes = new ObjectAttributes { Length = (uint)Marshal.SizeOf(typeof(ObjectAttributes)) };
        const uint access = 0x10 | 0x800; // POLICY_CREATE_ACCOUNT | POLICY_LOOKUP_NAMES
        var result = LsaOpenPolicy(IntPtr.Zero, ref attributes, access, out var policy);
        if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        const string name = "SeBatchLogonRight";
        var pointer = Marshal.StringToHGlobalUni(name);
        try
        {
            var right = new UnicodeString { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)((name.Length + 1) * 2), Buffer = pointer };
            result = add ? LsaAddAccountRights(policy, bytes, new[] { right }, 1) :
                LsaRemoveAccountRights(policy, bytes, false, new[] { right }, 1);
            if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
            LsaClose(policy);
        }
    }
}
'@
function Login([string]$User,[string]$Password,$Jar,[hashtable]$Extra = @{}) {
 $header = @{Authorization='Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$($User):$Password"))}
 foreach($entry in $Extra.GetEnumerator()) { $header[$entry.Key]=$entry.Value }
 Invoke-WebRequest "$base/cockpit/login" -SkipCertificateCheck -SkipHttpErrorCheck -Headers $header -WebSession $Jar
}
function Send-Frame([string]$text,[Threading.CancellationToken]$token) {
 $bytes = [ArraySegment[byte]]::new([Text.Encoding]::UTF8.GetBytes($text))
 $socket.SendAsync($bytes,[Net.WebSockets.WebSocketMessageType]::Text,$true,$token).GetAwaiter().GetResult() | Out-Null
}
function Read-Frame([Threading.CancellationToken]$token) {
 $buffer = [byte[]]::new(8192)
 $content = [IO.MemoryStream]::new()
 try {
  do {
   $message = $socket.ReceiveAsync([ArraySegment[byte]]::new($buffer),$token).GetAwaiter().GetResult()
   if ($message.MessageType -eq 'Close') { throw 'MCP-style Cockpit WebSocket closed' }
   $content.Write($buffer,0,$message.Count)
  } until ($message.EndOfMessage)
  [Text.Encoding]::UTF8.GetString($content.ToArray())
 } finally { $content.Dispose() }
}
function Invoke-Worker([string]$Code,[string]$Channel,[Threading.CancellationToken]$token) {
 $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Code))
 Send-Frame ($lf + (@{command='open';channel=$Channel;payload='stream';spawn=@('powershell.exe','-NoProfile','-NonInteractive','-EncodedCommand',$encoded)} | ConvertTo-Json -Compress)) $token
 $output = [Text.StringBuilder]::new()
 do {
  $frame = Read-Frame $token
  if ($frame.StartsWith("$Channel$lf")) { [void]$output.Append($frame.Substring($Channel.Length+1)) }
  if ($frame.StartsWith($lf)) {
   $control = ConvertFrom-Json -InputObject $frame.Substring(1)
   if ($control.command -eq 'close' -and $control.channel -eq $Channel) {
    Assert-True (!$control.problem -and !$control.'exit-status') "Worker command failed on $Channel (problem $($control.problem), exit $($control.'exit-status'))."
    return $output.ToString()
   }
  }
 } while (!$token.IsCancellationRequested)
 throw "Worker command timed out on $Channel"
}
try {
 $pw = 'X!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) + 'a9'
 $tester = New-LocalUser -Name $name -Password (ConvertTo-SecureString $pw -AsPlainText -Force)
 $sid = $tester.SID.Value
 Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $tester
 [OfflineTestBatchRight]::Apply($sid, $true)
 $batchGranted = $true
 $qualified = "$env:COMPUTERNAME\$name"
 & $configure -User $sid
 New-Item -Path $dir -ItemType Directory | Out-Null
 $src = Join-Path $dir 'test-service.cs'
 $bin = Join-Path $dir 'test-service.exe'
 @'
using System.ServiceProcess;
sealed class OfflineTest : ServiceBase
{
    public static void Main(string[] args) { ServiceBase.Run(new OfflineTest { ServiceName = args[0] }); }
}
'@ | Set-Content -LiteralPath $src -Encoding ASCII
 $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
 & $csc /nologo /target:exe /reference:System.ServiceProcess.dll "/out:$bin" $src
 Assert-True ($LASTEXITCODE -eq 0) 'Test service compile failed.'
 $credential = [pscredential]::new('NT AUTHORITY\LocalService',[securestring]::new())
 $testService = New-Service -Name $serviceName -BinaryPathName ('"'+$bin+'" '+$serviceName) -StartupType Manual -Credential $credential
 $sd = (sc.exe sdshow $serviceName | Where-Object { $_ -match '^\s*(D:|O:)' } | Select-Object -First 1).Trim()
 $descriptor = [Security.AccessControl.RawSecurityDescriptor]::new($sd)
 $ace = [Security.AccessControl.CommonAce]::new('None','AccessAllowed',0x200BD,$tester.SID,$false,$null)
 $descriptor.DiscretionaryAcl.InsertAce($descriptor.DiscretionaryAcl.Count,$ace)
 sc.exe sdset $serviceName ($descriptor.GetSddlForm('All')) | Out-Null
 Assert-True ($LASTEXITCODE -eq 0) 'Test service ACL failed.'

 $browser=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Assert-True ((Login $qualified $pw $browser).StatusCode -eq 200) 'Windows login to panel failed.'
 $manage = "$base/cockpit/app-password"
 $origin = @{Origin=$base}
 $foreign=Invoke-WebRequest $manage -Method Post -SkipCertificateCheck -SkipHttpErrorCheck -Headers @{Origin='https://other.invalid'} -WebSession $browser
 Assert-True ($foreign.StatusCode -eq 401) 'Foreign-origin management was accepted.'
 $create=Invoke-WebRequest $manage -Method Post -SkipCertificateCheck -SkipHttpErrorCheck -Headers $origin -WebSession $browser
 Assert-True ($create.StatusCode -eq 200) "Panel password creation HTTP $($create.StatusCode)."
 $app = ($create.Content | ConvertFrom-Json).password
 $client=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Assert-True ((Login $qualified $app $client @{'Sec-Fetch-Site'='same-origin'}).StatusCode -eq 401) 'Browser app-password authentication was accepted.'
 Assert-True ((Login $qualified $app $client).StatusCode -eq 200) 'App-password HTTP Basic login failed.'
 $restricted=Invoke-WebRequest "$base/cockpit/app-password/status" -Method Post -SkipCertificateCheck -SkipHttpErrorCheck -Headers $origin -WebSession $client
 Assert-True ($restricted.StatusCode -eq 401) 'An app password can manage other app passwords.'

 Add-Type -TypeDefinition @'
using System.Net.Http;
public static class OfflineFixtureHttp {
    public static HttpMessageInvoker Create() {
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return new HttpMessageInvoker(handler);
    }
}
'@
 $http=[OfflineFixtureHttp]::Create()
 $socket=[Net.WebSockets.ClientWebSocket]::new()
 $socket.Options.AddSubProtocol('cockpit1')
 $socket.Options.SetRequestHeader('Origin',$base)
 $socket.Options.SetRequestHeader('Cookie',$client.Cookies.GetCookieHeader([uri]$base))
 $limit=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(35))
 $socket.ConnectAsync([uri]'wss://localhost:9090/cockpit/socket',$http,$limit.Token).GetAwaiter().GetResult() | Out-Null
 Assert-True ((Read-Frame $limit.Token) -match '"command":"init"') 'Missing cockpit1 init.'
 Send-Frame ($lf + (@{command='init';version=1;host='localhost'} | ConvertTo-Json -Compress)) $limit.Token
 $identity = Invoke-Worker '$i=[Security.Principal.WindowsIdentity]::GetCurrent(); $g=@($i.Groups | ForEach-Object Value); "$($i.User.Value)|$([Diagnostics.Process]::GetCurrentProcess().SessionId)|$([bool]($g -contains ''S-1-5-3''))|$([bool]($g -contains ''S-1-5-4''))"' identity $limit.Token
 Assert-True ($identity.Trim() -eq "$sid|0|True|False") 'The worker did not run with the expected non-interactive Windows identity.'
 $command = '$ErrorActionPreference="Stop"; Start-Service -Name "{0}"; (Get-Service -Name "{0}").Status; Stop-Service -Name "{0}"; (Get-Service -Name "{0}").Status' -f $serviceName
 $states=Invoke-Worker $command service $limit.Token
 Assert-True ($states -match '(?s)Running.*Stopped') 'The offline worker did not start and stop the disposable service.'
 $null=Invoke-WebRequest $manage -Method Delete -SkipCertificateCheck -Headers $origin -WebSession $browser
 Assert-True ((Login $qualified $app $client).StatusCode -eq 401) 'Revoked app password was accepted.'
 $health=Invoke-WebRequest "$base/health" -SkipCertificateCheck -SkipHttpErrorCheck -WebSession $client
 Assert-True ($health.StatusCode -eq 401) 'Cookie from revoked app password remained authorized.'
 [pscustomobject]@{Exit=0;NeverSignedIn=$true;SameUser=$true;BatchSessionZero=$true;ServiceStartedAndStopped=$true;BrowserLoginsAndForeignOriginRejected=$true;RevocationPassed=$true} | ConvertTo-Json -Compress
} finally {
 if($socket){$socket.Dispose()}
 if($http){$http.Dispose()}
 if($limit){$limit.Dispose()}
 if($testService){
  Stop-Service -Name $serviceName -ErrorAction SilentlyContinue
  sc.exe delete $serviceName | Out-Null
 }
 if($tester){
  try { & $configure -User $tester.SID.Value -Remove }
  finally {
   try { if($batchGranted){[OfflineTestBatchRight]::Apply($tester.SID.Value, $false)} }
   finally {Remove-LocalUser -SID $tester.SID}
  }
 }
 if(Test-Path -LiteralPath $dir){
  Get-ChildItem -LiteralPath $dir -File | Remove-Item -Force -ErrorAction SilentlyContinue
  Remove-Item -LiteralPath $dir -ErrorAction SilentlyContinue
 }
}
