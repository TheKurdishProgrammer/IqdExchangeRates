# IqdExchangeRates

Get the Iraqi dinar price of one US dollar in a .NET 8 or later application. Configure a polling interval, choose the highest or average market quote, and receive the result in an async callback. Your application decides whether to display, store, or discard it.

[Usage guide](https://github.com/TheKurdishProgrammer/IqdExchangeRates/blob/main/docs/usage.md) · [Console example](https://github.com/TheKurdishProgrammer/IqdExchangeRates/tree/main/samples/ConsoleApp) · [Source](https://github.com/TheKurdishProgrammer/IqdExchangeRates) · [MIT license](https://github.com/TheKurdishProgrammer/IqdExchangeRates/blob/main/LICENSE)

## Quick start

Install the package in an ASP.NET Core app, worker, or console project.

```sh
dotnet add package IqdExchangeRates
```

For a console project, also install the .NET Generic Host.

```sh
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

Use this complete `Program.cs` in a console app with implicit usings. In an existing host, copy the `AddIqdExchangeRates` call before `builder.Build()` and import `IqdExchangeRates`.

```csharp
using IqdExchangeRates;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddIqdExchangeRates(options =>
{
    options.IntervalMinutes = 15;
    options.Mode = RateMode.Average;
    options.MarkupPer100Usd = 500m;
}, (update, token) =>
{
    Console.WriteLine($"{update.FetchedAtUtc:u}  {update.Rate:F2} IQD per USD " +
                      $"from {update.Providers.Count} provider(s)");
    return Task.CompletedTask;
});

await builder.Build().RunAsync();
```

The service checks immediately when the host starts, then every 15 minutes in this example. It delivers each successful result, even if the price hasn't changed. Keep the host running to receive updates.

## Configuration

| Option | Default | Meaning |
| --- | --- | --- |
| `IntervalMinutes` | `60` | Whole minutes between checks, from 1 to 71,582. |
| `Mode` | `RateMode.Highest` | Select the highest valid quote, or use `RateMode.Average` for the arithmetic mean. |
| `MarkupPer100Usd` | `0m` | Nonnegative IQD added per **100 USD**. A markup of 500 adds 5 IQD per dollar. |

**Example** — With quotes of 1,600 and 1,620 IQD per dollar and a markup of 500 per 100 USD, average mode returns **1,615.00**. Highest mode returns **1,625.00**. The service rounds once, after markup, to two decimal places using midpoint-to-even rounding.

## Callback data

| `RateUpdate` property | Value |
| --- | --- |
| `Rate` | Final IQD per USD, including markup |
| `MarketRate` | Selected price before markup and rounding |
| `Providers` | Valid quotes for this check, each with `Provider` and `Rate` |
| `FetchedAtUtc` | UTC time the check completed, which can differ from the source's publication time |

Need a database or another scoped dependency? Use the overload `(services, update, token) => ...`. The service creates a new DI scope for each poll. Await your work before returning and pass the cancellation token through to your handler.

## Provider availability

Each poll requests Borsa Erbil's Telegram preview, Qamar Alfajr and Hatwan Exchange concurrently. The service excludes failed requests and prices outside 1,000–2,000 IQD per USD. A single valid quote is enough to trigger a callback. If all sources fail, the service logs a warning and waits for the next poll.

Qamar Alfajr can return HTTP 403 to automated clients. Check `Providers` to see which sources contributed. Public pages can change or show stale prices. The [usage guide](https://github.com/TheKurdishProgrammer/IqdExchangeRates/blob/main/docs/usage.md) shows how to require two sources and reject old snapshots in an ASP.NET Core endpoint.

### Optional Qamar browser provider

Version 1.1.0 adds a separate `IqdExchangeRates.QamarPlaywright` package. Register `builder.Services.AddQamarPlaywright();` to replace the Qamar HTTP request with an hourly Chromium visit. The callback stays the same. The browser also received HTTP 403 in live testing, so check `update.Providers` before relying on a Qamar price.

See `docs/qamar-playwright.md` in the repository or the core package for installation and scheduling. The default installation has no Playwright dependency.

## Run from source

From the repository root with a .NET SDK that supports .NET 8, run the following commands. Tests use simulated providers and time. The sample contacts live providers.

```sh
dotnet test -c Release
dotnet pack -c Release -o artifacts
dotnet run --project samples/ConsoleApp
```

The NuGet package includes this README, the usage guide, the MIT license and XML documentation for IntelliSense.
