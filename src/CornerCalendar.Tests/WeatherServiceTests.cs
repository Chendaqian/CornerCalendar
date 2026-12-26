using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.IO;
using Xunit;

namespace CornerCalendar.Tests;

public class WeatherServiceTests
{
    [Fact]
    public async Task SynchronousCompletionAllowsRetryAndPersistsBatch()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        WeatherCache cache = new(path);
        TestProvider provider = new();
        try
        {
            Assert.Null(await cache.GetWeatherAsync(provider, "A", 30, true, default));
            provider.ReturnWeather = true;
            await cache.RefreshAllAsync(provider, ["A", "B", "a"], default);
            Assert.Equal(3, provider.Calls);

            WeatherCache reloaded = new(path);
            Assert.Equal("A", (await reloaded.GetWeatherAsync(provider, "A", 30, false, default))?.City);
            Assert.Equal("B", (await reloaded.GetWeatherAsync(provider, "B", 30, false, default))?.City);
            Assert.Equal(3, provider.Calls);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task CancellingOneWaiterDoesNotCancelTheSharedRequest()
    {
        WeatherCache cache = new(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"));
        TestProvider provider = new() { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using CancellationTokenSource source = new();
        Task<WeatherInfo?> first = cache.GetWeatherAsync(provider, "A", 30, true, source.Token);
        Task<WeatherInfo?> second = cache.GetWeatherAsync(provider, "A", 30, true, default);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(provider.Token.IsCancellationRequested);
        Assert.Equal(1, provider.Calls);
        provider.Pending.SetResult(null);
        Assert.Null(await second);
        await cache.GetWeatherAsync(provider, "A", 30, true, default);
        Assert.Equal(2, provider.Calls);
    }

    private sealed class TestProvider : IWeatherProvider
    {
        public WeatherProviderKind Kind => WeatherProviderKind.OpenMeteo;
        public string CacheIdentity => "test";
        public int Calls { get; private set; }
        public bool ReturnWeather { get; set; }
        public TaskCompletionSource<WeatherInfo?>? Pending { get; init; }
        public CancellationToken Token { get; private set; }

        public Task<WeatherInfo?> GetWeatherAsync(string? cityName, CancellationToken cancellationToken)
        {
            Calls++;
            Token = cancellationToken;

            return Pending?.Task ?? Task.FromResult(ReturnWeather
                ? new WeatherInfo(cityName!, 0, string.Empty, WeatherIconKind.Unknown, 0, 0, 0, 0, 0, 0, 0, 0, [])
                : null);
        }
    }

    [Fact]
    public async Task AlreadyCancelledCallerDoesNotStartRefresh()
    {
        WeatherProviderOptions options = WeatherProviderOptions.Default with { Kind = WeatherProviderKind.QWeather };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WeatherService.GetWeatherAsync("取消测试", new CancellationToken(true), options, forceRefresh: true));
    }
}