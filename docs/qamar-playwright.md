# Qamar Alfajr with Playwright

Use this optional provider when you have permission to read Qamar Alfajr's published IQD sell price with an automated browser. Each running host makes at most one browser visit per hour. The other sources follow your application's polling interval.

**Live access is unverified.** The public page returned HTTP 403 during the live Chromium test. The browser test verifies parsing with a simulated page. It does not establish that a live site will serve the rate table.

## Install

For a local build, run `dotnet pack -c Release -o artifacts` in the repository, then add the absolute path of `artifacts` as a local NuGet source alongside NuGet.org. Both 1.1.0 packages must be available.

Add the companion package to a .NET 8 or later host. It brings in IqdExchangeRates and Microsoft.Playwright. Build the **application** first, then install the matching Chromium headless shell under the account that runs it.

```sh
dotnet add package IqdExchangeRates.QamarPlaywright --version 1.1.0
dotnet build -c Release
pwsh bin/Release/net8.0/playwright.ps1 install chromium --only-shell
```

If the app references IqdExchangeRates directly, update that reference to 1.1.0 too. Adjust the output path for your target framework. See [Playwright browser installation](https://playwright.dev/dotnet/docs/browsers) for system dependencies, containers and shared browser locations. Install browser binaries during setup and again when upgrading Playwright.

## Register

Add `builder.Services.AddQamarPlaywright();` alongside the existing rate registration. A console app also needs Microsoft.Extensions.Hosting.

```csharp
using IqdExchangeRates;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddQamarPlaywright();
builder.Services.AddIqdExchangeRates(options =>
{
    options.IntervalMinutes = 60;
    options.Mode = RateMode.Average;
    options.MarkupPer100Usd = 500m;
}, (update, token) =>
{
    Console.WriteLine($"Final rate: {update.Rate:F2} IQD per USD");
    foreach (var quote in update.Providers)
        Console.WriteLine($"{quote.Provider}: {quote.Rate:F2}");
    return Task.CompletedTask;
});

await builder.Build().RunAsync();
```

## Scheduling and availability

- Registration replaces the default Qamar HTTP request for the host. There is no second request or fallback to HTTP. No browser is used by the core package alone.
- On the first poll and the first eligible poll after an hour, the provider opens a fresh headless Chromium instance, reads the IQD row's sell quote per 100 USD and closes the browser. The callback receives prices per **one USD**.
- The hourly limit includes failures. At shorter polling intervals, intervening callbacks use only the other available providers. No previous Qamar quote is replayed. For consistent source coverage, use an interval of at least 60 minutes and check the provider list.
- The schedule is in memory. Restarting the host resets it. Run one polling instance if you have multiple application replicas or frequently restart processes.
- A missing browser, HTTP error, browser verification challenge or missing sell field skips Qamar for that poll. Check the host logs. If all providers fail, the callback is skipped. Provider availability and the freshness of public quotes can vary.

## Test locally

The browser test supplies its own HTML and makes no request to a live provider. In PowerShell, from the source repository, run

```powershell
dotnet build -c Release
pwsh tests/IqdExchangeRates.Tests/bin/Release/net8.0/playwright.ps1 install chromium --only-shell
$env:IQD_TEST_CHROMIUM = '1'
dotnet test -c Release --no-build
```

[Source](https://github.com/TheKurdishProgrammer/IqdExchangeRates) · [Core usage guide](https://github.com/TheKurdishProgrammer/IqdExchangeRates/blob/main/docs/usage.md)
