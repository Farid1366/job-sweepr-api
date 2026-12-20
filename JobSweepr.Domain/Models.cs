using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JobSweepr.Domain;

public static partial class Text
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    public static string Key(string? value) => Spaces().Replace((value ?? "")
        .Normalize(NormalizationForm.FormKC).Replace('ي','ی').Replace('ك','ک').Replace('\u200c',' ')
        .Trim().ToLowerInvariant(), " ");
}

public sealed class Job
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public int? CompanyId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CompanyProfile? Employer { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Company { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("company")]
    public string DisplayCompany => Employer?.Name ?? Company;
    public string Location { get; set; } = "";
    public string Salary { get; set; } = "";
    public string Type { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string Requirements { get; set; } = "";
    public string Skills { get; set; } = "";
    public string Benefits { get; set; } = "";
    public string Education { get; set; } = "";
    public string Experience { get; set; } = "";
    public string About { get; set; } = "";
    public bool Remote { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Logo { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("logo")]
    public string DisplayLogo => Employer is { Logo.Length: > 0 } ? Employer.Logo : Logo;
    public string AlternateLogo => Employer?.AlternateLogo ?? "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string TechIndex { get; set; } = "";
    public void IndexTechnology() => TechIndex = "@ " + Technology.Normalize(string.Join(" ", Title, Category, Description, Requirements, Skills)) + " @";
    // A day-only date is indexed by its earliest possible instant in Tehran.
    public bool DayOnly { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? Published { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("published")]
    public string? DisplayPublished => DayOnly ? Published?.AddMinutes(210).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) : Published?.ToString("O");
    public DateTime? Expires { get; set; }
    public DateTime Discovered { get; set; }
    public DateTime Checked { get; set; }
    public DateTime? ReadAt { get; set; }
    public int? YearsRequired { get; set; }
    public int? PayFrom { get; set; }
    public int? PayTo { get; set; }
    public string Seniority { get; set; } = "";
    public string Industry { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string GroupKey { get; set; } = "";
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public List<ListingCopy> Copies { get; set; } = [];
    public bool Watched => Employer?.Watched == true;
    public bool Expired { get; set; }
    public bool Bookmark { get; set; }
    public bool Hidden { get; set; }
    public string Status { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Tags { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Keywords { get; set; } = "";

    public void Refresh(Job result, DateTime now)
    {
        if (Discovered == default) Discovered = now;
        Checked = now;
        Source = result.Source;
        ExternalId = result.ExternalId;
        Url = result.Url;
        Title = result.Title;
        Company = Keep(Company, result.Company);
        Location = Keep(Location, result.Location);
        Salary = Keep(Salary, result.Salary);
        Type = Keep(Type, result.Type);
        Category = Keep(Category, result.Category);
        Description = Keep(Description, result.Description);
        Requirements = Keep(Requirements, result.Requirements);
        Skills = Keep(Skills, result.Skills);
        Benefits = Keep(Benefits, result.Benefits);
        Education = Keep(Education, result.Education);
        Experience = Keep(Experience, result.Experience);
        About = Keep(About, result.About);
        Remote = result.Remote;
        Logo = Keep(Logo,result.Logo);
        if (result.Published != null) { Published = result.Published; DayOnly = result.DayOnly; }
        IndexTechnology();
        JobSignals.Update(this);
        Expires = result.Expires ?? Expires;
        Expired = result.Expired || Expires <= now;
        Keywords = Text.Key(string.Join(" ", Title, Company, Location, Description, Skills, Category, Requirements, Type, Benefits, Experience, Education));
    }

    private static string Keep(string oldValue, string value) => string.IsNullOrWhiteSpace(value) ? oldValue : value;
}

public sealed class Site
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Minutes { get; set; } = 30;
    public DateTime? LastRun { get; set; }
    public DateTime? NextRun { get; set; }
    public int Pending { get; set; }
    public string Error { get; set; } = "";
}

public sealed class Run
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime? Ended { get; set; }
    public int Added { get; set; }
    public int Checked { get; set; }
    public string Error { get; set; } = "";
}

public sealed class Search
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Criteria { get; set; } = "{}";
    public bool InApp { get; set; }
    public bool Desktop { get; set; }
    public bool Telegram { get; set; }
}

public sealed class Alert
{
    public long Id { get; set; }
    public int SearchId { get; set; }
    public long JobId { get; set; }
    public string Label { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime Created { get; set; }
    public bool InApp { get; set; }
    public bool Desktop { get; set; }
    public bool Telegram { get; set; }
    public bool Seen { get; set; }
    public DateTime? Retry { get; set; }
}

public sealed record Filters(string Q = "", string Exclude = "", string Source = "", string City = "",
    string Company = "", string Type = "", bool Remote = false, bool Salary = false, bool Fresh = false,
    bool IncludeExpired = false, string View = "", string Status = "", string Tag = "", string Sort = "", string Technology = "", bool ExactCompany = false, bool TitleOnly = false,
    string Seniority = "", int? MaxYears = null, int? MinPay = null, int? MaxPay = null, string Industry = "", string Education = "")
{
    public IQueryable<Job> Apply(IQueryable<Job> jobs, DateTime now)
    {
        if (!IncludeExpired) jobs = jobs.Where(j => !j.Expired && (j.Expires == null || j.Expires > now));
        jobs = View == "hidden" ? jobs.Where(j => j.Hidden) : jobs.Where(j => !j.Hidden);
        if (View == "unseen") jobs = jobs.Where(j => j.ReadAt == null);
        if (View == "watching") jobs = jobs.Where(j=>j.Employer!=null && j.Employer.Watched);
        if (!string.IsNullOrEmpty(Seniority)) jobs=jobs.Where(j=>j.Seniority==Seniority);
        if (!string.IsNullOrEmpty(Industry)) jobs=jobs.Where(j=>j.Industry==Industry);
        if (!string.IsNullOrWhiteSpace(Education))
        {
            var degree=Text.Key(Education);
            jobs=jobs.Where(j=>j.Education.ToLower().Contains(degree));
        }
        if (MaxYears.HasValue) jobs=jobs.Where(j=>j.YearsRequired <= MaxYears);
        if (MinPay.HasValue) jobs=jobs.Where(j=>(j.PayTo ?? j.PayFrom)>=MinPay);
        if (MaxPay.HasValue) jobs=jobs.Where(j=>(j.PayFrom ?? j.PayTo)<=MaxPay);
        if (View == "saved") jobs = jobs.Where(j => j.Bookmark);
        if (View == "tracking") jobs = jobs.Where(j => j.Status != "");
        if (Fresh) { var after = now.AddHours(-24); jobs = jobs.Where(j => j.Published > after && j.Published <= now); }
        jobs = Domain.Technology.Filter(jobs,Technology);
        if (Remote) jobs = jobs.Where(j => j.Remote);
        if (Salary) jobs = jobs.Where(j => j.Salary != "");
        if (!string.IsNullOrEmpty(Source)) jobs = jobs.Where(j => j.Source == Source);
        if (!string.IsNullOrEmpty(Status)) jobs = jobs.Where(j => j.Status == Status);
        foreach (var term in Text.Key(Q).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            jobs = TitleOnly
                ? jobs.Where(j=>j.Title.ToLower().Replace("‌"," ").Replace("ي","ی").Replace("ك","ک").Contains(term))
                : jobs.Where(j => j.Keywords.Contains(term) || j.Employer != null &&
                (j.Employer.NativeKey.Contains(term) || j.Employer.LatinKey.Contains(term)));
        foreach (var term in Text.Key(Exclude).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            jobs = jobs.Where(j => !j.Keywords.Contains(term) && (j.Employer == null ||
                !j.Employer.NativeKey.Contains(term) && !j.Employer.LatinKey.Contains(term)));
        var city = Text.Key(City); var company = Text.Key(Company); var type = Text.Key(Type); var tag = Text.Key(Tag);
        if (city != "") jobs = jobs.Where(j => j.Location.ToLower().Contains(city));
        if (company != "")
        {
            var key = CompanyProfile.Key(company);
            jobs = ExactCompany
                ? jobs.Where(j => j.Company == Company || j.Employer != null &&
                    (j.Employer.Name == Company || j.Employer.NativeKey == key || j.Employer.LatinKey == key))
                : jobs.Where(j => j.Company.ToLower().Contains(company) || j.Employer != null &&
                    (j.Employer.NativeKey.Contains(key) || j.Employer.LatinKey.Contains(key) || j.Employer.Name.ToLower().Contains(company)));
        }
        if (type != "") jobs = jobs.Where(j => j.Type.ToLower().Contains(type));
        if (tag != "") jobs = jobs.Where(j => j.Tags.ToLower().Contains(tag));
        return jobs;
    }
}
