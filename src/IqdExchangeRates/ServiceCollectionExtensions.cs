using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace IqdExchangeRates;

/// <summary>Registers the exchange rate background service in a .NET host.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Invokes the callback once per successful poll, even when the rate is unchanged.</summary>
    public static IHttpClientBuilder AddIqdExchangeRates(this IServiceCollection services,
        Action<ExchangeRateOptions> configure, Func<RateUpdate, CancellationToken, Task> onRate)
    {
        ArgumentNullException.ThrowIfNull(onRate);
        return services.AddIqdExchangeRates(configure, (_, update, token) => onRate(update, token));
    }

    /// <summary>Provides a fresh DI scope for each callback. Await all work that uses the scope.</summary>
    public static IHttpClientBuilder AddIqdExchangeRates(this IServiceCollection services,
        Action<ExchangeRateOptions> configure, Func<IServiceProvider, RateUpdate, CancellationToken, Task> onRate)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(onRate);

        var options = new ExchangeRateOptions();
        configure(options);
        // PeriodicTimer accepts at most uint.MaxValue - 1 milliseconds.
        if (options.IntervalMinutes is < 1 or > (int)((uint.MaxValue - 1) / 60000))
            throw new ArgumentOutOfRangeException(nameof(options.IntervalMinutes));
        if (options.MarkupPer100Usd < 0)
            throw new ArgumentOutOfRangeException(nameof(options.MarkupPer100Usd));
        if (!Enum.IsDefined(options.Mode))
            throw new ArgumentOutOfRangeException(nameof(options.Mode));

        var settings = new PollSettings(TimeSpan.FromMinutes(options.IntervalMinutes),
            options.MarkupPer100Usd, options.Mode, onRate);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IHostedService>(sp =>
            ActivatorUtilities.CreateInstance<RatePoller>(sp, settings));

        return services.AddHttpClient<MarketClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        });
    }
}
