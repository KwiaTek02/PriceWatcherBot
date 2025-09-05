using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using Microsoft.Playwright;

namespace PriceWatcherBot.Services.PriceProviders;

public class XKomPlaywrightProvider : IPriceProvider
{
    public int Priority => 5; 
    public bool CanHandle(string url)
    {
        var host = new Uri(url).Host.ToLowerInvariant();
        return host.Contains("x-kom") || host.Contains("xkom");
    }

    private static readonly Lazy<Task<IBrowser>> _browser = new(async () =>
    {
        var pw = await Playwright.CreateAsync();
        return await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    });

    public async Task<(bool success, string? title, decimal? price)> TryGetAsync(
        string url, IBrowsingContext _ctx, string userAgent, CancellationToken ct)
    {
        IBrowserContext? context = null;
        IPage? page = null;

        try
        {
            var browser = await _browser.Value;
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
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 20000
            });

            try
            {
                var rx = new Regex("(Akceptuj|Zgadzam|Zezwól|OK|Rozumiem|Przejdź)", RegexOptions.IgnoreCase);
                var btn = page.GetByRole(AriaRole.Button, new() { NameRegex = rx });
                if (await btn.IsVisibleAsync()) await btn.ClickAsync();
                else
                {
                    var lnk = page.GetByRole(AriaRole.Link, new() { NameRegex = rx });
                    if (await lnk.IsVisibleAsync()) await lnk.ClickAsync();
                }
            }
            catch {  }

            var title = await page.Locator("meta[property='og:title']").GetAttributeAsync("content")
                        ?? await page.TitleAsync();

            var metaPriceStr =
                   await page.Locator("meta[property='product:price:amount']").GetAttributeAsync("content")
                ?? await page.Locator("meta[property='product:sale_price:amount']").GetAttributeAsync("content")
                ?? await page.Locator("meta[name='twitter:data1']").GetAttributeAsync("content"); 

            var metaPrice = ParsePrice(metaPriceStr);
            if (metaPrice.HasValue) return (true, title, metaPrice);

            var scripts = await page.QuerySelectorAllAsync("script[type='application/ld+json']");
            foreach (var s in scripts)
            {
                var raw = await s.InnerTextAsync();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                try
                {
                    using var jdoc = JsonDocument.Parse(raw);
                    var (t, p) = ExtractFromJsonLd(jdoc.RootElement);
                    if (p.HasValue) return (true, t ?? title, p);
                }
                catch { }
            }

            var anyText =
                   await page.TextContentAsync("[data-testid*='price'], [data-automation*='price'], [class*='price'], [class*='Price']")
                ?? await page.TextContentAsync("body");
            var domPrice = ParsePriceFromText(anyText);
            if (domPrice.HasValue) return (true, title, domPrice);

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

    private static (string? title, decimal? price) ExtractFromJsonLd(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
            {
                var (t, p) = ExtractFromJsonLd(el);
                if (p.HasValue) return (t, p);
            }
            return (null, null);
        }
        if (root.ValueKind != JsonValueKind.Object) return (null, null);

        string? title = null;
        if (root.TryGetProperty("@type", out var tProp))
        {
            var type = tProp.ValueKind == JsonValueKind.String
                ? tProp.GetString()
                : tProp.ValueKind == JsonValueKind.Array
                    ? string.Join(",", tProp.EnumerateArray().Select(x => x.GetString()))
                    : null;

            if (type?.Contains("Product", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (root.TryGetProperty("name", out var n)) title = n.GetString();
                if (root.TryGetProperty("offers", out var offers))
                {
                    var p = ReadPriceFromOffers(offers);
                    if (p.HasValue) return (title, p);
                }
            }
        }

        foreach (var prop in root.EnumerateObject())
        {
            var v = prop.Value;
            if (v.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                var (t, p) = ExtractFromJsonLd(v);
                if (p.HasValue) return (t ?? title, p);
            }
        }
        return (title, null);
    }

    private static decimal? ReadPriceFromOffers(JsonElement offers)
    {
        if (offers.ValueKind == JsonValueKind.Object)
        {
            if (offers.TryGetProperty("price", out var p)) return ParsePriceElement(p);
            if (offers.TryGetProperty("lowPrice", out var lp)) return ParsePriceElement(lp);
            if (offers.TryGetProperty("priceSpecification", out var ps) &&
                ps.ValueKind == JsonValueKind.Object &&
                ps.TryGetProperty("price", out var p2))
                return ParsePriceElement(p2);
        }
        else if (offers.ValueKind == JsonValueKind.Array)
        {
            foreach (var off in offers.EnumerateArray())
            {
                var p = ReadPriceFromOffers(off);
                if (p.HasValue) return p;
            }
        }
        return null;
    }

    private static decimal? ParsePriceElement(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : null,
        JsonValueKind.String => ParsePrice(e.GetString()),
        _ => null
    };

    private static string Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Replace("\u00A0", "")    
             .Replace("\u202F", "")    
             .Replace("zł", "", StringComparison.OrdinalIgnoreCase)
             .Replace("PLN", "", StringComparison.OrdinalIgnoreCase)
             .Trim();
        s = s.Replace(",-", ".00");
        s = Regex.Replace(s, @"[^0-9\.,]", "");
        s = s.Replace(",", ".");
        if (s.EndsWith(".", StringComparison.Ordinal)) s += "00";
        return s;
    }

    private static decimal? ParsePrice(string? s)
        => decimal.TryParse(Clean(s), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static decimal? ParsePriceFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"\d[\d\s\u00A0\u202F]*([.,]\d{2})?");
        return m.Success ? ParsePrice(m.Value) : null;
    }
}
