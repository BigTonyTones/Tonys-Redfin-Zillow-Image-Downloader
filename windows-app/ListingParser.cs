using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace TonysImageDownloader;

/// <param name="Name">Name used in the saved file name.</param>
/// <param name="Urls">Addresses to try, best first.</param>
internal sealed record Photo(string Name, string[] Urls);

internal sealed record Listing(PropertyDetails Details, List<Photo> Photos);

/// <summary>Reads a Redfin or Zillow listing page.</summary>
internal static partial class ListingParser
{
    private const string Missing = "N/A";
    private const string NoDescription = "No description available";

    public static bool IsSupportedSite(Uri? uri) => uri is { Scheme: "https" or "http" } && (IsRedfin(uri) || IsZillow(uri));

    /// <summary>The site's own id for the home, or null when the address is not a single listing.</summary>
    public static string? ListingId(Uri? uri)
    {
        if (uri is null || !IsSupportedSite(uri)) return null;
        var match = IsRedfin(uri)
            ? Regex.Match(uri.AbsolutePath, @"/(?:home|apartment)/(\d+)")
            : Regex.Match(uri.AbsolutePath, @"(?:/homedetails/.*?|/)(\d+)_zpid|/(?:b|apartments)/(.+?)/?$");
        if (!match.Success) return null;
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    private static bool IsRedfin(Uri uri) => HostIs(uri, "redfin.com");
    private static bool IsZillow(Uri uri) => HostIs(uri, "zillow.com");

    private static bool HostIs(Uri uri, string domain) =>
        uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    public static Listing Parse(string html, Uri url)
    {
        var doc = new HtmlParser().ParseDocument(html);
        return IsZillow(url) ? ParseZillow(doc, html, url.ToString()) : ParseRedfin(doc, html, url.ToString());
    }

    // ---- Redfin ---------------------------------------------------------------------------

    private static Listing ParseRedfin(IDocument doc, string html, string url)
    {
        var price = Text(doc, "[data-rf-test-id='abp-price'] .statsValue", "div.statsValue",
            "[data-rf-test-id='av-price']", "[data-rf-test-id='abp-price']");
        string? beds = null, baths = null, sqft = null;

        foreach (var block in doc.QuerySelectorAll(".stat-block"))
        {
            var value = Clean(block.QuerySelector(".statsValue")?.TextContent);
            var label = Clean(block.QuerySelector(".statsLabel")?.TextContent)?.ToLowerInvariant();
            if (value is null || label is null) continue;
            if (label.Contains("bed")) beds ??= value;
            else if (label.Contains("bath")) baths ??= value;
            else if (label.Contains("sq")) sqft ??= value;
        }
        beds ??= Text(doc, "[data-rf-test-id='abp-beds']", "[data-rf-test-id='av-beds']");
        baths ??= Text(doc, "[data-rf-test-id='abp-baths']", "[data-rf-test-id='av-baths']");
        sqft ??= Text(doc, "[data-rf-test-id='abp-sqFt']", "[data-rf-test-id='av-sqFt']");

        var description = Text(doc, "#marketing-remarks-scroll", "div.remarks", "#marketing-remarks", "p.property-description");

        var details = new PropertyDetails(Address(doc), url, price ?? Missing,
            Number(beds), Number(baths), Number(sqft), description ?? NoDescription);

        return new Listing(details, RedfinPhotos(Unescape(html)));
    }

    private static List<Photo> RedfinPhotos(string html)
    {
        var photos = new List<Photo>();
        var seen = new HashSet<string>();
        foreach (Match m in RedfinPhoto().Matches(html))
        {
            var (cdn, folder, name) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            if (!seen.Add(folder + "/" + name)) continue;
            var stem = $"https://ssl.cdn-redfin.com/photo/{cdn}/bigphoto/{folder}/{name}";
            photos.Add(new Photo(name, [stem + ".webp", stem + ".jpg"]));
        }
        // Names start with the listing number. Strays with another number belong to nearby homes on the page.
        return photos.GroupBy(p => p.Name.Split('_')[0]).MaxBy(g => g.Count())?.ToList() ?? [];
    }

    [GeneratedRegex(@"ssl\.cdn-redfin\.com/photo/(\d+)/(?:bigphoto|mbphoto|mbphotov3)/(\d+)/([A-Za-z0-9\-]+_\w+)\.")]
    private static partial Regex RedfinPhoto();

    // ---- Zillow ---------------------------------------------------------------------------

    private static Listing ParseZillow(IDocument doc, string html, string url)
    {
        string? price = null, beds = null, baths = null, sqft = null, description = null;
        var photos = new List<Photo>();

        if (ZillowProperty(doc) is { } property)
        {
            if (GetNumber(property, "price") is { } p) price = "$" + p.ToString("#,0", CultureInfo.InvariantCulture);
            if (GetNumber(property, "bedrooms") is { } b) beds = b.ToString(CultureInfo.InvariantCulture);
            if (GetNumber(property, "bathrooms") is { } ba) baths = ba.ToString(CultureInfo.InvariantCulture);
            if (GetNumber(property, "livingArea") is { } s) sqft = s.ToString("#,0", CultureInfo.InvariantCulture);
            if (property.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String) description = Clean(d.GetString());

            // The listing's own photo list leaves out the "similar homes" pictures on the same page.
            foreach (var key in new[] { "responsivePhotos", "originalPhotos", "photos" })
            {
                if (photos.Count == 0 && property.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                    photos = ZillowPhotos(Unescape(list.GetRawText()));
            }
        }

        price ??= Text(doc, "[data-testid='price']");
        foreach (var box in doc.QuerySelectorAll("[data-testid='bed-bath-sqft-fact-container']"))
        {
            var text = Clean(box.TextContent)?.ToLowerInvariant() ?? "";
            if (text.Contains("bed") || text.Contains("bd")) beds ??= text;
            else if (text.Contains("bath") || text.Contains("ba")) baths ??= text;
            else if (text.Contains("sq")) sqft ??= text;
        }
        description ??= Text(doc, "[data-testid='description']");
        if (photos.Count == 0) photos = ZillowPhotos(Unescape(html));

        return new Listing(new PropertyDetails(Address(doc), url, price ?? Missing,
            Number(beds), Number(baths), Number(sqft), description ?? NoDescription), photos);
    }

    private static JsonElement? ZillowProperty(IDocument doc)
    {
        try
        {
            if (doc.QuerySelector("#__NEXT_DATA__")?.TextContent is not { Length: > 0 } text) return null;
            var node = JsonDocument.Parse(text).RootElement;
            foreach (var key in new[] { "props", "pageProps", "componentProps", "gdpClientCache" })
                if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(key, out node)) return null;

            // Zillow usually stores this part as JSON inside a string.
            if (node.ValueKind == JsonValueKind.String) node = JsonDocument.Parse(node.GetString()!).RootElement;
            if (node.ValueKind != JsonValueKind.Object) return null;

            foreach (var entry in node.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object &&
                    entry.Value.TryGetProperty("property", out var property) && property.ValueKind == JsonValueKind.Object)
                    return property;
        }
        catch (JsonException) { }
        return null;
    }

    private static List<Photo> ZillowPhotos(string text)
    {
        var photos = new List<Photo>();
        foreach (var id in ZillowPhoto().Matches(text).Select(m => m.Groups[1].Value).Distinct())
        {
            var stem = $"https://photos.zillowstatic.com/fp/{id}-";
            photos.Add(new Photo(id, new[] { "cc_ft_1536", "cc_ft_1344", "cc_ft_960", "uncropped_scaled_within_1536_1152" }
                .SelectMany(size => new[] { stem + size + ".webp", stem + size + ".jpg" }).ToArray()));
        }
        return photos;
    }

    [GeneratedRegex(@"photos\.zillowstatic\.com/fp/([a-f0-9]{16,})-(?:cc_ft_\d+|uncropped_scaled_within_\d+_\d+|p_[a-z])")]
    private static partial Regex ZillowPhoto();

    // ---- Shared ---------------------------------------------------------------------------

    private static string Address(IDocument doc)
    {
        var title = doc.Title ?? "";
        var address = title.Contains('|') ? Clean(title.Split('|')[0]) : null;
        address ??= Text(doc, "h1.full-address", "h1");
        address = Regex.Replace(address ?? "", @"[<>:""/\\|?*,\x00-\x1f]", "");
        // Windows drops trailing dots and spaces from folder names.
        address = Regex.Replace(address, @"\s+", " ").Trim().TrimEnd('.', ' ');
        return address.Length > 120 ? address[..120].Trim() : address;
    }

    /// <summary>Page data often writes "/" as \u002F or \/ inside scripts.</summary>
    private static string Unescape(string text) =>
        text.Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase).Replace("\\/", "/");

    private static string? Text(IDocument doc, params string[] selectors) =>
        selectors.Select(s => Clean(doc.QuerySelector(s)?.TextContent)).FirstOrDefault(t => t is not null);

    private static string? Clean(string? text)
    {
        text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Number(string? text)
    {
        var match = Regex.Match(text ?? "", @"\d[\d,]*(?:\.\d+)?");
        return match.Success ? match.Value : Missing;
    }

    private static decimal? GetNumber(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n) && n > 0 ? n : null;
}
