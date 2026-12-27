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