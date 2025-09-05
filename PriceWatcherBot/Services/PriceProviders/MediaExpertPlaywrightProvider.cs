using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PriceWatcherBot.Services.PriceProviders;

namespace PriceWatcherBot.Services.PriceProviders;

public class MediaExpertPlaywrightProvider : IPriceProvider
{
    public int Priority => 5; 
    public bool CanHandle(string url)
        => new Uri(url).Host.Contains("mediaexpert", StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<Task<IBrowser>> _browser = new(async () =>
    {
        var pw = await Playwright.CreateAsync();
        return await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
    });

    public async Task<(bool success, string? title, decimal? price)> TryGetAsync(
        string url, AngleSharp.IBrowsingContext _ctx, string userAgent, CancellationToken ct)
    {
        IBrowser? browser = null;
        IBrowserContext? context = null;
        IPage? page = null;

        try
        {
            browser = await _browser.Value;

            context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "pl-PL",
                UserAgent = string.IsNullOrWhiteSpace(userAgent)
                    ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
                    : userAgent
            });
            page = await context.NewPageAsync();

            await page.GotoAsync(url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.NetworkIdle,
                Timeout = 30000
            });

            var metaTitle = await page.Locator("meta[property='og:title']").GetAttributeAsync("content");
            var title = metaTitle ?? await page.TitleAsync();

            var metaPriceStr = await page.Locator("meta[property='product:price:amount'], meta[itemprop='price']")
                                        .GetAttributeAsync("content");
            var metaPrice = Parse(metaPriceStr);
            if (metaPrice.HasValue) return (true, title, metaPrice);

            var scriptHandles = await page.QuerySelectorAllAsync("script[type='application/ld+json']");
            foreach (var el in scriptHandles)
            {
                var raw = await el.InnerTextAsync();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                try
                {
                    using var jdoc = JsonDocument.Parse(raw);
                    var price = ExtractJsonLdPrice(jdoc.RootElement, out var t2);
                    if (price.HasValue) return (true, t2 ?? title, price);
                }
                catch { }
            }

            var whole = await page.TextContentAsync(".price-box .main-price .whole")
                        ?? await page.TextContentAsync(".prices .main-price .whole")
                        ?? await page.TextContentAsync("span.whole");

            var cents = await page.TextContentAsync(".price-box .main-price .cents")
                        ?? await page.TextContentAsync(".prices .main-price .cents")
                        ?? "00";

            var domPrice = Parse($"{San(whole)}.{San(cents)}");
            if (domPrice.HasValue) return (true, title, domPrice);

            var anyPriceText = await page.TextContentAsync("[class*='price']");
            if (!string.IsNullOrWhiteSpace(anyPriceText))
            {
                var m = Regex.Match(anyPriceText, @"\d[\d\s\u00A0]*([.,]\d{2})");
                if (m.Success)
                {
                    var p = Parse(m.Value);
                    if (p.HasValue) return (true, title, p);
                }
            }

            return (false, null, null);
        }
        catch
        {
            return (false, null, null);
        }
        finally
        {
            if (page != null) await page.CloseAsync();
            if (context != null) await context.CloseAsync();
        }
    }

    private static string San(string? s) => (s ?? "").Replace("\u00A0", "").Replace(" ", "");

    private static decimal? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Replace("\u00A0", "").Replace(" ", "").Replace(",", ".");
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static decimal? ExtractJsonLdPrice(JsonElement root, out string? title)
    {
        title = null;

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
            {
                var p = ExtractJsonLdPrice(el, out var t);
                if (p.HasValue) { title = t; return p; }
            }
            return null;
        }
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("name", out var n)) title = n.GetString();

        if (root.TryGetProperty("offers", out var offers))
        {

            if (offers.ValueKind == JsonValueKind.Object)
            {
                if (offers.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.String)
                    return Parse(p.GetString());
                if (offers.TryGetProperty("lowPrice", out var lp))
                    return Parse(lp.GetString());
            }
            else if (offers.ValueKind == JsonValueKind.Array)
            {
                foreach (var off in offers.EnumerateArray())
                {
                    if (off.ValueKind != JsonValueKind.Object) continue;
                    if (off.TryGetProperty("price", out var p2) && p2.ValueKind == JsonValueKind.String)
                        return Parse(p2.GetString());
                }
            }
        }
        return null;
    }
}
