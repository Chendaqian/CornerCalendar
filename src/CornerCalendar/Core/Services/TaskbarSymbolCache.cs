using CornerCalendar.Core.Helpers;
using System.IO;
using System.Net.Http;
using System.Reflection.PortableExecutable;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 在宿主后台准备微软公开符号，网络请求不占用原生时钟的卸载线程。
/// </summary>
internal static class TaskbarSymbolCache
{
    private static readonly HttpClient Http = new();

    static TaskbarSymbolCache()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("CornerCalendar/1.4");
        Http.DefaultRequestHeaders.Accept.ParseAdd("*/*");
    }

    internal static async Task EnsureAsync(CancellationToken token)
    {
        bool reported = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                string key = ReadKey(Path.Combine(Environment.SystemDirectory, "Taskbar.dll"));
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CornerCalendar", "symbols", key);
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                await DownloadAsync(Http, directory, key, timeout.Token);
                return;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException
                or BadImageFormatException or OperationCanceledException)
            {
                if (token.IsCancellationRequested)
                    return;
                if (!reported)
                {
                    ErrorLog.Write("获取任务栏时钟符号", ex);
                    reported = true;
                }
            }

            await Task.Delay(TimeSpan.FromMinutes(1), token);
        }
    }

    internal static string ReadKey(string modulePath)
    {
        using FileStream file = File.OpenRead(modulePath);
        using PEReader reader = new(file);
        foreach (DebugDirectoryEntry entry in reader.ReadDebugDirectory())
        {
            if (entry.Type != DebugDirectoryEntryType.CodeView)
                continue;
            CodeViewDebugDirectoryData data = reader.ReadCodeViewDebugDirectoryData(entry);

            return $"{data.Guid:N}{data.Age:X}".ToUpperInvariant();
        }

        throw new BadImageFormatException("Taskbar.dll 缺少 CodeView 标识。");
    }

    internal static async Task DownloadAsync(HttpClient client, string directory, string key, CancellationToken token)
    {
        string path = Path.Combine(directory, "Taskbar.pdb");
        if (File.Exists(path))
            return;

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            string url = $"https://msdl.microsoft.com/download/symbols/Taskbar.pdb/{key}/Taskbar.pdb";
            using Stream source = await client.GetStreamAsync(url, token);
            byte[] signature = new byte[24];
            await source.ReadExactlyAsync(signature, token);
            if (!signature.AsSpan().SequenceEqual("Microsoft C/C++ MSF 7.00"u8))
                throw new IOException("下载的任务栏符号文件格式无效。");
            await using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.WriteAsync(signature, token);
                await source.CopyToAsync(file, token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
