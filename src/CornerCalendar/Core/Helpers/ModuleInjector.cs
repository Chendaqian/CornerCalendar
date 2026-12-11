using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 把原生 DLL 注入到其它进程（仅用 LoadLibraryW），供任务栏时钟 TAP 使用。
/// </summary>
internal static class ModuleInjector
{
    private const uint ProcessCreateThread = 0x0002;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessVmWrite = 0x0020;
    private const uint ProcessVmRead = 0x0010;
    private const uint MemCommit = 0x1000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitInfinite = 0xFFFFFFFF;

    /// <summary>允许同时等待的“超时未退出”注入线程上限。</summary>
    private const int MaxPendingCleanups = 4;

    /// <summary>超时后仍有注入线程在目标进程里运行的数量，用于避免无限堆积清理任务。</summary>
    private static int _pendingCleanups;

    /// <summary>获取任务栏所属进程（explorer.exe）的进程号；任务栏不存在时返回 0。</summary>
    public static int GetShellProcessId()
    {
        try
        {
            nint hwnd = FindWindowW("Shell_TrayWnd", null);
            if (hwnd == 0)
                return 0;

            GetWindowThreadProcessId(hwnd, out uint processId);
            return (int)processId;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("查询任务栏进程", ex);
            return 0;
        }
    }

    /// <summary>把 <paramref name="dllPath"/> 注入指定进程；失败时返回 false 并输出原因。</summary>
    public static bool TryInject(int processId, string dllPath, out string error)
    {
        error = string.Empty;
        if (processId <= 0)
        {
            error = "目标进程无效";
            return false;
        }

        if (!File.Exists(dllPath))
        {
            error = $"找不到 DLL：{dllPath}";
            return false;
        }

        if (IsClockTapLoaded(processId))
            return true;

        nint process = OpenProcess(
            ProcessCreateThread | ProcessQueryInformation | ProcessVmOperation | ProcessVmWrite | ProcessVmRead,
            false,
            processId);
        if (process == 0)
        {
            error = $"OpenProcess 失败，Win32Error={Marshal.GetLastWin32Error()}";
            return false;
        }

        nint remoteBuffer = 0;
        nint remoteThread = 0;
        bool handedOff = false;
        try
        {
            byte[] pathBytes = System.Text.Encoding.Unicode.GetBytes(dllPath + "\0");
            remoteBuffer = VirtualAllocEx(process, 0, (nuint)pathBytes.Length, MemCommit, PageReadWrite);
            if (remoteBuffer == 0)
            {
                error = $"VirtualAllocEx 失败，Win32Error={Marshal.GetLastWin32Error()}";
                return false;
            }

            if (!WriteProcessMemory(process, remoteBuffer, pathBytes, (nuint)pathBytes.Length, out _))
            {
                error = $"WriteProcessMemory 失败，Win32Error={Marshal.GetLastWin32Error()}";
                return false;
            }

            nint loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            if (loadLibrary == 0)
            {
                error = "找不到 LoadLibraryW 地址";
                return false;
            }

            remoteThread = CreateRemoteThread(process, 0, 0, loadLibrary, remoteBuffer, 0, out _);
            if (remoteThread == 0)
            {
                error = $"CreateRemoteThread 失败，Win32Error={Marshal.GetLastWin32Error()}";
                return false;
            }

            uint waitResult = WaitForSingleObject(remoteThread, 5000);
            if (waitResult == WaitObject0)
            {
                GetExitCodeThread(remoteThread, out uint exitCode);
                if (exitCode == 0)
                {
                    error = "LoadLibraryW 在目标进程内返回 0（模块未加载）";
                    return false;
                }

                return true;
            }

            // 线程仍可能在使用 remoteBuffer；此时关闭进程句柄或释放缓冲区会让 LoadLibraryW 崩溃。
            // 把三者交给后台清理，等线程真正退出后再释放。
            error = $"等待注入线程超时，WaitResult={waitResult}";
            QueueDeferredCleanup(process, remoteThread, remoteBuffer);
            handedOff = true;
            remoteThread = 0;
            remoteBuffer = 0;
            process = 0;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Debug.WriteLine($"CornerCalendar: 注入失败 {ex}");
            return false;
        }
        finally
        {
            if (!handedOff)
            {
                if (remoteThread != 0)
                    CloseHandle(remoteThread);
                if (remoteBuffer != 0)
                    VirtualFreeEx(process, remoteBuffer, 0, MemRelease);
                CloseHandle(process);
            }
        }
    }

    /// <summary>
    /// 检查任务栏时钟模块是否仍在目标进程内。
    /// </summary>
    public static bool IsClockTapLoaded(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.Modules.Cast<ProcessModule>()
                .Any(module => string.Equals(module.ModuleName, "ClockTap.dll", StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// 等待原生后台线程撤销回调并释放模块，返回是否已完成。
    /// </summary>
    public static bool WaitForClockTapUnload(int processId, int timeoutMilliseconds)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (IsClockTapLoaded(processId))
        {
            if (elapsed.ElapsedMilliseconds >= timeoutMilliseconds)
                return false;
            Thread.Sleep(50);
        }

        return true;
    }

    /// <summary>
    /// 是否有注入线程超时后仍未退出。为 true 时不应再次注入：否则每次重试都会再挂一个等待线程。
    /// </summary>
    public static bool IsInjectionPending => Volatile.Read(ref _pendingCleanups) > 0;

    /// <summary>
    /// 远程线程超过等待时间仍未退出时，把进程/线程/缓冲区交给后台，等线程结束后再释放。
    /// 清理任务数量有上限：继续堆积只会制造更多永不结束的等待线程，句柄留给进程退出回收。
    /// </summary>
    private static void QueueDeferredCleanup(nint process, nint thread, nint buffer)
    {
        if (Interlocked.Increment(ref _pendingCleanups) > MaxPendingCleanups)
        {
            Interlocked.Decrement(ref _pendingCleanups);
            Debug.WriteLine("CornerCalendar: 注入清理任务过多，跳过本次排队");
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                _ = WaitForSingleObject(thread, WaitInfinite);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CornerCalendar: 等待注入线程退出失败: {ex.Message}");
            }
            finally
            {
                if (buffer != 0)
                    VirtualFreeEx(process, buffer, 0, MemRelease);
                if (thread != 0)
                    CloseHandle(thread);
                CloseHandle(process);
                Interlocked.Decrement(ref _pendingCleanups);
            }
        });
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAllocEx(nint process, nint address, nuint size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(nint process, nint address, nuint size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nuint size, out nuint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateRemoteThread(
        nint process, nint attributes, nuint stackSize, nint startAddress, nint parameter, uint flags, out uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(nint handle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandleW(string? moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern nint GetProcAddress(nint module, string procName);
}