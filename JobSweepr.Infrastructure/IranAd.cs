using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using JobSweepr.Application;
using JobSweepr.Domain;

namespace JobSweepr.Infrastructure;

public static partial class ListingParser
{
    private static Job? IranAd(Link link, HtmlNode root)
    {
        var article = root.SelectSingleNode("//article");
        if (article == null) return null;
        string Get(string path) => Clean(article.SelectSingleNode(path)?.InnerHtml);
        string Badge(string icon) => Get($".//*[contains(@class,'contacts-item')][.//i[contains(@class,'fa-{icon}')]]//span[contains(@class,'cn-badge')]");
        var title = Get(".//h1");
        var content = Get(".//*[@id='main-content']");
        if (title == "" || content == "") return null;
        var date = article.SelectSingleNode(".//time[@datetime]")?.GetAttributeValue("datetime","");
        var salary = Badge("credit-card");
        var mode = Badge("home");
        var logo = article.SelectSingleNode(".//*[contains(@class,'contacts-top')]/img")?.GetAttributeValue("src","") ?? "";
        var deadline = Get(".//li[.//span[normalize-space(.)='مهلت']]/span[contains(@class,'val')]");
        return new Job
        {
            Source = "iranestekhdam", ExternalId = link.Id, Url = link.Url, Title = title,
            Company = Get(".//*[contains(@class,'company-title')]"),
            Location = Get(".//*[@class='state']"),
            Logo = logo.StartsWith("https://iranestekhdam.ir/storage/profile/logos/") ? logo : "",
            Description = content, Type = Badge("clock"), Experience = Badge("briefcase"),
            Education = Badge("graduation-cap"), Salary = salary.Contains("توافقی") ? "" : salary,
            Remote = mode.Contains("دورکاری") || title.Contains("دورکاری"),
            Published = Timestamp(date), Expires = PersianDeadline(deadline),
            Expired = Get(".//*[contains(@class,'status')]").Contains("منقضی") || content.Contains("مهلت این آگهی به پایان رسیده")
        };
    }

    static DateTime? PersianDeadline(string value)
    {
        var digits = Regex.Replace(value, @"\d", m => ((int)char.GetNumericValue(m.Value[0])).ToString(CultureInfo.InvariantCulture));
        if (!Regex.IsMatch(digits, @"^1[34]\d\d/\d{1,2}/\d{1,2}$")) return null;
        var parts = digits.Split('/').Select(s=>int.Parse(s,CultureInfo.InvariantCulture)).ToArray();
        try
        {
            var local = new PersianCalendar().ToDateTime(parts[0],parts[1],parts[2],23,59,59,0);
            return new DateTimeOffset(local, TimeSpan.FromMinutes(210)).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
