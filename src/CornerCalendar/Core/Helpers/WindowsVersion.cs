using System.Runtime.InteropServices;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// Windows 版本判断。任务栏实现以 build 22000 为分界：
/// Windows 11 的时钟是 SystemTray.dll 生成的 XAML 文本，Windows 10 是 explorer 的 TrayClockWClass 子窗口；
/// ClockTap.dll 对两者分别走格式化挂钩与子类化自绘。
/// </summary>
internal static class WindowsVersion
{
    private const int Windows10Build = 10240;
    private const int Windows11Build = 22000;

    /// <summary>当前系统是否为 Windows 10 或更高。</summary>
    public static bool IsWindows10OrGreater => BuildNumber >= Windows10Build;

    /// <summary>当前系统是否为 Windows 11 或更高。</summary>
    public static bool IsWindows11OrGreater => BuildNumber >= Windows11Build;

    /// <summary>当前系统 build 号；读取失败时退回 <see cref="Environment.OSVersion"/>。</summary>
    public static int BuildNumber { get; } = GetBuildNumber();

    private static int GetBuildNumber()
    {
        try
        {
            OsVersionInfo info = new()
            {
                Size = (uint)Marshal.SizeOf<OsVersionInfo>(),
                ServicePack = string.Empty,
            };

            if (RtlGetVersion(ref info) == 0)
                return (int)info.BuildNumber;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // 极旧的系统没有 RtlGetVersion，走 Environment 回退
        }

        return Environment.OSVersion.Version.Build;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersionInfo
    {
        public uint Size;
        public uint MajorVersion;
        public uint MinorVersion;
        public uint BuildNumber;
        public uint PlatformId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string ServicePack;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref OsVersionInfo versionInfo);
}
