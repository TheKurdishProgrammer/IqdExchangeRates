using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace IqdExchangeRates.Tests;

public class RatePollerTests
{
    private static string Quotes(string host) => host switch
    {
        "t.me" => """
            <div class="tgme_widget_message_text">دۆلار هەولێر 154,000</div>
            <div class="tgme_widget_message_text">دۆلار <b>هەولێر</b> 160,000</div>
            """,
        "qamaralfajr.com" => """{"ok":true,"rates":{"currency-1-sell":{"value":"162500.000000000000","display":"162,500"},"currency-1-buy":{"value":"162000.000000000000","display":"162,000"},"currency-5-sell":{"value":"127.000000000000","display":"127"}}}""",
        "hatwanexchange.com" => "<div data-page=\"" +
            WebUtility.HtmlEncode("""{"props":{"currencies":[{"currency_code":"USD","sale":"165,000"}]}}""") + "\"></div>",
        _ => throw new InvalidOperationException(host)
    };

    [Theory]
    [InlineData(RateMode.Highest, 1650)]
    [InlineData(RateMode.Average, 1625)]
    public async Task StartAsync_ValidQuotes_SelectsRateAndAppliesMarkup(RateMode mode, int expected)
    {
        RateUpdate? received = null;
        var services = new ServiceCollection();
        services.AddIqdExchangeRates(o =>
        {
            o.Mode = mode;
            o.MarkupPer100Usd = 500;
        }, (update, _) =>
        {
            received = update;
            return Task.CompletedTask;
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(Quotes));

        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        Assert.NotNull(received);
        Assert.Equal(3, received.Providers.Count);
        Assert.Equal(expected, received.MarketRate);
        Assert.Equal(expected + 5m, received.Rate);
        await job.StopAsync(default);
    }

    [Fact]
    public async Task StartAsync_QamarAlfajr_UsesLiveJsonUrlAndCurrency1Sell()
    {
        var services = new ServiceCollection();
        RateUpdate? received = null;
        HttpRequestMessage? qamarRequest = null;
        services.AddIqdExchangeRates(_ => { }, (update, _) =>
        {
            received = update;
            return Task.CompletedTask;
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(req =>
        {
            if (req.RequestUri!.Host != "qamaralfajr.com") return "";
            qamarRequest = req;
            return Quotes(req.RequestUri.Host);
        }));

        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        await job.StopAsync(default);
        Assert.NotNull(qamarRequest);
        Assert.Equal("https://qamaralfajr.com/System/production/live/exchange_rates_data.php",
            qamarRequest.RequestUri!.AbsoluteUri);
        Assert.Contains("application/json", qamarRequest.Headers.Accept.ToString());
        Assert.Contains("en-US", qamarRequest.Headers.AcceptLanguage.ToString());
        Assert.NotNull(received);
        Assert.Equal("Qamar Alfajr", Assert.Single(received.Providers).Provider);
        Assert.Equal(1625m, received.Rate);
    }

    [Fact]
    public async Task StartAsync_QamarAlfajrOkFalse_SkipsQamarQuote()
    {
        var services = new ServiceCollection();
        RateUpdate? received = null;
        services.AddIqdExchangeRates(_ => { }, (update, _) =>
        {
            received = update;
            return Task.CompletedTask;
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(host => host == "qamaralfajr.com"
            ? """{"ok":false,"rates":{"currency-1-sell":{"value":"162500.000000000000","display":"162,500"}}}"""
            : Quotes(host)));

        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        await job.StopAsync(default);
        Assert.NotNull(received);
        Assert.Equal(2, received.Providers.Count);
        Assert.DoesNotContain(received.Providers, p => p.Provider == "Qamar Alfajr");
    }
    [Fact]
    public async Task PollAsync_InvalidAndMissingQuotes_SkipsEmptyPollThenUsesValidPricesOnly()
    {
        var clock = new TestClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        var result = new TaskCompletionSource<RateUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool recovered = false;
        services.AddIqdExchangeRates(o => o.Mode = RateMode.Average, (update, _) =>
        {
            result.SetResult(update);
            return Task.CompletedTask;
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(host => host switch
        {
            "t.me" => throw new HttpRequestException(),
            "qamaralfajr.com" => Quotes(host).Replace("162500", "209000"),
            _ => recovered ? Quotes(host).Replace("165,000", "1575.125") : "missing"
        }));

        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        Assert.False(result.Task.IsCompleted);
        Assert.Equal(TimeSpan.FromMinutes(60), clock.Interval);
        recovered = true;
        clock.Tick();
        var received = await result.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Single(received.Providers);
        Assert.Equal(1575.12m, received.Rate);
        await job.StopAsync(default);
    }

    [Fact]
    public async Task PollAsync_RepeatedRate_AwaitsCallbackAndRecoversAfterFailureWithNewScope()
    {
        var clock = new TestClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped(_ => new object());
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<(object Scope, decimal Rate)>();
        services.AddIqdExchangeRates(o => o.IntervalMinutes = 7, async (scope, update, token) =>
        {
            calls.Add((scope.GetRequiredService<object>(), update.Rate));
            if (calls.Count == 1)
            {
                await release.Task.WaitAsync(token);
                throw new InvalidOperationException("Callback failed");
            }
            completed.SetResult();
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(Quotes));

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        Assert.Equal(TimeSpan.FromMinutes(7), clock.Interval);
        clock.Tick();
        Assert.Single(calls);
        release.SetResult();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await job.StopAsync(default);
        Assert.Equal(2, calls.Count);
        Assert.Equal(calls[0].Rate, calls[1].Rate);
        Assert.NotSame(calls[0].Scope, calls[1].Scope);
    }

    [Fact]
    public async Task StopAsync_CallbackInProgress_CancelsCallback()
    {
        var services = new ServiceCollection();
        CancellationToken callbackToken = default;
        services.AddIqdExchangeRates(_ => { }, (_, token) =>
        {
            callbackToken = token;
            return Task.Delay(Timeout.Infinite, token);
        }).ConfigurePrimaryHttpMessageHandler(() => new FakeHttp(Quotes));
        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        await job.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(callbackToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData(0, 0, RateMode.Highest)]
    [InlineData(int.MaxValue, 0, RateMode.Highest)]
    [InlineData(5, -1, RateMode.Average)]
    [InlineData(1, 0, (RateMode)42)]
    public void Register_InvalidSettings_Throws(int minutes, int markup, RateMode mode)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddIqdExchangeRates(o =>
        {
            o.IntervalMinutes = minutes;
            o.MarkupPer100Usd = markup;
            o.Mode = mode;
        }, (_, _) => Task.CompletedTask));
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string> _respond;
        public FakeHttp(Func<string, string> respond) => _respond = req => respond(req.RequestUri!.Host);
        public FakeHttp(Func<HttpRequestMessage, string> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.Host == "qamaralfajr.com" &&
                    request.RequestUri.AbsoluteUri != "https://qamaralfajr.com/System/production/live/exchange_rates_data.php"
                    ? "" : _respond(request))
            });
    }

    private sealed class TestClock : TimeProvider
    {
        private Action? _tick;
        public TimeSpan Interval { get; private set; }
        public void Tick() => _tick?.Invoke();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interval = period;
            _tick = () => callback(state);
            return new ManualTimer();
        }

        private sealed class ManualTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}