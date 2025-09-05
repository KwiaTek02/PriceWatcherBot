using AngleSharp;
using PriceWatcherBot.Services.PriceProviders;
using System.Globalization;
using System.Linq;
using System.Text.Json;

public class GenericJsonLdProvider : IPriceProvider
{
    public int Priority => 999;
    public bool CanHandle(string url) => true;

    public async Task<(bool success, string? title, decimal? price)> TryGetAsync(
        string url, IBrowsingContext ctx, string userAgent, CancellationToken ct)
    {
        try
        {
            var doc = await ctx.OpenAsync(req => req.Address(url).Header("User-Agent", userAgent));
            foreach (var script in doc.QuerySelectorAll("script[type='application/ld+json']"))
            {
                try
                {
                    using var jdoc = JsonDocument.Parse(script.TextContent);
                    var root = jdoc.RootElement;

                    var r = ExtractAny(root);
                    if (r.success) return r;
                }
                catch { }
            }

            string? title = doc.QuerySelector("meta[property='og:title']")?.GetAttribute("content") ?? doc.Title;
            decimal? price = TryParsePrice(
                doc.QuerySelector("meta[property='product:price:amount']")?.GetAttribute("content")
                ?? doc.QuerySelector("meta[itemprop='price']")?.GetAttribute("content")
            );
            if (price != null || title != null) return (price != null, title, price);
        }
        catch { }
        return (false, null, null);
    }

    private static (bool success, string? title, decimal? price) ExtractAny(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
            {
                var r = ExtractAny(el);
                if (r.success) return r;
            }
            return (false, null, null);
        }

        if (root.ValueKind != JsonValueKind.Object) return (false, null, null);

        string? title = null; decimal? price = null;

        var typeStr = GetTypeString(root)?.ToLowerInvariant() ?? "";
        var isProduct = typeStr.Contains("product");
        var isOffer = typeStr.Contains("offer");

        if (isProduct)
        {
            if (root.TryGetProperty("name", out var n)) title = n.GetString();
            if (root.TryGetProperty("offers", out var offers))
                price = ExtractPriceFromOffers(offers);
        }
        if (!price.HasValue && isOffer)
        {
            price = ExtractPriceFromOffers(root);
        }

        if (title != null || price != null) return (true, title, price);
        return (false, null, null);
    }

    private static string? GetTypeString(JsonElement el)
    {
        if (!el.TryGetProperty("@type", out var t)) return null;
        return t.ValueKind switch
        {
            JsonValueKind.String => t.GetString(),
            JsonValueKind.Array => string.Join(",", t.EnumerateArray().Select(x => x.GetString())),
            _ => null
        };
    }

    private static decimal? ExtractPriceFromOffers(JsonElement offers)
    {
        if (offers.ValueKind == JsonValueKind.Array)
        {
            foreach (var off in offers.EnumerateArray())
            {
                var p = ReadPriceFields(off);
                if (p.HasValue) return p;
            }
            return null;
        }
        return ReadPriceFields(offers);
    }

    private static decimal? ReadPriceFields(JsonElement obj)
    {
        if (obj.TryGetProperty("price", out var p)) return ParsePriceElement(p);
        if (obj.TryGetProperty("priceSpecification", out var ps)
            && ps.ValueKind == JsonValueKind.Object
            && ps.TryGetProperty("price", out var p2))
            return ParsePriceElement(p2);
        if (obj.TryGetProperty("lowPrice", out var lp)) return ParsePriceElement(lp);
        if (obj.TryGetProperty("highPrice", out var hp)) return ParsePriceElement(hp);
        return null;
    }

    private static decimal? ParsePriceElement(JsonElement e)
        => e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : null,
            JsonValueKind.String => TryParsePrice(e.GetString()),
            _ => null
        };

    private static decimal? TryParsePrice(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Replace(" ", "").Replace(",", ".");
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : (decimal?)null;
    }
}
