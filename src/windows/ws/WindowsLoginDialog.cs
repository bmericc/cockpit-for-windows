// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Windows.Forms;
using Windows.Security.Credentials.UI;

internal static class WindowsLoginDialog
{
    public static bool Verify(int passwordPort, bool launchHello)
    {
        if (!Environment.UserInteractive || Process.GetCurrentProcess().SessionId == 0)
            return false;
        var verified = false;
        var ui = new Thread(() => verified = Show(passwordPort, launchHello));
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        return verified;
    }

    private static bool Show(int passwordPort, bool launchHello)
    {
        bool turkish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";
        string Label(string en, string tr) => turkish ? tr : en;

        using var window = new Form
        {
            Text = "Cockpit for Windows",
            StartPosition = FormStartPosition.CenterScreen,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
        };
        using var content = new FlowLayoutPanel
        {
            AutoSize = true,
            Padding = new Padding(12),
            WrapContents = false,
            FlowDirection = FlowDirection.TopDown,
            Dock = DockStyle.Fill,
        };
        using var status = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(360, 0) };
        status.Text = Label("Choose how to sign in to Cockpit.", "Cockpit’e nasıl giriş yapacağınızı seçin.");
        using var hello = new Button { Text = "Windows Hello", AutoSize = true };
        using var password = new Button { Text = Label("Use Windows password", "Windows parolasıyla gir"), AutoSize = true };
        content.Controls.AddRange([status, hello, password]);
        window.Controls.Add(content);
        window.AcceptButton = hello;

        bool verified = false;
        if (IsDesktopUser())
        {
            hello.Click += async (_, _) =>
            {
                hello.Enabled = password.Enabled = false;
                try
                {
                    var accepted = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                        ? await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available &&
                        !window.IsDisposed &&
                        await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window.Handle,
                            Label("Sign in to Cockpit as the current Windows user",
                                "Cockpit’e açık Windows hesabınızla giriş yapın")) == UserConsentVerificationResult.Verified
                        : Windows10Hello.Verify(window.Handle);
                    if (accepted && !window.IsDisposed && IsDesktopUser())
                    {
                        verified = true;
                        window.Close();
                        return;
                    }
                    if (!window.IsDisposed)
                        status.Text = Label("Verification did not complete. Try again or use your Windows password.",
                            "Doğrulama tamamlanmadı. Tekrar deneyin veya Windows parolanızı kullanın.");
                }
                catch (Exception error) when (error is COMException or DllNotFoundException or
                    EntryPointNotFoundException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    if (!window.IsDisposed)
                        status.Text = Label("Windows Hello is unavailable.", "Windows Hello kullanılamıyor.");
                }
                finally
                {
                    if (!window.IsDisposed)
                        hello.Enabled = password.Enabled = true;
                }
            };
        }
        else
        {
            hello.Enabled = false;
            window.AcceptButton = password;
            status.Text = Label("Open Cockpit from your Windows desktop without administrator elevation.",
                "Cockpit’i Windows masaüstünüzden yönetici olarak yükseltmeden açın.");
        }

        password.Click += (_, _) =>
        {
            if (!launchHello)
                OpenBrowser($"https://localhost:{passwordPort}/");
            window.Close();
        };
        if (launchHello && hello.Enabled)
            window.Shown += (_, _) => window.BeginInvoke(hello.PerformClick);
        Application.Run(window);
        return verified;
    }

    // Only the account that owns this desktop may use its Hello prompt to
    // authorize the gateway. Run-as and elevated processes use the password flow.
    private static bool IsDesktopUser()
    {
        using var current = WindowsIdentity.GetCurrent();
        if (current.User is null || new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            return false;
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out var processId) == 0)
            return false;
        using var process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out var token)) // TOKEN_QUERY
            return false;
        using (token)
        using (var desktop = new WindowsIdentity(token.DangerousGetHandle()))
            return current.User == desktop.User;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    public static void OpenBrowser(string address) =>
        Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
}
