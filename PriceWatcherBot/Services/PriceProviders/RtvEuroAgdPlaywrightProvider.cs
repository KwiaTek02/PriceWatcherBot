using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace PriceWatcherBot.Services.PriceProviders;

public class RtvEuroAgdPlaywrightProvider : IPriceProvider
{
    private readonly ILogger<RtvEuroAgdPlaywrightProvider> _log;
    public RtvEuroAgdPlaywrightProvider(ILogger<RtvEuroAgdPlaywrightProvider> log) => _log = log;

    public int Priority => 6;
    public bool CanHandle(string url) => new Uri(url).Host.Contains("euro.com.pl", StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<Task<IBrowser>> _browser = new(async () =>
    {
        var pw = await Playwright.CreateAsync();
        return await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = "chrome"
        });
    });

    public async Task<(bool success, string? title, decimal? price)> TryGetAsync(
        string url, IBrowsingContext _ctx, string userAgent, CancellationToken ct)
    {
        async Task<(bool success, string? title, decimal? price)> RunOnceAsync(string runUrl, string ua, bool mobile)
        {
            IBrowserContext? context = null;
            IPage? page = null;
            try
            {
                var browser = await _browser.Value;
                context = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    Locale = "pl-PL",
                    UserAgent = ua,
                    ViewportSize = mobile ? new() { Width = 390, Height = 780 } : new() { Width = 1366, Height = 768 },
                    DeviceScaleFactor = 1,
                });

                await context.SetExtraHTTPHeadersAsync(new Dictionary<string, string>
                {
                    ["Accept-Language"] = "pl-PL,pl;q=0.9,en-US;q=0.8,en;q=0.7",
                    ["Sec-Ch-Ua"] = "\"Google Chrome\";v=\"126\", \"Chromium\";v=\"126\", \";Not A Brand\";v=\"99\"",
                    ["Sec-Ch-Ua-Platform"] = mobile ? "\"Android\"" : "\"Windows\"",
                    ["Sec-Ch-Ua-Mobile"] = mobile ? "?1" : "?0",
                    ["Upgrade-Insecure-Requests"] = "1",
                    ["Accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8"
                });

                await context.RouteAsync("**/*.{png,jpg,jpeg,gif,svg,webp,woff,woff2,ttf,css}", r => r.AbortAsync());
                page = await context.NewPageAsync();
                await page.AddInitScriptAsync("Object.defineProperty(navigator,'webdriver',{get:()=>undefined});");
                await page.AddInitScriptAsync("Object.defineProperty(navigator,'languages',{get:()=>['pl-PL','pl']});");
                await page.AddInitScriptAsync("Object.defineProperty(navigator,'plugins',{get:()=>[1,2,3,4,5]});");

                context.SetDefaultTimeout(8000);
                page.SetDefaultTimeout(8000);

                _log.LogInformation("[RTV] goto {Url} (mobile={Mobile})", runUrl, mobile);
                await page.GotoAsync(runUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 20000 });

                try
                {
                    var oneTrust = page.Locator("#onetrust-accept-btn-handler");
                    if (await oneTrust.IsVisibleAsync()) { await oneTrust.ClickAsync(); _log.LogInformation("[RTV] onetrust accepted"); }
                }
                catch { }

                var title = await SafeGetTitle(page);
                _log.LogInformation("[RTV] title='{Title}'", title);

                if (!string.IsNullOrEmpty(title) && title.Contains("Blokada", StringComparison.OrdinalIgnoreCase))
                    return (false, title, null);

                try
                {
                    var schema = page.Locator("script#product-card-schema[type='application/ld+json']");
                    if (await schema.CountAsync() > 0)
                    {
                        var raw = await schema.First.InnerTextAsync();
                        using var jdoc = JsonDocument.Parse(raw);
                        var (t, p) = ExtractFromJsonLd(jdoc.RootElement);
                        _log.LogInformation("[RTV] schema price={P}", p);
                        if (p.HasValue && p.Value >= 50m) return (true, t ?? title, p);
                    }
                    else _log.LogInformation("[RTV] #product-card-schema not found");
                }
                catch { }

                foreach (var s in await page.QuerySelectorAllAsync("script[type='application/ld+json']"))
                {
                    try
                    {
                        var raw = await s.InnerTextAsync();
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        using var jdoc = JsonDocument.Parse(raw);
                        var (t, p) = ExtractFromJsonLd(jdoc.RootElement);
                        if (p.HasValue && p.Value >= 50m) { _log.LogInformation("[RTV] other json-ld price={P}", p); return (true, t ?? title, p); }
                    }
                    catch { }
                }

                foreach (var sel in new[] {
                    "meta[property='og:price:amount']",
                    "meta[property='product:price:amount']",
                    "meta[itemprop='price']"
                })
                {
                    var loc = page.Locator(sel);
                    if (await loc.CountAsync() > 0)
                    {
                        var v = await loc.First.GetAttributeAsync("content");
                        var mp = ParsePrice(v);
                        _log.LogInformation("[RTV] meta sel={Sel} val={Val} parsed={P}", sel, v, mp);
                        if (mp.HasValue && mp.Value >= 50m) return (true, title, mp);
                    }
                }

                foreach (var sel in new[] { "[data-test*='price']", "[class*='price']", "[id*='price']" })
                {
                    var nodes = await page.QuerySelectorAllAsync(sel);
                    _log.LogInformation("[RTV] dom sel={Sel} count={Cnt}", sel, nodes.Count);
                    foreach (var n in nodes)
                    {
                        var txt = await n.InnerTextAsync();
                        var p = ParsePriceFromText(txt);
                        if (p.HasValue && p.Value >= 50m) { _log.LogInformation("[RTV] dom hit {Sel} -> {P}", sel, p); return (true, title, p); }
                    }
                }

                var body = await page.TextContentAsync("body");
                var bp = ParsePriceFromText(body);
                _log.LogInformation("[RTV] body parsed -> {P}", bp);
                if (bp.HasValue && bp.Value >= 50m) return (true, title, bp);

                return (false, title, null);
            }
            finally
            {
                if (page != null) await page.CloseAsync();
                if (context != null) await context.CloseAsync();
            }
        }

        try
        {

            var desktopUa = string.IsNullOrWhiteSpace(userAgent)
                ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
                : userAgent;
            var r1 = await RunOnceAsync(url, desktopUa, mobile: false);
            if (r1.success) return r1;

            if (!string.IsNullOrEmpty(r1.title) && r1.title.Contains("Blokada", StringComparison.OrdinalIgnoreCase))
            {
                _log.LogWarning("[RTV] block page detected - retrying once (mobile)");
                var mobileUrl = url.Replace("://www.", "://m.");
                var mobileUa = "Mozilla/5.0 (Linux; Android 14; Pixel 7 Pro) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Mobile Safari/537.36";
                var r2 = await RunOnceAsync(mobileUrl, mobileUa, mobile: true);
                if (r2.success) return r2;
            }

            _log.LogWarning("[RTV] no price after retries");
            return (false, null, null);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[RTV] TryGetAsync exception");
            return (false, null, null);
        }
    }

    private static async Task<string?> SafeGetTitle(IPage page)
    {
        try { return await page.EvaluateAsync<string>("document.title"); }
        catch { return null; }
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

        if (type?.Contains("product", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (root.TryGetProperty("name", out var n)) title = n.GetString();
            if (root.TryGetProperty("offers", out var offers))
            {
                var p = ReadPriceFromOffers(offers);
                if (p.HasValue) return (title, p);
            }
        }

        if (type?.Contains("buyaction", StringComparison.OrdinalIgnoreCase) == true &&
            root.TryGetProperty("object", out var obj))
        {
            var (t, p) = ExtractFromJsonLd(obj);
            if (p.HasValue) return (t, p);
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
                var r = ReadPriceFromOffers(off);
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
        s = s.Replace("\u00A0", "").Replace("\u202F", "")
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

    private static readonly Regex PriceRx = new(
        @"(\d{1,3}([\s\u00A0\u202F]\d{3})+([.,]\d{2})?)|(\d+[.,]\d{2})|(\d{4,})",
        RegexOptions.Compiled);

    private static decimal? ParsePriceFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = PriceRx.Match(text);
        return m.Success ? ParsePrice(m.Value) : null;
    }
}
