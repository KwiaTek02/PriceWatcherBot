using AngleSharp;


namespace PriceWatcherBot.Services.PriceProviders;


public interface IPriceProvider
{
    int Priority { get; } 
    bool CanHandle(string url);
    Task<(bool success, string? title, decimal? price)> TryGetAsync(string url, IBrowsingContext ctx, string userAgent, CancellationToken ct);
}