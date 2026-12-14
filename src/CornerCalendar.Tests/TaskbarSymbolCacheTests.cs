using CornerCalendar.Core.Services;
using System.IO;
using System.Net;
using System.Net.Http;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class TaskbarSymbolCacheTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CornerCalendar-Symbols-");

    [Fact]
    public async Task PublishesCompleteFileAndUsesCacheAsync()
    {
        using HttpClient client = new(new SymbolHandler());
        string path = Path.Combine(_directory.FullName, "Taskbar.pdb");
        using HttpClient download = new(new SymbolHandler(valid: true));
        await TaskbarSymbolCache.DownloadAsync(download, _directory.FullName, "ABCD1", CancellationToken.None);
        await TaskbarSymbolCache.DownloadAsync(client, _directory.FullName, "ABCD1", CancellationToken.None);
        Assert.Equal("Microsoft C/C++ MSF 7.00 test"u8.ToArray(), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task CancelsPendingRequestWithoutPublishingAsync()
    {
        using CancellationTokenSource cancellation = new();
        using HttpClient client = new(new SymbolHandler(wait: true));
        Task download = TaskbarSymbolCache.DownloadAsync(client, _directory.FullName, "ABCD1", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(_directory.GetFiles());
    }

    [Fact]
    public async Task RemovesInvalidDownloadAsync()
    {
        using HttpClient client = new(new SymbolHandler());
        await Assert.ThrowsAnyAsync<IOException>(() =>
            TaskbarSymbolCache.DownloadAsync(client, _directory.FullName, "ABCD1", CancellationToken.None));
        Assert.Empty(_directory.GetFiles());
    }

    private sealed class SymbolHandler(bool wait = false, bool valid = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://msdl.microsoft.com/download/symbols/Taskbar.pdb/ABCD1/Taskbar.pdb", request.RequestUri?.AbsoluteUri);
            if (wait)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(valid ? "Microsoft C/C++ MSF 7.00 test" : "invalid")
            };
        }
    }

    public void Dispose()
    {
        _directory.Delete(true);
    }
}
