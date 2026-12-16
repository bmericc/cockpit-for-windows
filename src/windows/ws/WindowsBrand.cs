// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Runtime.InteropServices;

internal static class WindowsBrand
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winbrand.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr BrandingFormatString(string format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);

    public static string DisplayName()
    {
        // Some Windows images lack this optional branding API. Keep login available.
        const string token = "%WINDOWS_LONG%";
        try
        {
            var buffer = BrandingFormatString(token);
            if (buffer == IntPtr.Zero) return "Windows";
            try
            {
                var name = Marshal.PtrToStringUni(buffer)?.Trim();
                return string.IsNullOrEmpty(name) || name == token ? "Windows" : name;
            }
            finally
            {
                GlobalFree(buffer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "Windows";
        }
    }
}
