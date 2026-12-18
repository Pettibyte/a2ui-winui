using System.Net;
using System.Net.Sockets;

namespace A2UI.WinUI.Rendering;

/// <summary>Classify resolved addresses before opening a media connection.</summary>
internal static class MediaAddressPolicy
{
    public static bool IsPublicAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.IsIPv4MappedToIPv6) return IsPublicAddress(ip.MapToIPv4());

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return false;
            if (b[0] == 10) return false;
            if (b[0] == 100 && (b[1] & 0xC0) == 64) return false;
            if (b[0] == 127) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] >= 224) return false;
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Unspecified (::) — never a routable destination.
            if (ip.Equals(IPAddress.IPv6None)) return false;
            if (ip.IsIPv6LinkLocal) return false;
            if (ip.IsIPv6SiteLocal) return false;
            if (ip.IsIPv6Multicast) return false;
            var b = ip.GetAddressBytes();
            // Unique-local fc00::/7 (existing).
            if ((b[0] & 0xFE) == 0xFC) return false;
            // ::ffff:0:0/96 — IPv4-mapped (caught above by IsIPv4MappedToIPv6,
            // but defensively re-check).
            if (b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0 && b[9] == 0 && b[10] == 0xFF && b[11] == 0xFF)
            {
                var mapped = new IPAddress(new[] { b[12], b[13], b[14], b[15] });
                return IsPublicAddress(mapped);
            }
            // ::/96 IPv4-compatible (deprecated; treat as non-public — never legit
            // for an agent-supplied URL).
            if (b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                return false;
            // 2001:db8::/32 — documentation prefix (RFC 3849).
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;
            // 2001:0000::/32 — Teredo (relay tunneling; not a normal target).
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;
            // 100::/64 — discard-only address block (RFC 6666).
            if (b[0] == 0x01 && b[1] == 0x00 &&
                b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
                return false;
            // 2002::/16 — 6to4. Block: payload destination is unverifiable.
            if (b[0] == 0x20 && b[1] == 0x02) return false;
            return true;
        }

        return false;
    }
}
