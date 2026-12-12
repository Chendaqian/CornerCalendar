using System.Runtime.InteropServices;

namespace CornerCalendar.Core.Helpers;

public sealed record DisplayMonitor(string Id, string DeviceName, string Name, bool IsPrimary, int Width, int Height);

internal static class DisplayMonitorHelper
{
    private static Dictionary<nint, string> _monitorIds = new(4);

    public static bool IsClockHidden(nint monitor)
    {
        Dictionary<nint, string> ids = Volatile.Read(ref _monitorIds);

        return ids.TryGetValue(monitor, out string? id)
            && Core.Services.AppSettings.Current.GetClockMode(id) == Core.Services.TaskbarClockMonitorMode.Hidden;
    }

    public static IReadOnlyList<DisplayMonitor> GetDisplays()
    {
        using TaskbarClockHelper.PerMonitorDpiScope scope = TaskbarClockHelper.PerMonitorDpiScope.Enter();
        List<DisplayMonitor> monitors = new(4);
        Dictionary<nint, string> ids = new(4);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data) =>
        {
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info))
                return true;

            DisplayDevice device = new() { Size = Marshal.SizeOf<DisplayDevice>() };
            bool found = EnumDisplayDevicesW(info.DeviceName, 0, ref device, 1);
            string id = found && !string.IsNullOrWhiteSpace(device.DeviceId) ? device.DeviceId : info.DeviceName;
            string name = found && !string.IsNullOrWhiteSpace(device.DeviceString) ? device.DeviceString : info.DeviceName;
            monitors.Add(new DisplayMonitor(id, info.DeviceName, name, (info.Flags & 1) != 0,
                info.Right - info.Left, info.Bottom - info.Top));
            ids[monitor] = id;
            return true;
        }, IntPtr.Zero);

        Volatile.Write(ref _monitorIds, ids);

        return monitors;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string name, uint index, ref DisplayDevice device, uint flags);
}