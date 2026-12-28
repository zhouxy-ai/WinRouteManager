using System.Net;
using System.Runtime.InteropServices;

namespace WinRouteManager.Core.Native;

/// <summary>
/// Windows IP Helper (iphlpapi.dll) 原生结构体定义（专注 IPv4，兼容 x64/x86 内存对齐）。
/// </summary>
public static class NativeConstants
{
    public const ushort AF_UNSPEC = 0;
    public const ushort AF_INET = 2;
    public const ushort AF_INET6 = 23;

    public const uint NO_ERROR = 0;
    public const uint ERROR_ACCESS_DENIED = 5;
    public const uint ERROR_INVALID_PARAMETER = 87;
    public const uint ERROR_NOT_FOUND = 1168;
    public const uint ERROR_OBJECT_ALREADY_EXISTS = 5010;
    public const uint ERROR_NETWORK_UNREACHABLE = 1231;

    /// <summary>MIB_IPPROTO_NETMGMT = 3（标准静态/手动管理路由协议）</summary>
    public const uint MIB_IPPROTO_NETMGMT = 3;

    /// <summary>NlroManual = 0（手动创建的路由来源）</summary>
    public const uint NL_ROUTE_ORIGIN_MANUAL = 0;

    /// <summary>无限生存期（0xFFFFFFFF）</summary>
    public const uint INFINITE_LIFETIME = 0xFFFFFFFF;
}

/// <summary>
/// 对应 ws2ipdef.h 中的 SOCKADDR_INET 联合体（总大小 28 字节，4 字节对齐）。
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 28)]
public struct SOCKADDR_INET
{
    [FieldOffset(0)]
    public ushort Family;

    [FieldOffset(2)]
    public ushort Port;

    /// <summary>IPv4 地址（网络字节序，与 IPAddress.GetAddressBytes() 直接对应）。</summary>
    [FieldOffset(4)]
    public uint Ipv4Address;

    public static SOCKADDR_INET FromIpv4(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            throw new ArgumentException("仅支持 IPv4 地址。", nameof(address));
        }

        var bytes = address.GetAddressBytes();
        uint raw = BitConverter.ToUInt32(bytes, 0);
        return new SOCKADDR_INET
        {
            Family = NativeConstants.AF_INET,
            Port = 0,
            Ipv4Address = raw
        };
    }

    public readonly IPAddress ToIpv4Address()
    {
        if (Family != NativeConstants.AF_INET)
        {
            return IPAddress.None;
        }

        return new IPAddress(BitConverter.GetBytes(Ipv4Address));
    }
}

/// <summary>
/// 对应 netioapi.h 中的 IP_ADDRESS_PREFIX（总大小 32 字节，4 字节对齐）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct IP_ADDRESS_PREFIX
{
    public SOCKADDR_INET Prefix;
    public byte PrefixLength;
    private byte _pad1;
    private byte _pad2;
    private byte _pad3;
}

/// <summary>
/// 对应 netioapi.h 中的 MIB_IPFORWARD_ROW2（总大小 104 字节，8 字节对齐）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MIB_IPFORWARD_ROW2
{
    public ulong InterfaceLuid;
    public uint InterfaceIndex;
    public IP_ADDRESS_PREFIX DestinationPrefix;
    public SOCKADDR_INET NextHop;
    public byte SitePrefixLength;
    private byte _pad1;
    private byte _pad2;
    private byte _pad3;
    public uint ValidLifetime;
    public uint PreferredLifetime;
    public uint Metric;
    public uint Protocol;
    public byte Loopback;
    public byte AutoconfigureAddress;
    public byte Publish;
    public byte Immortal;
    public uint Age;
    public uint Origin;
}

/// <summary>
/// 对应 netioapi.h 中的 MIB_IPINTERFACE_ROW（总大小 176 字节，8 字节对齐）。
/// 用于读取网卡的精确 IPv4 接口跃点数（Metric）与连接状态。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MIB_IPINTERFACE_ROW
{
    public ushort Family;
    private ushort _pad0;
    private uint _pad1;
    public ulong InterfaceLuid;
    public uint InterfaceIndex;
    public uint MaxReassemblySize;
    public ulong InterfaceIdentifier;
    public uint MinRouterAdvertisementInterval;
    public uint MaxRouterAdvertisementInterval;
    public byte AdvertisingEnabled;
    public byte ForwardingEnabled;
    public byte WeakHostSend;
    public byte WeakHostReceive;
    public byte UseAutomaticMetric;
    public byte UseNeighborUnreachabilityDetection;
    public byte ManagedAddressConfigurationSupported;
    public byte OtherStatefulConfigurationSupported;
    public byte AdvertiseDefaultRoute;
    private byte _pad2;
    private byte _pad3;
    private byte _pad4;
    public int RouterDiscoveryBehavior;
    public uint DadTransmits;
    public uint BaseReachableTime;
    public uint RetransmitTime;
    public uint PathMtuDiscoveryTimeout;
    public int LinkLocalAddressBehavior;
    public uint LinkLocalAddressTimeout;

    // ZoneIndices[16] (ScopeLevelCount = 16, 64 bytes)
    public uint ZoneIndex0;
    public uint ZoneIndex1;
    public uint ZoneIndex2;
    public uint ZoneIndex3;
    public uint ZoneIndex4;
    public uint ZoneIndex5;
    public uint ZoneIndex6;
    public uint ZoneIndex7;
    public uint ZoneIndex8;
    public uint ZoneIndex9;
    public uint ZoneIndex10;
    public uint ZoneIndex11;
    public uint ZoneIndex12;
    public uint ZoneIndex13;
    public uint ZoneIndex14;
    public uint ZoneIndex15;

    public uint SitePrefixLength;
    public uint Metric;
    public uint NlMtu;
    public byte Connected;
    public byte SupportsWakeUpPatterns;
    public byte SupportsNeighborDiscovery;
    public byte SupportsRouterDiscovery;
    public uint ReachableTime;
    public uint TransmitOffload;
    public uint ReceiveOffload;
    public byte DisableDefaultRoutes;
    private byte _pad5;
    private byte _pad6;
    private byte _pad7;
}

public enum MIB_NOTIFICATION_TYPE : uint
{
    MibParameterNotification = 0,
    MibAddInstance = 1,
    MibDeleteInstance = 2,
    MibInitialNotification = 3
}
