using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace IqdExchangeRates;

/// <summary>Replaces the default HTTP lookup of Qamar Alfajr's IQD sell price.</summary>
public interface IQamarRateSource
{
    /// <summary>Return the quote for 100 USD or null when no new quote is available.</summary>
    Task<decimal?> GetSellPriceAsync(CancellationToken cancellationToken);
}

internal sealed class MarketClient(HttpClient client, ILogger<MarketClient> logger,
    IQamarRateSource? qamar = null)
{
    private const decimal MinValidRate = 1000m;
    private const decimal MaxValidRate = 2000m;

    public async Task<IReadOnlyList<ProviderRate>> FetchAsync(CancellationToken cancellationToken)
    {
        var reads = await Task.WhenAll(
            ReadAsync("Telegram Borsa_Erbil", "https://t.me/s/Borsa_Erbil", ParseTelegram, cancellationToken),
            qamar is null
                ? ReadAsync("Qamar Alfajr", "https://qamaralfajr.com/production/exchange_rates.php", ParseQamar, cancellationToken)
                : ReadAsync("Qamar Alfajr", qamar.GetSellPriceAsync, cancellationToken),
            ReadAsync("Hatwan Exchange", "https://hatwanexchange.com/", ParseHatwan, cancellationToken));

        return reads.OfType<ProviderRate>().ToArray();
    }

    private Task<ProviderRate?> ReadAsync(string name, string url,
        Func<string, decimal> parse, CancellationToken cancellationToken) =>
        ReadAsync(name, async token => parse(await client.GetStringAsync(url, token)), cancellationToken);

    private async Task<ProviderRate?> ReadAsync(string name,
        Func<CancellationToken, Task<decimal?>> fetch, CancellationToken cancellationToken)
    {
        try
        {
            var raw = await fetch(cancellationToken);
            return raw.HasValue ? new ProviderRate(name, Normalize(raw.Value)) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Market source {Source} failed", name);
            return null;
        }
    }

    // Sources quote 100 USD; accept a per-1-USD quote too in case a source switches.
    private static decimal Normalize(decimal raw)
    {
        var rate = raw >= MinValidRate * 100 && raw <= MaxValidRate * 100 ? raw / 100 : raw;
        if (rate < MinValidRate || rate > MaxValidRate)
            throw new InvalidOperationException($"Rate {raw} is outside the valid range ({MinValidRate}-{MaxValidRate} per 1 USD)");
        return rate;
    }

    // Public channel web preview. Takes the newest post shaped like
    // "دۆلار 💵 هەولێر 163,000" (Dollar, Erbil, price of 100 USD).
    private static decimal ParseTelegram(string html)
    {
        var messages = Regex.Matches(html,
            "<div class=\"tgme_widget_message_text[^\"]*\"[^>]*>(.*?)</div>",
            RegexOptions.Singleline);

        foreach (var message in messages.Cast<Match>().Reverse())
        {
            var text = WebUtility.HtmlDecode(Regex.Replace(message.Groups[1].Value, "<[^>]+>", " "));
            if (!text.Contains("دۆلار") || !text.Contains("هەولێر")) continue;

            var number = Regex.Match(text, @"\d{1,3}(?:,\d{3})+|\d{4,6}");
            if (number.Success) return ParseNumber(number.Value);
        }

        throw new InvalidOperationException("No dollar/Erbil price post found");
    }

    // Server-rendered table; the IQD row carries the sell price in
    // data-qamar-rate-key='currency-N-sell' data-qamar-rate-value='162500.0000'.
    private static decimal ParseQamar(string html)
    {
        var iqdRow = html.Split("<tr").FirstOrDefault(row => row.Contains("IQD"))
            ?? throw new InvalidOperationException("IQD row not found");

        var sell = Regex.Match(iqdRow,
            @"data-qamar-rate-key=['""][^'""]*-sell['""]\s+data-qamar-rate-value=['""]([\d.,]+)['""]");
        if (!sell.Success) throw new InvalidOperationException("IQD sell value not found");

        return ParseNumber(sell.Groups[1].Value);
    }

    // Inertia.js page: the rates are JSON in <div id="app" data-page="...">,
    // props.currencies[] with currency_code "USD" and its "sale" price.
    private static decimal ParseHatwan(string html)
    {
        var page = Regex.Match(html, "data-page=\"([^\"]*)\"");
        if (!page.Success) throw new InvalidOperationException("data-page not found");

        using var json = JsonDocument.Parse(WebUtility.HtmlDecode(page.Groups[1].Value));
        var currencies = json.RootElement.GetProperty("props").GetProperty("currencies");
        foreach (var currency in currencies.EnumerateArray())
        {
            if (!currency.TryGetProperty("currency_code", out var code) ||
                !string.Equals(code.GetString(), "USD", StringComparison.OrdinalIgnoreCase))
                continue;

            var sale = currency.GetProperty("sale");
            return sale.ValueKind == JsonValueKind.String ? ParseNumber(sale.GetString()!) : sale.GetDecimal();
        }
        throw new InvalidOperationException("USD currency not found");
    }

    private static decimal ParseNumber(string value) =>
        decimal.Parse(value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture);
}
