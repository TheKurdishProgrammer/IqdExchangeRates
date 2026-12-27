using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IqdExchangeRates;

internal sealed record PollSettings(TimeSpan Interval, decimal MarkupPer100Usd, RateMode Mode,
    Func<IServiceProvider, RateUpdate, CancellationToken, Task> OnRate);

internal sealed class RatePoller(PollSettings settings, IServiceScopeFactory scopes,
    TimeProvider clock, ILogger<RatePoller> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(settings.Interval, clock);
        try
        {
            do
            {
                try
                {
                    await PollAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "IQD rate poll or callback failed. Continuing on the next tick.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stopped during a request, callback or timer wait.
        }
    }

    private async Task PollAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<MarketClient>();
        var rates = await client.FetchAsync(token);
        token.ThrowIfCancellationRequested();
        if (rates.Count == 0)
        {
            logger.LogWarning("No valid IQD/USD quotes. Skipping this callback.");
            return;
        }

        var market = settings.Mode == RateMode.Average
            ? rates.Average(q => q.Rate)
            : rates.Max(q => q.Rate);
        var final = Math.Round(market + settings.MarkupPer100Usd / 100m, 2, MidpointRounding.ToEven);
        var update = new RateUpdate(final, market, rates, clock.GetUtcNow());
        await settings.OnRate(scope.ServiceProvider, update, token);
    }
}