using System.Diagnostics;
using System.Net;
using System.Text;

namespace JobSweepr.Infrastructure;

// The same restrictions apply to sitemap links, individual posts and the renderer.
public sealed class PublicWeb(HttpClient http)
{
    public static bool Allowed(Uri uri, string site) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo == "" && uri.Fragment == "" && (site == "jobinja" || uri.Query == "" ||
         site == "karboom" && uri.AbsolutePath == "/jobs" &&
         System.Text.RegularExpressions.Regex.IsMatch(uri.Query, @"^\?page=[1-9]\d{0,4}$")) &&
        site switch
        {
            "logo" => uri.Host == "jobvision.ir" && uri.AbsolutePath.StartsWith("/company/logo/") ||
                uri.Host.EndsWith(".jobinjacdn.com") && uri.AbsolutePath.Contains("/fit-in/") ||
                uri.Host == "quera.org" && uri.AbsolutePath.StartsWith("/media/") ||
                uri.Host.EndsWith(".irtalent.cloud") && uri.AbsolutePath.StartsWith("/employer-logo") ||
                uri.Host == "iranestekhdam.ir" && uri.AbsolutePath.StartsWith("/storage/profile/logos/") ||
                uri.Host == "karboom.io" && uri.AbsolutePath.StartsWith("/uploads/"),
            "jobvision" => uri.Host == "jobvision.ir",
            "jobinja" => uri.Host == "jobinja.ir",
            "quera" => uri.Host == "quera.org" &&
                (uri.AbsolutePath == "/sitemap_careers.xml" || uri.AbsolutePath.StartsWith("/magnet/jobs/")),
            "irantalent" => uri.Host == "www.irantalent.com" &&
                (uri.AbsolutePath is "/en/job-filter/sitemap.xml" or "/en/jobs" ||
                 uri.AbsolutePath.StartsWith("/en/jobs/") || uri.AbsolutePath.StartsWith("/en/job/")) &&
                !new[] { "utm_", "result", "job-fair" }.Any(uri.AbsolutePath.Contains),
            "karboom" => uri.Host == "karboom.io" &&
                (uri.AbsolutePath.StartsWith("/sitemap/sitemap-jobs-") || uri.AbsolutePath == "/jobs" ||
                 uri.AbsolutePath.StartsWith("/jobs/") && !uri.AbsolutePath.StartsWith("/jobs/sokan_academy")),
            "iranestekhdam" => uri.Host == "iranestekhdam.ir" && uri.Segments.Length == 2,
            _ => false
        };

    public async Task<byte[]> Fetch(Uri url, string site, CancellationToken ct, int hops = 0)
    {
        if (!Allowed(url, site)) throw new InvalidDataException("Invalid source URL.");
        if (Environment.GetEnvironmentVariable("Crawler__Transport") == "node")
            return await Helper(url, false, ct, site=="logo");
        using var response = await http.GetAsync(url, ct);
        if (site!="logo" && (int)response.StatusCode is 301 or 302 or 307 or 308 && hops < 3 &&
            response.Headers.Location is {} next && Uri.TryCreate(url, next, out var target) &&
            SameListing(url, target))
            return await Fetch(target, site, ct, hops + 1);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} · {url.Host}", null, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    static bool SameListing(Uri url, Uri target)
    {
        if (url.AbsolutePath.StartsWith("/en/job/"))
            return target.AbsolutePath.StartsWith("/en/job/") && url.Segments.Last() == target.Segments.Last();
        if (!url.AbsolutePath.Contains("/jobs/")) return true;
        string id = url.AbsolutePath.Split("/jobs/")[1].Split('/')[0];
        return target.AbsolutePath.Contains("/jobs/" + id + "/") || target.AbsolutePath.EndsWith("/jobs/" + id);
    }

    public async Task<string> Html(Uri url, string site, CancellationToken ct, bool render = false)
    {
        if (!Allowed(url, site)) throw new InvalidDataException("Invalid source URL.");
        return Encoding.UTF8.GetString(render ? await Helper(url, true, ct) : await Fetch(url, site, ct));
    }

    private static async Task<byte[]> Helper(Uri url, bool render, CancellationToken ct, bool logo=false)
    {
        var script = Path.GetFullPath("../../job-sweepr-angular/public-page.mjs");
        using var proc = new Process { StartInfo = new("node") {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { script, render ? "render" : logo ? "logo" : "get", url.AbsoluteUri } } };
        proc.Start();
        using var kill = ct.Register(() => { try { proc.Kill(true); } catch (InvalidOperationException) {} });
        using var data = new MemoryStream();
        var error = proc.StandardError.ReadToEndAsync(ct);
        await proc.StandardOutput.BaseStream.CopyToAsync(data, ct);
        await proc.WaitForExitAsync(ct);
        string text = (await error).Trim();
        if (proc.ExitCode != 0)
        {
            if (int.TryParse(text, out int status)) throw new HttpRequestException($"HTTP {status} · {url.Host}", null, (HttpStatusCode)status);
            throw new HttpRequestException("Could not load " + url.Host + " · " + text[..Math.Min(130, text.Length)]);
        }
        return data.ToArray();
    }
}
