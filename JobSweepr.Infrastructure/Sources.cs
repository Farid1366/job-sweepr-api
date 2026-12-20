using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using JobSweepr.Application;
using JobSweepr.Domain;

namespace JobSweepr.Infrastructure;

public abstract class Source(PublicWeb web) : IJobSource
{
    protected PublicWeb Web => web;
    public abstract string Name { get; }
    public abstract IAsyncEnumerable<Link> Discover(CancellationToken ct);
    public async Task<Job?> Read(Link link, CancellationToken ct)
    {
        var uri = new Uri(link.Url);
        try
        {
            var html = await Web.Html(uri, Name, ct);
            var result = ListingParser.Parse(Name, link, html);
            if (result == null && ListingParser.IsShell(html))
                result = ListingParser.Parse(Name, link, await Web.Html(uri, Name, ct, true));
            return result ?? throw new InvalidDataException("Unrecognized listing. Check the source format.");
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound) { return null; }
    }
}

public sealed class Jobvision(PublicWeb web) : Source(web)
{
    public override string Name => "jobvision";
    public static XDocument Map(byte[] bytes)
    {
        using var data = new MemoryStream(bytes);
        if (bytes is [0x1f, 0x8b, ..])
        {
            using var zip = new GZipStream(data, CompressionMode.Decompress);
            return XDocument.Load(zip);
        }
        return XDocument.Load(data);
    }

    public static IEnumerable<Link> Entries(XDocument xml)
    {
        var ns = xml.Root!.Name.Namespace;
        foreach (var row in xml.Root.Elements(ns + "url"))
        {
            if (!Uri.TryCreate((string?)row.Element(ns + "loc"), UriKind.Absolute, out var uri)
                || !PublicWeb.Allowed(uri, "jobvision")) continue;
            var match = Regex.Match(uri.AbsolutePath, @"^/jobs/(\d+)(/|$)");
            if (!match.Success) continue;
            DateTime? updated = DateTimeOffset.TryParse((string?)row.Element(ns + "lastmod"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var value) ? value.UtcDateTime : null;
            yield return new Link(match.Groups[1].Value, uri.ToString(), updated);
        }
    }

    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var root = Map(await Web.Fetch(new("https://jobvision.ir/sitemap.xml"), Name, ct));
        var maps = root.Root!.Elements().Select(n => (string?)n.Element(n.Name.Namespace + "loc"))
            .Where(u => u != null && Regex.IsMatch(u, @"^https://jobvision\.ir/sitemap/jobposts[-\d]*\.xml(\.gz)?$"));
        foreach (var path in maps.Reverse())
        {
            await Task.Delay(1200, ct);
            var xml = Map(await Web.Fetch(new(path!), Name, ct));
            foreach (var link in Entries(xml)) yield return link;
        }
        foreach (var link in Entries(root)) yield return link;
    }
}

public sealed class Jobinja(PublicWeb web) : Source(web)
{
    public override string Name => "jobinja";
    public static List<Link> Links(string html)
    {
        var doc = new HtmlDocument(); doc.LoadHtml(html);
        var links = new List<Link>();
        foreach (var a in doc.DocumentNode.Descendants("a"))
        {
            if (!Uri.TryCreate(new Uri("https://jobinja.ir"), WebUtility.HtmlDecode(a.GetAttributeValue("href","")), out var uri)
                || uri.Host != "jobinja.ir" || uri.Scheme != "https" || !uri.IsDefaultPort) continue;
            var id = Regex.Match(uri.AbsolutePath, @"^/companies/[^/]+/jobs/([\w-]{1,160})(?:/|$)");
            if (id.Success) links.Add(new Link(id.Groups[1].Value, uri.GetLeftPart(UriPartial.Path)));
        }
        return links.DistinctBy(l => l.Id).ToList();
    }

    public override async IAsyncEnumerable<Link> Discover([EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>();
        for (var page = 1; ; page++)
        {
            var uri = new Uri($"https://jobinja.ir/jobs?sort_by=published_at_desc&page={page}");
            var html = await Web.Html(uri, Name, ct);
            var links = Links(html);
            if (links.Count == 0 && ListingParser.IsShell(html)) links = Links(await Web.Html(uri, Name, ct, true));
            if (links.Count == 0 && page == 1) throw new InvalidDataException("No recognizable Jobinja listings.");
            int initial = seen.Count;
            foreach (var link in links)
                if (seen.Add(link.Id)) yield return link;
            if (seen.Count == initial) yield break;
            await Task.Delay(1800, ct);
        }
    }
}
