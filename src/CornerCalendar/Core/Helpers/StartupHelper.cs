using System.IO;
using Microsoft.Win32;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 开机自启动工具：通过当前用户的注册表 Run 键实现。
/// 联想电脑管家等第三方启动管理工具会删除 Run 值并转存到 Run\LenovoDisabled（值前加 "rem|"），
/// 导致设置里显示已开启、开机却不会启动，因此启动时需要校验并按当前路径恢复。
/// </summary>
public static class StartupHelper
{
    private const string AppName = "CornerCalendar";

    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// 启用开机自启动，写入后回读校验。
    /// </summary>
    /// <returns>注册表项已指向当前可执行文件时返回 true。</returns>
    public static bool Enable()
    {
        string path = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            ErrorLog.Write("StartupHelper.Enable",
                new InvalidOperationException("无法获取当前可执行文件路径，开机自启动未写入。"));
            return false;
        }

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath)
                ?? throw new InvalidOperationException($"无法打开注册表键 HKCU\\{RunKeyPath}。");
            key.SetValue(AppName, BuildCommandLine(path), RegistryValueKind.String);
            if (IsEnabled())
                return true;

            ErrorLog.Write("StartupHelper.Enable",
                new InvalidOperationException(
                    $"开机自启动写入后校验失败，当前注册表值：{key.GetValue(AppName)}，期望路径：{path}"));
            return false;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupHelper.Enable", ex);
            return false;
        }
    }

    /// <summary>
    /// 禁用开机自启动。
    /// </summary>
    /// <returns>注册表项已不存在时返回 true。</returns>
    public static bool Disable()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(AppName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupHelper.Disable", ex);
            return false;
        }
    }

    /// <summary>
    /// 检查注册表中的自启动项是否指向当前可执行文件。
    /// </summary>
    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? registered = GetExecutablePath(key?.GetValue(AppName) as string);
            string? current = Environment.ProcessPath;
            return registered != null
                && !string.IsNullOrWhiteSpace(current)
                && string.Equals(NormalizePath(registered), NormalizePath(current),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动时校验：设置要求开机自启，但注册表项缺失、指错路径或被第三方工具禁用时，按当前路径恢复。
    /// </summary>
    /// <returns>校验后注册表项指向当前可执行文件时返回 true。</returns>
    public static bool EnsureEnabled()
    {
        if (IsEnabled())
            return true;

        ErrorLog.Write("StartupHelper.EnsureEnabled",
            $"未检测到指向当前程序的开机自启动项，正在恢复。当前路径：{Environment.ProcessPath ?? "<未知>"}");
        return Enable();
    }

    /// <summary>
    /// 生成 Run 键的值：可执行文件路径始终用引号包裹，避免安装路径含空格时被截断。
    /// </summary>
    public static string BuildCommandLine(string executablePath)
        => $"\"{executablePath.Trim().Trim('"')}\"";

    /// <summary>
    /// 从 Run 键值中解析可执行文件路径，兼容带引号、不带引号以及带启动参数三种写法。
    /// </summary>
    public static string? GetExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return null;

        string value = commandLine.Trim();
        if (value.StartsWith('"'))
        {
            int closingQuote = value.IndexOf('"', 1);
            return closingQuote > 1 ? value[1..closingQuote] : null;
        }

        int firstSpace = value.IndexOf(' ');
        return firstSpace > 0 ? value[..firstSpace] : value;
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch
        {
            return path.Trim().Trim('"');
        }
    }
}
