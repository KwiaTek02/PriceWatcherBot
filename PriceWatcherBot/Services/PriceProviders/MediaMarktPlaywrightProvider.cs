using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace PriceWatcherBot.Services.PriceProviders;

public class MediaMarktPlaywrightProvider : IPriceProvider
{
    private readonly ILogger<MediaMarktPlaywrightProvider> _log;
    public MediaMarktPlaywrightProvider(ILogger<MediaMarktPlaywrightProvider> log) => _log = log;

    public int Priority => 5; 
    public bool CanHandle(string url)
        => new Uri(url).Host.Contains("mediamarkt", StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<Task<IBrowser>> _browser = new(async () =>
    {
        var pw = await Playwright.CreateAsync();
        return await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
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
            page.SetDefaultTimeout(15000);

            await page.GotoAsync(url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 20000
            });

            try
            {
                var rx = new Regex("(Akceptuj|Zgadzam|Zezwól|OK|Przejdź)", RegexOptions.IgnoreCase);
                var btn = page.GetByRole(AriaRole.Button, new() { NameRegex = rx });
                if (await btn.IsVisibleAsync()) await btn.ClickAsync();
                var lnk = page.GetByRole(AriaRole.Link, new() { NameRegex = rx });
                if (await lnk.IsVisibleAsync()) await lnk.ClickAsync();
            }
            catch {}


            var title = await page.Locator("meta[property='og:title']").GetAttributeAsync("content")
                        ?? await page.TitleAsync();
            _log.LogInformation("MM: title='{Title}'", title ?? "(null)");

            var branded = page.Locator(
                "[data-test='branded-price'], [data-test^='branded-price'], [data-testid='branded-price']");

            try
            {
                await branded.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 8000 });
            }
            catch {  }

            var brandedCount = await branded.CountAsync();
            _log.LogInformation("MM: branded-price count={Count}", brandedCount);

            if (brandedCount > 0)
            {
                var rawText = (await branded.First.InnerTextAsync())?.Trim();
                _log.LogInformation("MM: branded raw='{Raw}'", rawText ?? "(null)");

                var p = ParsePrice(rawText);
                _log.LogInformation("MM: branded parsed={P}", p);
                if (p.HasValue) return (true, title, p);
            }

            var metaPriceStr =
                   await page.Locator("meta[property='og:price:amount']").GetAttributeAsync("content")
                ?? await page.Locator("meta[property='product:price:amount']").GetAttributeAsync("content")
                ?? await page.Locator("meta[itemprop='price']").GetAttributeAsync("content");

            _log.LogInformation("MM: meta price='{Meta}'", metaPriceStr ?? "(null)");
            var metaPrice = ParsePrice(metaPriceStr);
            if (metaPrice.HasValue) return (true, title, metaPrice);

            var scripts = await page.QuerySelectorAllAsync("script[type='application/ld+json']");
            _log.LogInformation("MM: ld+json count={Count}", scripts.Count);

            foreach (var s in scripts)
            {
                var raw = await s.InnerTextAsync();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                try
                {
                    using var jdoc = JsonDocument.Parse(raw);
                    var (t, p) = ExtractFromJsonLd(jdoc.RootElement);
                    if (!string.IsNullOrWhiteSpace(t)) _log.LogInformation("MM: ld+json name='{T}'", t);
                    if (p.HasValue)
                    {
                        _log.LogInformation("MM: ld+json price={P}", p);
                        return (true, t ?? title, p);
                    }
                }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "MM: ld+json parse error (ignored)");
                }
            }

            try
            {
                var fallbackText = await page.EvaluateAsync<string>(@"
                    () => {
                      const el = document.querySelector(
                        ""[data-test='branded-price'], [data-test^='branded-price'], [data-testid='branded-price']""
                      );
                      return el ? el.textContent : '';
                    }");
                _log.LogInformation("MM: eval fallback raw='{Raw}'", fallbackText ?? "(null)");
                var pEval = ParsePrice(fallbackText);
                if (pEval.HasValue) return (true, title, pEval);
            }
            catch { }

            var any =
                   await page.TextContentAsync("[class*='price'], [class*='Price']")
                ?? await page.TextContentAsync("body");

            var domPrice = ParsePriceFromText(any);
            _log.LogInformation("MM: dom-fallback parsed={P}", domPrice);
            if (domPrice.HasValue) return (true, title, domPrice);

            return (false, null, null);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "MM: provider failed");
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
        var type = TryType(root);

        if (type?.Contains("buyaction", StringComparison.OrdinalIgnoreCase) == true &&
            root.TryGetProperty("object", out var obj))
        {
            var (t, p) = ExtractFromJsonLd(obj);
            if (p.HasValue) return (t, p);
        }

        if (type?.Contains("product", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (root.TryGetProperty("name", out var n)) title = n.GetString();
            if (root.TryGetProperty("offers", out var offers))
            {
                var p = ReadPriceAnywhere(offers);
                if (p.HasValue) return (title, p);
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

    private static string? TryType(JsonElement el)
    {
        if (!el.TryGetProperty("@type", out var t)) return null;
        return t.ValueKind switch
        {
            JsonValueKind.String => t.GetString(),
            JsonValueKind.Array => string.Join(",", t.EnumerateArray().Select(x => x.GetString())),
            _ => null
        };
    }

    private static decimal? ReadPriceAnywhere(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("price", out var p)) return ParsePriceElement(p);
            if (el.TryGetProperty("lowPrice", out var lp)) return ParsePriceElement(lp);
            if (el.TryGetProperty("highPrice", out var hp)) return ParsePriceElement(hp);

            if (el.TryGetProperty("priceSpecification", out var ps) && ps.ValueKind == JsonValueKind.Object)
                if (ps.TryGetProperty("price", out var p2)) return ParsePriceElement(p2);

            foreach (var prop in el.EnumerateObject())
            {
                var r = ReadPriceAnywhere(prop.Value);
                if (r.HasValue) return r;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var r = ReadPriceAnywhere(item);
                if (r.HasValue) return r;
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

        s = s.Replace(",-", ".00").Replace(",–", ".00");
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
