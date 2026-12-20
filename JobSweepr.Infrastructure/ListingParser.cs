using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using JobSweepr.Application;
using JobSweepr.Domain;

namespace JobSweepr.Infrastructure;

public static partial class ListingParser
{
    public static bool IsShell(string html) =>
        html.Contains("<app-root", StringComparison.OrdinalIgnoreCase) || html.Contains("id=\"root\"");

    static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string text = Regex.Replace(raw, @"(?i)<br\s*/?>|</(?:p|li|div|h\d)>", "\n");
        text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^<>]+>", " "));
        return string.Join("\n", text.Split('\n').Select(s => Regex.Replace(s, @"\s+", " ").Trim()).Where(s => s.Length > 0));
    }

    public static DateTime? Timestamp(string? s)
    {
        if (string.IsNullOrWhiteSpace(s) || !s.Contains(':')) return null;
        if (Regex.IsMatch(s, @"(?:Z|[+-]\d\d:?\d\d)$", RegexOptions.IgnoreCase) &&
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withZone))
            return withZone.UtcDateTime;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromMinutes(210)).UtcDateTime;
        return null;
    }

    static JsonObject? Posting(JsonNode? n)
    {
        if (n is JsonObject o)
        {
            if (o["@type"]?.ToString() == "JobPosting") return o;
            return Posting(o["@graph"]);
        }
        if (n is JsonArray list)
            foreach (var child in list) if (Posting(child) is {} found) return found;
        return null;
    }

    static string Value(JsonNode? n) => n switch
    {
        JsonArray list => string.Join(", ", list.Select(Value)),
        JsonObject o => Value(o["name"] ?? o["description"] ?? o["value"]),
        _ => Clean(n?.ToString())
    };

    public static Job? Parse(string source, Link link, string html)
    {
        HtmlDocument page = new();
        page.LoadHtml(html);
        var root = page.DocumentNode;
        if (source == "iranestekhdam") return IranAd(link, root);
        JsonObject? item = null;
        foreach (var node in root.Descendants("script").Where(n => n.GetAttributeValue("type", "").Contains("ld+json")))
        {
            // Karboom embeds unescaped line breaks in the responsibilities string.
            var json = source == "karboom" ? Regex.Replace(node.InnerHtml, @"[\r\n\t]+", " ") : node.InnerHtml;
            try { item = Posting(JsonNode.Parse(json)); }
            catch (System.Text.Json.JsonException) { continue; }
            if (item != null) break;
        }
        item ??= new JsonObject();
        foreach (var node in root.Descendants().Where(x => x.Name is "script" or "style" or "footer" or "nav").ToList()) node.Remove();
        string Get(string xpath) => Clean(root.SelectSingleNode(xpath)?.InnerHtml);
        string Attr(string field, string attr = "content") => root.SelectSingleNode($"//*[@itemprop='{field}']")?.GetAttributeValue(attr, "") ?? "";
        string Field(string key) => First(Value(item[key]), Attr(key), Get($"//*[@itemprop='{key}']"));
        string First(params string[] choices) => choices.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? "";
        string Section(string title) => Get($"//*[self::h2 or self::h3 or self::h4][contains(.,'{title}')]/following-sibling::*[1]");
        string Label(string title) => Get($"//*[normalize-space(text())='{title}']/following-sibling::*[1]");
        var org = item["hiringOrganization"] as JsonObject;
        var location = item["jobLocation"] is JsonArray many ? many.FirstOrDefault() as JsonObject : item["jobLocation"] as JsonObject;
        var addr = location?["address"] as JsonObject;
        string title = First(Field("title"), Get("//h1"));
        string desc = First(source == "karboom" ? First(Section("شرح شغل / وظایف"), Clean(WebUtility.HtmlDecode(item["responsibilities"]?.ToString()))) : "",
            source == "quera" ? Clean(WebUtility.HtmlDecode(item["description"]?.ToString())) : "",
            source == "irantalent" ? First(Field("description"), Get("//*[contains(@class,'description') and contains(@class,'pre-wrap')]")) : "",
            Section("شرح شغل و وظایف"), Get("//*[contains(@class,'s-jobDesc') or contains(@class,'jobDescription') or contains(@class,'job-description') or contains(@class,'c-jobView__description')]"), Field("description"));
        if (title == "" || desc == "" && item.Count == 0) return null;
        string all = Clean(root.InnerHtml);
        string Between(string a, string b)
        {
            int pos = all.IndexOf(a, StringComparison.Ordinal);
            if (pos < 0) return "";
            var end = all.IndexOf(b, pos + a.Length, StringComparison.Ordinal);
            return end > pos && end - pos < 4500 ? all[(pos+a.Length)..end].Trim() : "";
        }
        var salary = item["baseSalary"] as JsonObject;
        var range = salary?["value"] as JsonObject;
        var amount = range == null ? Value(salary?["value"]) : First(Value(range["value"]),
            string.Join(" – ", new[] {Value(range["minValue"]),Value(range["maxValue"])}.Where(x=>x!="")));
        var pay = First(Label("حقوق"), Label("حداقل حقوق"), amount == "" ? "" : amount + " " + Value(salary?["currency"]));
        if (source == "karboom" && pay == "") pay = Get("//span[contains(text(),'تومان')]");
        if (pay.Contains("ورود") || pay.Contains("وارد شوید") || pay.Contains("توافقی") || pay.Length > 100) pay = "";
        var type = First(Field("employmentType"), Label("نوع همکاری"), Label("نوع قرارداد"));
        var until = Field("validThrough");
        if (source == "karboom") until = Regex.Replace(until, @"(?i)([0-9])(am|pm)$", "$1 $2");
        var posted = First(Field("datePosted"), Attr("datePosted","datetime"), root.SelectSingleNode("//time[@datetime]")?.GetAttributeValue("datetime","") ?? "");
        var onlyDay = DateOnly.TryParseExact(posted, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        var logo = Value(org?["logo"]);
        if (!Uri.TryCreate(logo,UriKind.Absolute,out var image) || image.Scheme!="https" || !image.IsDefaultPort ||
            image.UserInfo!="" || !(image.Host=="jobvision.ir" || image.Host.EndsWith(".jobinjacdn.com") ||
                image.Host=="jobinja.ir" || image.Host.EndsWith(".jobinja.ir") ||
                source=="quera" && image.Host=="quera.org" || source=="irantalent" && image.Host.EndsWith(".irtalent.cloud") ||
                source=="karboom" && image.Host=="karboom.io" && !image.AbsolutePath.Contains("/defaults/"))) logo="";
        string place = First(string.Join("، ", new[]{Value(addr?["addressRegion"]),Value(addr?["addressLocality"])}.Where(x=>x!="").Distinct()),
            Field("jobLocation"),Label("موقعیت مکانی"),Label("استان"),Label("موقعیت جغرافیایی"));
        place = string.Join("، ",place.Split('،',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct());
        return new Job
        {
            Source = source, ExternalId = link.Id, Url = link.Url, Title = title,
            Company = First(Value(org?["name"]), Field("hiringOrganization"), source=="karboom" ? Get("//a[contains(@class,'company-name')]") : "", Get("//*[contains(@class,'companyInfoBox') or contains(@class,'company-info')]//h2")),
            Location = place, Logo = logo, DayOnly = onlyDay,
            Description = desc, Salary = pay.Trim(), Type = type,
            Category = First(Field("occupationalCategory"), Label("دسته‌بندی شغلی")),
            Benefits = First(Field("jobBenefits"), Label("مزایا و تسهیلات"), Section("مزایا و امکانات"), Section("مزایای شغلی")),
            Requirements = First(Field("qualifications"), Between("شاخص های کلیدی از نظر کارفرما","شرح شغل و وظایف"), Section("شرایط احراز")),
            Skills = First(Field("skills"), Label("مهارت‌های مورد نیاز"), Label("نرم افزارها")),
            Education = First(Field("educationRequirements"), Label("تحصیلات"), Label("حداقل مدرک تحصیلی")),
            Experience = First(Field("experienceRequirements"), Label("سابقه کار"), Label("حداقل سابقه کار")),
            About = First(source=="quera" ? Clean(WebUtility.HtmlDecode(org?["description"]?.ToString())) : Value(org?["description"]), Between("توصیف شرکت","مزایا و امکانات"), Section("معرفی شرکت")),
            Published = Timestamp(onlyDay ? posted+"T00:00:00" : posted),
            Expires = Timestamp(until.Length == 10 ? until + "T23:59:59" : until),
            Expired = all.Contains("این آگهی منقضی شده") || all.Contains("این موقعیت شغلی منقضی شده") ||
                all.Contains("This job is no longer available", StringComparison.OrdinalIgnoreCase) ||
                all.Contains("این فرصت شغلی منقضی شده"),
            Remote = source != "jobinja" && Field("jobLocationType").Contains("TELECOMMUTE") || type.Contains("دورکاری") || title.Contains("دورکاری") || Label("نوع همکاری").Contains("دورکاری")
        };
    }
}
