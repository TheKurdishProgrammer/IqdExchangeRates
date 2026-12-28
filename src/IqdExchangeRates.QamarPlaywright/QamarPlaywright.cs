using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace IqdExchangeRates;

/// <summary>Optional browser integration for Qamar Alfajr.</summary>
public static class QamarPlaywrightExtensions
{
    /// <summary>Replace Qamar's HTTP lookup with a Chromium visit at most once per hour per host.</summary>
    public static IServiceCollection AddQamarPlaywright(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IQamarRateSource>(sp =>
            new HourlyQamarSource(sp.GetRequiredService<TimeProvider>(), QamarBrowser.FetchAsync));
        return services;
    }
}

internal sealed class HourlyQamarSource(TimeProvider clock, Func<CancellationToken, Task<decimal>> fetch)
    : IQamarRateSource
{
    private readonly object _gate = new();
    private DateTimeOffset _nextAttempt = DateTimeOffset.MinValue;

    public async Task<decimal?> GetSellPriceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (now < _nextAttempt) return null;
            // Reserve the slot before opening Chromium. Failed visits also count.
            _nextAttempt = now.AddHours(1);
        }

        return await fetch(cancellationToken);
    }
}

internal static class QamarBrowser
{
    internal const string Url = "https://qamaralfajr.com/production/exchange_rates.php";

    internal static async Task<decimal> FetchAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var playwright = await Playwright.CreateAsync();
        token.ThrowIfCancellationRequested();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            Timeout = 15000
        });
        token.ThrowIfCancellationRequested();
        var page = await browser.NewPageAsync();
        return await ReadPageAsync(page, token);
    }

    internal static async Task<decimal> ReadPageAsync(IPage page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var response = await page.GotoAsync(Url, new()
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = 20000
        }).WaitAsync(token);

        if (response is null || !response.Ok)
            throw new HttpRequestException($"Qamar Alfajr returned HTTP {response?.Status}.",
                null, response is null ? null : (System.Net.HttpStatusCode)response.Status);

        if (new Uri(page.Url).GetLeftPart(UriPartial.Authority) != "https://qamaralfajr.com")
            throw new InvalidOperationException("Unexpected Qamar Alfajr destination.");

        var title = await page.TitleAsync().WaitAsync(token);
        if (Regex.IsMatch(title, "just a moment|verify you are human|access denied|captcha",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Qamar Alfajr requires browser verification.");

        var sell = page.Locator("tr").Filter(new() { HasTextRegex = new Regex(@"\bIQD\b", RegexOptions.IgnoreCase) })
            .Locator("[data-qamar-rate-key$='-sell'][data-qamar-rate-value]").First;
        var value = await sell.GetAttributeAsync("data-qamar-rate-value", new() { Timeout = 5000 }).WaitAsync(token);
        if (value is null || !Regex.IsMatch(value, @"\A[0-9]{3},?[0-9]{3}(?:\.[0-9]+)?\z") ||
            !decimal.TryParse(value, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var price) || price is < 100000m or > 200000m)
            throw new InvalidOperationException("Invalid Qamar Alfajr sell quote for 100 USD.");

        return price;
    }
}
