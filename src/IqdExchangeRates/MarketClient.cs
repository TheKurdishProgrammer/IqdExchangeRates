using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace IqdExchangeRates;

internal sealed class MarketClient(HttpClient client, ILogger<MarketClient> logger)
{
    private const decimal MinValidRate = 1000m;
    private const decimal MaxValidRate = 2000m;

    public async Task<IReadOnlyList<ProviderRate>> FetchAsync(CancellationToken cancellationToken)
    {
        var reads = await Task.WhenAll(
            ReadAsync("Telegram Borsa_Erbil", "https://t.me/s/Borsa_Erbil", ParseTelegram, cancellationToken),
            ReadAsync("Qamar Alfajr",
                "https://qamaralfajr.com/System/production/live/exchange_rates_data.php",
                ParseQamar, cancellationToken,
                static req =>
                {
                    req.Headers.Accept.ParseAdd("application/json, text/plain, */*");
                    req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                }),
            ReadAsync("Hatwan Exchange", "https://hatwanexchange.com/", ParseHatwan, cancellationToken));

        return reads.OfType<ProviderRate>().ToArray();
    }

    private async Task<ProviderRate?> ReadAsync(string name, string url,
        Func<string, decimal> parse, CancellationToken cancellationToken,
        Action<HttpRequestMessage>? configure = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            configure?.Invoke(request);
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var raw = parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return new ProviderRate(name, Normalize(raw));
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

    // Live JSON endpoint: {"ok":true,"rates":{"currency-1-sell":{"value":"168750.000000000000","display":"168,750"},...}}
    // currency-1 is the IQD/USD pair.
    private static decimal ParseQamar(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Qamar Alfajr response did not indicate success");

        var sell = root.GetProperty("rates").GetProperty("currency-1-sell").GetProperty("value");
        return sell.ValueKind == JsonValueKind.String ? ParseNumber(sell.GetString()!) : sell.GetDecimal();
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
