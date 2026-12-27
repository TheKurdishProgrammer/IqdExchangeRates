namespace IqdExchangeRates;

/// <summary>Controls the poll frequency and how a rate is selected.</summary>
public sealed class ExchangeRateOptions
{
    /// <summary>Minutes between polls. The first poll runs when the host starts.</summary>
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>IQD added per 100 USD. For example, 500 increases the per-dollar rate by 5.</summary>
    public decimal MarkupPer100Usd { get; set; }

    /// <summary>How to combine the valid quotes for a poll.</summary>
    public RateMode Mode { get; set; } = RateMode.Highest;
}

/// <summary>How to combine prices from different providers.</summary>
public enum RateMode
{
    /// <summary>Use the highest valid price.</summary>
    Highest = 1,
    /// <summary>Use the arithmetic mean of all valid prices.</summary>
    Average = 2
}

/// <summary>A single provider's price in IQD per USD, before markup.</summary>
public sealed record ProviderRate(string Provider, decimal Rate);

/// <summary>Prices in IQD per USD and the time the readings were collected.</summary>
/// <param name="Rate">Final rate with markup, rounded to two decimal places.</param>
/// <param name="MarketRate">Selected market rate before markup and rounding.</param>
/// <param name="Providers">Valid quotes for this poll.</param>
/// <param name="FetchedAtUtc">Time the poll completed in UTC.</param>
public sealed record RateUpdate(decimal Rate, decimal MarketRate,
    IReadOnlyList<ProviderRate> Providers, DateTimeOffset FetchedAtUtc);