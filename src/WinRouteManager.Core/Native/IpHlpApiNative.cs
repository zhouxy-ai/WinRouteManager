using System.Runtime.InteropServices;

namespace WinRouteManager.Core.Native;

/// <summary>
/// Windows IP Helper API (iphlpapi.dll) P/Invoke 声明。
/// </summary>
public static class IpHlpApiNative
{
    private const string DllName = "iphlpapi.dll";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void RouteChangeCallback(
        IntPtr callerContext,
        IntPtr row,
        MIB_NOTIFICATION_TYPE notificationType);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint GetBestRoute2(
        IntPtr interfaceLuid,
        uint interfaceIndex,
        IntPtr sourceAddress,
        ref SOCKADDR_INET destinationAddress,
        uint addressSortOptions,
        out MIB_IPFORWARD_ROW2 bestRoute,
        out SOCKADDR_INET bestSourceAddress);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint GetIpForwardTable2(
        ushort family,
        out IntPtr table);

    [DllImport(DllName, SetLastError = false)]
    public static extern void InitializeIpForwardEntry(
        out MIB_IPFORWARD_ROW2 row);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint CreateIpForwardEntry2(
        ref MIB_IPFORWARD_ROW2 row);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint SetIpForwardEntry2(
        ref MIB_IPFORWARD_ROW2 row);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint DeleteIpForwardEntry2(
        ref MIB_IPFORWARD_ROW2 row);

    [DllImport(DllName, SetLastError = false)]
    public static extern void InitializeIpInterfaceEntry(
        out MIB_IPINTERFACE_ROW row);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint GetIpInterfaceEntry(
        ref MIB_IPINTERFACE_ROW row);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint ConvertInterfaceIndexToLuid(
        uint interfaceIndex,
        out ulong interfaceLuid);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint ConvertInterfaceLuidToIndex(
        ref ulong interfaceLuid,
        out uint interfaceIndex);

    [DllImport(DllName, SetLastError = false)]
    public static extern void FreeMibTable(IntPtr memory);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint NotifyRouteChange2(
        ushort addressFamily,
        RouteChangeCallback callback,
        IntPtr callerContext,
        [MarshalAs(UnmanagedType.U1)] bool initialNotification,
        out IntPtr notificationHandle);

    [DllImport(DllName, SetLastError = false)]
    public static extern uint CancelMibChangeNotify2(IntPtr notificationHandle);

    /// <summary>
    /// 从 GetIpForwardTable2 返回的非托管指针安全解析所有路由条目。
    /// 注意：MIB_IPFORWARD_TABLE2 中 Table 紧跟在 NumEntries + 4 字节对齐填充后（偏移 8 字节）。
    /// </summary>
    public static List<MIB_IPFORWARD_ROW2> ReadForwardTable(IntPtr tablePtr)
    {
        var result = new List<MIB_IPFORWARD_ROW2>();
        if (tablePtr == IntPtr.Zero)
        {
            return result;
        }

        int count = Marshal.ReadInt32(tablePtr, 0);
        int rowSize = Marshal.SizeOf<MIB_IPFORWARD_ROW2>();
        IntPtr current = IntPtr.Add(tablePtr, 8); // 4-byte NumEntries + 4-byte alignment padding for UINT64 LUID

        for (int i = 0; i < count; i++)
        {
            var row = Marshal.PtrToStructure<MIB_IPFORWARD_ROW2>(current);
            result.Add(row);
            current = IntPtr.Add(current, rowSize);
        }

        return result;
    }

    public static string FormatWin32Error(uint errorCode) => errorCode switch
    {
        NativeConstants.NO_ERROR => "成功",
        NativeConstants.ERROR_ACCESS_DENIED => "权限不足（ERROR_ACCESS_DENIED），请确认程序以管理员身份运行",
        NativeConstants.ERROR_INVALID_PARAMETER => "路由参数无效（ERROR_INVALID_PARAMETER），请检查下一跳网关与网卡是否匹配",
        NativeConstants.ERROR_NOT_FOUND => "未找到匹配的路由条目（ERROR_NOT_FOUND）",
        NativeConstants.ERROR_OBJECT_ALREADY_EXISTS => "相同目标和网卡的路由条目已存在（ERROR_OBJECT_ALREADY_EXISTS）",
        NativeConstants.ERROR_NETWORK_UNREACHABLE => "目标网络不可达（ERROR_NETWORK_UNREACHABLE）",
        _ => $"Windows 网络 API 错误代码: {errorCode} (0x{errorCode:X})"
    };
}
