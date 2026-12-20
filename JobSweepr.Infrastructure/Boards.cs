using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using JobSweepr.Application;

namespace JobSweepr.Infrastructure;

public static class BoardLinks
{
    // Only direct <loc> children are listings. Nested images have their own <loc>.
    public static IEnumerable<(Uri Url, DateTime? Modified)> Map(string site, byte[] bytes)
    {
        var root = Jobvision.Map(bytes).Root!;
        var ns = root.Name.Namespace;
        foreach (var row in root.Elements().Where(e => e.Name.LocalName is "sitemap" or "url"))
        {
            if (!Uri.TryCreate(((string?)row.Element(ns + "loc"))?.Trim(), UriKind.Absolute, out var uri)
                || !PublicWeb.Allowed(uri, site)) continue;
            yield return (uri, DateTimeOffset.TryParse((string?)row.Element(ns + "lastmod"),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : null);
        }
    }

    public static List<Link> Cards(string site, Uri page, string html, string pattern)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var found = new Dictionary<string, Link>();
        foreach (var node in doc.DocumentNode.Descendants("a"))
        {
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(node.GetAttributeValue("href","")), out var target)
                || target.Scheme != "https" || target.UserInfo != "" || target.Host != page.Host || !target.IsDefaultPort) continue;
            var canonical = new Uri(target.GetLeftPart(UriPartial.Path));
            var id = Regex.Match(canonical.AbsolutePath, pattern);
            if (id.Success && PublicWeb.Allowed(canonical, site))
                found.TryAdd(id.Groups[1].Value, new Link(id.Groups[1].Value, canonical.ToString()));
        }
        return found.Values.ToList();
    }
}

public sealed class Quera(PublicWeb web) : Source(web)
{
    public override string Name => "quera";
    public static IEnumerable<Link> Entries(byte[] map)
    {
        foreach (var (url, modified) in BoardLinks.Map("quera", map))
        {
            var match = Regex.Match(url.AbsolutePath, @"^/magnet/jobs/([a-zA-Z0-9]{1,80})/?$");
            if (match.Success) yield return new Link(match.Groups[1].Value, url.ToString(), modified);
        }
    }

    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var map = await Web.Fetch(new("https://quera.org/sitemap_careers.xml"), Name, ct);
        foreach (var link in Entries(map)) yield return link;
    }
}

public sealed class IranEstekhdam(PublicWeb web) : Source(web)
{
    public override string Name => "iranestekhdam";
    public static IEnumerable<Link> Entries(byte[] map)
    {
        foreach (var (url, modified) in BoardLinks.Map("iranestekhdam", map))
        {
            // The ads sitemap contains Persian slugs, often longer than the external ID column.
            var path = Uri.UnescapeDataString(url.AbsolutePath).Normalize();
            if (!path.Contains('-') || path.EndsWith(".xml") || path.IndexOf('/', 1) >= 0) continue;
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
            yield return new Link(id, url.ToString(), modified);
        }
    }
    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var index = await Web.Fetch(new("https://iranestekhdam.ir/sitemap-ads.xml"), Name, ct);
        var months = BoardLinks.Map(Name, index).Select(x => x.Url)
            .Where(u => Regex.IsMatch(u.AbsolutePath, @"^/sitemap-ads-\d{4}-\d{1,2}\.xml$"))
            .Distinct().OrderByDescending(u => int.Parse(u.AbsolutePath.Split('-')[2], CultureInfo.InvariantCulture))
            .ThenByDescending(u => int.Parse(Path.GetFileNameWithoutExtension(u.AbsolutePath).Split('-')[3], CultureInfo.InvariantCulture));
        foreach (var month in months)
        {
            await Task.Delay(1800, ct);
            foreach (var post in Entries(await Web.Fetch(month, Name, ct))) yield return post;
        }
    }
}

public sealed class Karboom(PublicWeb web) : Source(web)
{
    public override string Name => "karboom";
    public static List<Link> Links(string html) =>
        BoardLinks.Cards("karboom", new("https://karboom.io/jobs"), html, @"^/jobs/([a-zA-Z0-9]{1,80})/[^/]+/?$");

    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>();
        for (int page = 1; ; page++)
        {
            var html = await Web.Html(new($"https://karboom.io/jobs?page={page}"), Name, ct);
            int before = seen.Count;
            foreach (var link in Links(html))
                if (seen.Add(link.Id)) yield return link;
            if (before == seen.Count || !Regex.IsMatch(html, """<a\b[^>]*\brel\s*=\s*["']next["']""", RegexOptions.IgnoreCase)) yield break;
            await Task.Delay(1800, ct);
        }
    }
}

public sealed class IranTalent(PublicWeb web) : Source(web)
{
    public override string Name => "irantalent";
    private int offset;
    public static List<Link> Links(string html) =>
        BoardLinks.Cards("irantalent", new("https://www.irantalent.com/en/jobs"), html, @"^/en/job/[^/]+/(\d{1,20})/?$");

    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>();
        var latest = await Web.Html(new("https://www.irantalent.com/en/jobs"), Name, ct);
        foreach (var link in Links(latest).OrderByDescending(x => x.Id, StringComparer.Ordinal))
            if (seen.Add(link.Id)) yield return link;

        // Query-string pagination is excluded. Visit public region/industry pages and rotate
        // through the long tail of specializations instead of requesting thousands every run.
        await Task.Delay(1800, ct);
        var xml = await Web.Fetch(new("https://www.irantalent.com/en/job-filter/sitemap.xml"), Name, ct);
        var filters = BoardLinks.Map(Name, xml).Select(x => x.Url)
            .Where(u => Regex.IsMatch(u.AbsolutePath, @"^/en/jobs/[a-zA-Z0-9-]+$")).Distinct().ToList();
        var main = filters.Where(u => u.AbsolutePath.StartsWith("/en/jobs/jobs-in-") &&
            !u.AbsolutePath.Contains("field-of-study")).Take(90).ToList();
        var other = filters.Except(main).ToList();
        var batch = other.Skip(offset).Take(32).ToList();
        offset = offset + batch.Count >= other.Count ? 0 : offset + batch.Count;
        foreach (var page in main.Concat(batch))
        {
            await Task.Delay(1800, ct);
            string html;
            try { html = await Web.Html(page, Name, ct); }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { continue; }
            foreach (var link in Links(html))
                if (seen.Add(link.Id)) yield return link;
        }
    }
}
