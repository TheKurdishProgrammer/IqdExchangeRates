# Using IqdExchangeRates

The package registers a background service with a .NET host. It makes outbound HTTPS requests to public rate pages. It has no database, migrations, or provider credentials. Your callback owns any storage, notification, or business decision.

## Choose a rate

Each provider contributes at most one quote. The service converts prices for 100 USD to IQD per 1 USD. It also accepts a per-dollar price. Normalized prices must fall between 1,000 and 2,000 inclusive. This check happens **before** applying the markup.

| Example input | Highest | Average |
| --- | ---: | ---: |
| Provider A sells 100 USD for 160,000 IQD | 1,600 | 1,600 |
| Provider B sells 100 USD for 162,500 IQD | 1,625 | 1,625 |
| Selected market price | 1,625 | 1,612.5 |
| Markup of 500 IQD per 100 USD | +5 | +5 |
| Final IQD per USD | **1,630.00** | **1,617.50** |

These numbers are illustrative. The calculation uses decimal arithmetic and rounds only the final rate to two places, with midpoint ties going to the even digit. For example, 1,575.125 rounds to 1,575.12.

## Configure from appsettings.json

An ASP.NET Core application can bind the options during startup. Configuration changes take effect when you restart the host.

```json
{
  "IqdRates": {
    "IntervalMinutes": 15,
    "Mode": "Average",
    "MarkupPer100Usd": 500
  }
}
```

In an ASP.NET Core project with implicit usings enabled, this complete example keeps a thread-safe in-memory snapshot and returns it from a read-only endpoint. A successful check with fewer than two providers leaves the previous snapshot untouched. The endpoint returns HTTP 503 until a qualifying update arrives or when the last accepted update is over 30 minutes old.

```csharp
using IqdExchangeRates;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<LatestRate>();
builder.Services.AddIqdExchangeRates(
    options => builder.Configuration.GetSection("IqdRates").Bind(options),
    (services, update, token) =>
    {
        if (update.Providers.Count >= 2)
            services.GetRequiredService<LatestRate>().Set(update);

        return Task.CompletedTask;
    });

var app = builder.Build();
app.MapGet("/rates/iqd", (LatestRate rates) =>
{
    var quote = rates.Get();
    return quote is null || DateTimeOffset.UtcNow - quote.FetchedAtUtc > TimeSpan.FromMinutes(30)
        ? Results.StatusCode(503)
        : Results.Ok(quote);
});
app.Run();

sealed class LatestRate
{
    private RateUpdate? _latest;
    public RateUpdate? Get() => Volatile.Read(ref _latest);
    public void Set(RateUpdate quote) => Volatile.Write(ref _latest, quote);
}
```

The two-provider rule and the 30-minute limit are example application policies. The library calls you with any nonempty set of valid quotes. A fetch timestamp can help detect missed polls but cannot establish when the provider last changed its price.

## Use a scoped service

Register your handler with DI. The three-argument overload passes the current scope as the first argument. For example, put this registration before `builder.Build()` and supply your own implementation of `RateWriter.SaveAsync`.

```csharp
builder.Services.AddScoped<RateWriter>();
builder.Services.AddIqdExchangeRates(
    options => options.Mode = RateMode.Highest,
    async (services, update, token) =>
    {
        var writer = services.GetRequiredService<RateWriter>();
        await writer.SaveAsync(update.Rate, update.FetchedAtUtc, token);
    });
```

The scope is disposed when the callback completes. Await the write inside the callback and pass the token to cancellable operations. Repeated prices are delivered, so make the write idempotent if you only want one row per change. Multiple running instances poll independently and can write concurrently.

## Delivery and failure behavior

1. The host starts the first poll immediately. Each later tick starts another poll when the previous callback has completed. Missed ticks coalesce into one pending poll.
2. The client fetches all sources concurrently with a 30-second HTTP timeout. A timeout, HTTP error, missing field or out-of-range price excludes that source and logs a warning.
3. If at least one quote is usable, the callback receives one update. If none is usable, the service logs a warning and skips the callback. It never substitutes zero or replays an earlier quote.
4. A callback exception is logged. The service continues at the next tick without retrying that write. On shutdown the host cancels requests and signals the callback token.

## Provider coverage

| Source | Reading |
| --- | --- |
| [Borsa Erbil](https://t.me/s/Borsa_Erbil) | Most recent matching dollar/Erbil post in the public Telegram preview |
| [Qamar Alfajr](https://qamaralfajr.com/production/exchange_rates.php) | Sell value in the IQD row when the site returns the rate table |
| [Hatwan Exchange](https://hatwanexchange.com/) | USD sale value embedded in the page |

Qamar Alfajr has returned HTTP 403 to automated clients. The service skips its quote when that happens. Review the provider names in `update.Providers` and the host's logs when investigating missing prices. Public pages can change, return stale information, or become unavailable. Verify prices independently before relying on them for transactions.

## Optional browser integration

The core package uses HTTP by default. The companion package replaces only the Qamar lookup. See [the setup guide](qamar-playwright.md) for Chromium installation, hourly scheduling and limitations. The core callback receives only the current poll's successful quotes.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| No callbacks | Confirm the host is running and outbound HTTPS is available. Inspect logs for source failures. |
| Callback ran once | Keep the host alive. Check the interval and whether the previous callback has finished. |
| Rate seems 100 times too small | The output is per 1 USD. Multiply by 100 to display the price for 100 USD. |
| Markup seems too small | Enter 500 to add 5 IQD per USD. The input is a fixed amount per 100 USD. |
| Duplicate database records | Unchanged rates are delivered. Check for multiple instances and apply deduplication in your store. |
