using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;
using Xunit;

namespace IqdExchangeRates.Tests;

public class QamarPlaywrightTests
{
    [Fact]
    public async Task HourlySource_SkipsConcurrentAndEarlyPolls_ResumesAtOneHour()
    {
        var clock = new ManualClock();
        var pending = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var source = new HourlyQamarSource(clock, _ =>
        {
            Interlocked.Increment(ref calls);
            return pending.Task;
        });

        var first = source.GetSellPriceAsync(default);
        Assert.Null(await source.GetSellPriceAsync(default));
        pending.SetResult(162500m);
        Assert.Equal(162500m, await first);
        clock.Advance(59);
        Assert.Null(await source.GetSellPriceAsync(default));
        clock.Advance(1);
        Assert.Equal(162500m, await source.GetSellPriceAsync(default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task HourlySource_FailureAlsoConsumesSlot()
    {
        var source = new HourlyQamarSource(new ManualClock(), _ => throw new HttpRequestException());
        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetSellPriceAsync(default));
        Assert.Null(await source.GetSellPriceAsync(default));
    }

    [Fact]
    public async Task Register_UsesOneSourceAcrossScopes()
    {
        var services = new ServiceCollection().AddQamarPlaywright();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var source = provider.GetRequiredService<IQamarRateSource>();
        Assert.IsType<HourlyQamarSource>(source);
        Assert.Same(source, scope.ServiceProvider.GetRequiredService<IQamarRateSource>());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.GetSellPriceAsync(new CancellationToken(true)));
    }

    [Theory]
    [InlineData(true, 1612.5)]
    [InlineData(false, 1600)]
    public async Task PollAsync_UsesSingleQamarSourceAndKeepsOtherProviders(bool success, decimal expected)
    {
        var handler = new OtherProviders();
        var services = new ServiceCollection();
        services.AddSingleton<IQamarRateSource>(new HourlyQamarSource(new ManualClock(), _ =>
            success ? Task.FromResult(162500m) : throw new HttpRequestException("Forbidden")));
        var result = new TaskCompletionSource<RateUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddIqdExchangeRates(o => o.Mode = RateMode.Average, (update, _) =>
        {
            result.SetResult(update);
            return Task.CompletedTask;
        }).ConfigurePrimaryHttpMessageHandler(() => handler);

        await using var provider = services.BuildServiceProvider();
        var job = provider.GetRequiredService<IHostedService>();
        await job.StartAsync(default);
        var update = await result.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await job.StopAsync(default);
        Assert.False(handler.QamarRequested);
        Assert.Equal(expected, update.Rate);
        Assert.Equal(success, update.Providers.Any(p => p.Provider == "Qamar Alfajr"));
    }

    [ChromiumFact]
    public async Task ReadPageAsync_RenderedTable_SelectsOnlyIqdSellAndRejectsBlockedPages()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var status = 200;
        var html = """
            <table><tr><td>EUR</td><td data-qamar-rate-key="currency-1-sell" data-qamar-rate-value="177000"></td></tr>
            <tr><td>IQD</td><td data-qamar-rate-key="currency-2-buy" data-qamar-rate-value="161000"></td>
            <td data-qamar-rate-key="currency-2-sell"></td></tr></table>
            <script>setTimeout(() => document.querySelector('[data-qamar-rate-key="currency-2-sell"]')
                .setAttribute('data-qamar-rate-value', '162,500.00'), 50)</script>
            """;
        await page.RouteAsync("**/*", route => route.FulfillAsync(new()
        {
            Status = status, ContentType = "text/html", Body = html
        }));

        Assert.Equal(162500m, await QamarBrowser.ReadPageAsync(page, default));
        html = html.Replace("162,500.00", "16,2500.00");
        await Assert.ThrowsAsync<InvalidOperationException>(() => QamarBrowser.ReadPageAsync(page, default));
        html = html.Replace("16,2500.00", "162500.0000");
        Assert.Equal(162500m, await QamarBrowser.ReadPageAsync(page, default));
        html = "<title>Just a moment...</title>" + html;
        await Assert.ThrowsAsync<InvalidOperationException>(() => QamarBrowser.ReadPageAsync(page, default));
        status = 403;
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => QamarBrowser.ReadPageAsync(page, default));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    private sealed class ChromiumFactAttribute : FactAttribute
    {
        public ChromiumFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("IQD_TEST_CHROMIUM") != "1")
                Skip = "Set IQD_TEST_CHROMIUM=1 after installing Playwright Chromium.";
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int minutes) => _now = _now.AddMinutes(minutes);
    }

    private sealed class OtherProviders : HttpMessageHandler
    {
        public bool QamarRequested { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var host = request.RequestUri!.Host;
            if (host == "qamaralfajr.com") QamarRequested = true;
            var text = host == "t.me"
                ? """<div class="tgme_widget_message_text">دۆلار هەولێر 160,000</div>"""
                : "";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
        }
    }
}
