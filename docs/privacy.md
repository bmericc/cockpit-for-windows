# Cockpit for Windows privacy policy

Effective December 17, 2026. This policy covers the Microsoft Store edition of Cockpit for Windows. Cockpit for Windows is an independent open-source project. The console runs on the Windows computer where it is installed. The project does not operate a hosted backend for the console.

## Sign-in and diagnostics

When you sign in, your browser sends your Windows account name and password over HTTPS to the Cockpit service on that computer. The service asks Windows to verify the account. It keeps the account name and password in process memory so it can run user-requested operations with the account’s existing Windows permissions. A session can be used for up to eight hours. The gateway removes expired session records when they are checked. Restarting the service clears its in-memory sessions. The service also keeps the connecting IP address and account name in memory to rate-limit failed sign-in attempts.

The console can show device details, network addresses, Windows System event records and the output of commands you run. This information may include personal data from your computer. The gateway sends the information over loopback HTTPS to the browser session that requested it. The Store edition does not expose the console to other computers on your network. The gateway can write diagnostic events to the local Windows Event Log. Cockpit does not transmit your account credentials or console data to the Cockpit for Windows project.

The browser uses a secure session cookie and can remember your interface language. The service creates a local HTTPS certificate and stores its private key in the Windows certificate store under the service account. Microsoft handles acquisition, updates and related Store data under [Microsoft’s privacy statement](https://privacy.microsoft.com/privacystatement).

## Access and controls

Use the Overview, Logs and other console pages to view information your Windows account can access. Windows administrators manage which accounts can sign in and what those accounts can do. You can clear Cockpit’s site data in your browser, and an administrator can stop or restart the service to clear active server-side sessions. Use Windows tools to manage the underlying event records and account data.

For privacy questions, open an issue in the [project repository](https://github.com/bmericc/cockpit-for-windows/issues). The issue tracker is public. Keep passwords, private logs and personal information out of public issues.
