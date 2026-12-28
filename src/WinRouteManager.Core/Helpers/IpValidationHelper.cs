using System.Net;
using System.Net.Sockets;

namespace WinRouteManager.Core.Helpers;

public sealed record ParsedIpv4Target(
    IPAddress QueryIp,
    IPAddress NetworkAddress,
    byte PrefixLength)
{
    public string Cidr => $"{NetworkAddress}/{PrefixLength}";
}

/// <summary>
/// IPv4 地址与 CIDR 校验、掩码归零与网段判断工具。
/// </summary>
public static class IpValidationHelper
{
    public static bool TryParseIpv4Target(string? input, out ParsedIpv4Target? result, out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "请输入 IPv4 地址（例如 8.8.8.8 或 10.20.0.0/16）。";
            return false;
        }

        var trimmed = input.Trim();
        var parts = trimmed.Split('/');
        if (parts.Length > 2)
        {
            error = "格式无效，请使用 IPv4 或 IPv4/前缀长度（例如 10.0.0.1 或 10.0.0.0/24）。";
            return false;
        }

        if (!TryParseStrictIpv4(parts[0], out var ip))
        {
            error = parts[0].Contains(':')
                ? "本次版本仅支持 IPv4 地址，暂不支持 IPv6。"
                : "请输入有效的 IPv4 地址（4 段 0–255 数字，例如 8.8.8.8）。";
            return false;
        }

        byte prefixLength = 32;
        if (parts.Length == 2)
        {
            if (!byte.TryParse(parts[1], out prefixLength) || prefixLength > 32)
            {
                error = "IPv4 前缀长度必须在 0 到 32 之间（单 IP 为 32，常见网段为 24）。";
                return false;
            }
        }

        var network = ApplyPrefixMask(ip!, prefixLength);
        result = new ParsedIpv4Target(ip!, network, prefixLength);
        return true;
    }

    public static bool TryParseStrictIpv4(string? text, out IPAddress? ip)
    {
        ip = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        var segments = trimmed.Split('.');
        if (segments.Length != 4)
        {
            return false;
        }

        foreach (var seg in segments)
        {
            if (seg.Length == 0 || seg.Length > 3 || !byte.TryParse(seg, out _))
            {
                return false;
            }
        }

        if (!IPAddress.TryParse(trimmed, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        ip = parsed;
        return true;
    }

    public static bool ValidateModifiableTarget(ParsedIpv4Target target, out string error)
    {
        error = string.Empty;

        if (target.PrefixLength == 0)
        {
            error = "禁止通过本操作覆盖 0.0.0.0/0 全局默认路由，请输入具体 IP（/32）或子网（如 /24）。";
            return false;
        }

        var bytes = target.NetworkAddress.GetAddressBytes();
        if (bytes[0] == 127)
        {
            error = "不能修改回环地址（127.0.0.0/8）的出口路由。";
            return false;
        }

        if (bytes[0] >= 224)
        {
            error = "不能修改组播或保留广播地址（224.0.0.0 及以上）的出口路由。";
            return false;
        }

        if (target.PrefixLength == 32 && target.NetworkAddress.Equals(IPAddress.Any))
        {
            error = "0.0.0.0 不是有效的目标主机地址。";
            return false;
        }

        return true;
    }

    public static IPAddress ApplyPrefixMask(IPAddress ipv4, byte prefixLength)
    {
        uint addr = Ipv4ToUInt32BigEndian(ipv4);
        uint mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        uint network = addr & mask;
        return UInt32BigEndianToIpv4(network);
    }

    public static string PrefixLengthToSubnetMask(byte prefixLength)
    {
        uint mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        return UInt32BigEndianToIpv4(mask).ToString();
    }

    public static bool IsInSameSubnet(string ipA, string ipB, int prefixLength)
    {
        if (prefixLength <= 0 || prefixLength > 32) return false;
        if (!TryParseStrictIpv4(ipA, out var a) || !TryParseStrictIpv4(ipB, out var b)) return false;

        return ApplyPrefixMask(a!, (byte)prefixLength).Equals(ApplyPrefixMask(b!, (byte)prefixLength));
    }

    public static uint Ipv4ToUInt32BigEndian(IPAddress ipv4)
    {
        var b = ipv4.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static IPAddress UInt32BigEndianToIpv4(uint value)
    {
        return new IPAddress(new[]
        {
            (byte)((value >> 24) & 0xFF),
            (byte)((value >> 16) & 0xFF),
            (byte)((value >> 8) & 0xFF),
            (byte)(value & 0xFF)
        });
    }
}
