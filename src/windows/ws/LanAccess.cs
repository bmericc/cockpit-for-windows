// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

internal sealed record LanAccess(IPAddress Address, int PrefixLength)
{
    public static LanAccess[] Configured()
    {
        if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\CockpitForWindows", "AllowLan", 0) is not 1)
            return [];

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx
                    or NetworkInterfaceType.FastEthernetT)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork &&
                u.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred &&
                u.PrefixLength > 0 && IsPrivate(u.Address))
            .Select(u => new LanAccess(u.Address, u.PrefixLength))
            .DistinctBy(n => n.Address)
            .OrderBy(n => n.Address.ToString(), StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsPrivate(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public bool Allows(IPAddress? remote)
    {
        if (remote == null || !IsPrivate(remote)) return false;
        var local = Address.GetAddressBytes();
        var peer = remote.GetAddressBytes();
        for (int i = 0; i < PrefixLength; i++)
        {
            if (((local[i / 8] ^ peer[i / 8]) & (128 >> (i % 8))) != 0)
                return false;
        }
        return true;
    }
}
