using System.IO.Compression;
using System.Text;
using System.Text.Json;
using JobSweepr.Application;
using JobSweepr.Domain;
using JobSweepr.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

if (args.Contains("--probe"))
{
    using var http = new HttpClient(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All
    });
    http.DefaultRequestHeaders.UserAgent.ParseAdd("JobSweepr/1.0");
    var web = new PublicWeb(http);
    await Task.WhenAll(new Source[] { new Quera(web), new Karboom(web), new IranTalent(web), new IranEstekhdam(web) }
        .Select(async board =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await foreach (var entry in board.Discover(timeout.Token))
            {
                var post = await board.Read(entry, timeout.Token);
                Console.WriteLine($"{board.Name} {post?.Title} • {post?.Company} • {post?.Location} • {post?.Published:u} / {post?.Expires:u} • {post?.Description.Length} chars");
                if (post == null || post.Company.Length == 0 || post.Description.Length == 0 || post.Published == null)
                    throw new Exception($"Incomplete {board.Name} listing");
                return;
            }
            throw new Exception($"No links on {board.Name}");
        }));
    return;
}

int passed = 0;
void Check(bool ok, string title)
{
    if (!ok) throw new Exception("Failed: " + title);
    Console.WriteLine("PASS " + title);
    passed++;
}
var link = new Link("321", "https://jobvision.ir/jobs/321/example");
string markup = """
    <script type="application/ld+json">{"@graph":[{"@type":"JobPosting",
     "title":"Developer","description":"Build &amp; test","datePosted":"2026-10-01T13:30:00",
     "hiringOrganization":{"name":"Test Co"},"jobLocation":{"address":{"addressRegion":"تهران"}},
     "jobBenefits":"Lunch","employmentType":"full-time"}]}</script>
    """;
var job = ListingParser.Parse("jobvision", link, markup)!;
Check(job.Title == "Developer" && job.Company == "Test Co" && job.Description == "Build & test" &&
    job.Location == "تهران" && job.Benefits == "Lunch", "Jobvision structured details");
Check(job.Published == DateTime.Parse("2026-10-01T10:00:00Z").ToUniversalTime(), "Tehran time converted to UTC");
Check(ListingParser.Timestamp("2026-10-01") == null, "No invented time on date-only posts");
Check(ListingParser.Parse("jobvision", link, "<h1>Sign in</h1>") == null, "No sign-in placeholders");
var anchors = Jobinja.Links("""
<a href="/companies/example/jobs/A7h/a?foo=1">Title</a><a href="/companies/example/jobs/A7h/a">Apply</a>
<a href="https://example.org/companies/example/jobs/33/a">Ignore</a>
""");
Check(anchors.Count == 1 && anchors[0].Id == "A7h" && !anchors[0].Url.Contains('?'), "Jobinja link normalization");
var ij = ListingParser.Parse("jobinja",anchors[0],"""
<h1>توسعه دهنده</h1><div class="o-box__text job-description">شرح فرصت<br/>شرایط</div>
<div itemprop="hiringOrganization">شرکت</div>
""");
Check(ij is { Company:"شرکت", Description:"شرح فرصت\nشرایط" }, "Jobinja HTML details");
using var buf = new MemoryStream();
using (var zip = new GZipStream(buf, CompressionMode.Compress, true))
    zip.Write(Encoding.UTF8.GetBytes("""
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"><url><loc>https://jobvision.ir/jobs/321/x</loc>
<image xmlns="http://www.google.com/schemas/sitemap-image/1.1"><loc>https://jobvision.ir/company/logo/111</loc></image>
</url><url><loc>https://example.org/jobs/123</loc></url></urlset>
"""));
Check(Jobvision.Entries(Jobvision.Map(buf.ToArray())).Single().Id=="321","Compressed sitemaps and host boundaries");

var qmap = Encoding.UTF8.GetBytes("""
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
<url><loc>https://quera.org/magnet/jobs/8xvp9</loc><lastmod>2026-12-15</lastmod></url>
<url><loc>https://quera.org/magnet/jobs/category/programming</loc></url>
<url><loc>https://example.org/magnet/jobs/9x9x9</loc></url>
</urlset>
""");
var qlink=Quera.Entries(qmap).Single();
Check(qlink.Id=="8xvp9" && qlink.Modified!=null,"Quera sitemap excludes category and external links");
var qjob=ListingParser.Parse("quera",qlink,"""
<script type="application/ld+json">{"@type":"JobPosting","title":"SRE","description":"&lt;p&gt;Operate services&lt;/p&gt;",
"skills":["Linux","Docker"],"datePosted":"2026-12-15","hiringOrganization":{"name":"Example","description":"&lt;p&gt;Cloud&lt;/p&gt;"}}</script>
""");
Check(qjob is {Description:"Operate services",Skills:"Linux, Docker",DayOnly:true, About:"Cloud"},"Quera encoded description and skills");
var klinks=Karboom.Links("""
<a href="/jobs/abcdef/role">job</a><a href="/jobs/abcdef/role?q=test">duplicate</a>
<a href="/jobs/programming">category</a><a href="/jobs/sokan_academy/other">excluded</a>
""");
Check(klinks.Count==1 && klinks[0].Id=="abcdef","Karboom cards, deduplication and exclusions");
var kjob=ListingParser.Parse("karboom",klinks[0],"""
<script type="application/ld+json">{"@type":"JobPosting","title":"UI","responsibilities":"&lt;ul&gt;
&lt;li&gt;Design interfaces&lt;/li&gt;&lt;/ul&gt;","validThrough":"2027-01-14 11:24:26am"}</script>
""");
Check(kjob is { Description:"Design interfaces",Expires:not null },"Karboom multiline structured responsibilities");
var tlink=IranTalent.Links("""
<a href="/en/job/software-developer/123">Job</a><a href="/en/job/changed-title/123">Duplicate</a>
<a href="/en/jobs/jobs-in-tehran">Jobs</a><a href="https://unrelated.example/en/job/other/12">Other</a>
""").Single();
Check(tlink.Id=="123" && tlink.Url.EndsWith("/software-developer/123"), "IranTalent canonical detail links");
var tjob=ListingParser.Parse("irantalent",tlink,"""
<script type="application/ld+json">{"@type":"JobPosting","description":null,"datePosted":"2026-12-15T16:02:52.000000Z","title":"Developer"}</script>
<p class="description pre-wrap">Build apps<br>Test them</p>
""");
Check(tjob is {Description:"Build apps\nTest them",Published:not null},"IranTalent visible description fallback");
Check(!PublicWeb.Allowed(new("https://www.irantalent.com/en/jobs?page=2"),"irantalent") &&
    !PublicWeb.Allowed(new("https://www.irantalent.com/en/jobs/job-fair"),"irantalent") &&
    PublicWeb.Allowed(new("https://karboom.io/jobs?page=2"),"karboom") &&
    !PublicWeb.Allowed(new("https://karboom.io/jobs?q=dev"),"karboom") &&
    !PublicWeb.Allowed(new("http://quera.org/magnet/jobs/8xvp9"),"quera") &&
    !PublicWeb.Allowed(new("https://admin@iranestekhdam.ir/test-job"),"iranestekhdam"),"Public route constraints");
var emap=Encoding.UTF8.GetBytes("""
<urlset><url><loc>https://iranestekhdam.ir/استخدام-برنامه-نویس</loc></url>
<url><loc>https://iranestekhdam.ir/jobs/category</loc></url></urlset>
""");
var elink=IranEstekhdam.Entries(emap).Single();
Check(elink.Id.Length==64 && elink.Id==IranEstekhdam.Entries(emap).Single().Id,"Stable Iran Estekhdam slug key");
var ejob=ListingParser.Parse("iranestekhdam",elink,"""
<article><h1><a href="URL">Developer</a></h1>
<div class="company-title">Example Co</div><div class="state">Tehran</div>
<time datetime="2026-12-15T19:55:03+03:30"></time>
<div class="contacts-item"><i class="fal fa-home"></i><span class="cn-badge">دورکاری</span></div>
<div id="main-content"><p>Build products</p></div>
<ul><li><span><span>مهلت</span></span><span class="val">۱۴۰۵/۱۰/۲۷</span></li></ul></article>
""".Replace("URL",new string('x',520)));
Check(ejob is {Title:"Developer",Description:"Build products",Remote:true,Company:"Example Co",Location:"Tehran"} &&
    ejob.Published == new DateTime(2026,12,15,16,25,3,DateTimeKind.Utc) &&
    ejob.Expires == new DateTime(2027,1,17,20,29,59,DateTimeKind.Utc),"Iran Estekhdam HTML and Persian calendar deadline");

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
await using var db = new Database(new DbContextOptionsBuilder<Database>().UseSqlite(connection).Options);
await db.Database.EnsureCreatedAsync();
var collector = new Collector(db);
var now = DateTime.UtcNow;
job.Published = now.AddHours(-1);
db.Searches.Add(new Search {Name="Dev", InApp=true, Desktop=true, Telegram=true,
    Criteria=JsonSerializer.Serialize(new Filters(Q:"developer",City:"تهران"),JsonSerializerOptions.Web)});
await db.SaveChangesAsync();
Check(await collector.Save("jobvision", link, job, default), "Initial import");
var row = await db.Jobs.SingleAsync();
row.Notes = "Follow up"; row.Bookmark = true; row.Status = "applied"; row.Tags = "next";
await db.SaveChangesAsync();
Check(!await collector.Save("jobvision", link, job, default) && await db.Jobs.CountAsync()==1, "Repeat refresh");
Check(row.Notes=="Follow up" && row.Bookmark && row.Status=="applied" && row.Tags=="next","Preserve personal state");
Check(await db.Alerts.CountAsync(a=>a.InApp && a.Telegram && a.Desktop)==1,"One notification per search and posting");
job.Source="jobinja"; job.Published=now.AddDays(-3);
await collector.Save("jobinja",link,job,default);
Check(await db.Jobs.CountAsync()==2,"Independent source IDs");
Check(await new Filters(Fresh:true).Apply(db.Jobs,now).CountAsync()==1 && await db.Alerts.CountAsync()==1,"Published within 24 hours");
var result = await db.List(new FindJobs(new Filters(Q:"DEVELOPER", Tag:"next", Status:"applied")),default);
Check(result.Total==1, "Combined search and tracking");
Check(await new Filters(Exclude:"TEST CO").Apply(db.Jobs,now).CountAsync()==0,"Exclusion");
await collector.Save("jobvision",link,null,default);
Check(await new Filters().Apply(db.Jobs,now).CountAsync()==1 && await new Filters(IncludeExpired:true).Apply(db.Jobs,now).CountAsync()==2, "Expired retained but hidden");
Check(Text.Key("كاربردي") == "کاربردی", "Persian character normalization");
var tech = new Job();
tech.Refresh(new Job {Title = "ASP.NET Core / JavaScript developer", Skills = "C#, Angular, React.js, C++, Node.js"}, now);
var sample = new[] { tech }.AsQueryable();
foreach(var key in new[]{".NET", "C#", "Angular", "React", "C++", "Vue, Node.js"})
    Check(new Filters(Technology:key).Apply(sample,now).Any(), "Technology: " + key);
Check(!new Filters(Technology:"Java").Apply(sample,now).Any(),"JavaScript does not match Java");
var dated = ListingParser.Parse("jobinja", anchors[0],markup.Replace("2026-10-01T13:30:00","2026-10-01"))!;
Check(dated.DayOnly && dated.DisplayPublished=="2026-10-01", "Jobinja preserves date precision");
Check(new Filters(Fresh:true).Apply(new[]{dated}.AsQueryable(),new DateTime(2026,10,1,17,0,0,DateTimeKind.Utc)).Any(),"Today in Tehran");
Check(!new Filters(Fresh:true).Apply(new[]{dated}.AsQueryable(),new DateTime(2026,10,1,21,0,0,DateTimeKind.Utc)).Any(),"Previous date without an exact time");
db.ChangeTracker.Clear();
var oldJob = new Job { Source="jobvision",ExternalId="old",Company="اسنپ فود",Title="Support",Notes="Keep",Bookmark=true,Tags="later",Status="applied" };
db.Add(oldJob);
db.Add(new Job { Source="jobinja",ExternalId="mapped",Company="اسنپ فود | Snappfood",Logo="https://jobinja.ir/logo.png" });
db.Add(new Job { Source="jobvision",ExternalId="another",Company="اسنپ شاپ | SnappShop",Logo="https://jobvision.ir/shop.jpg" });
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
await JobUpgrade.Upgrade(db);
await JobUpgrade.Upgrade(db);
var legacy=await db.Get(oldJob.Id,default);
Check(legacy is {Company:"اسنپ فود",DisplayCompany:"اسنپ فود | Snappfood",DisplayLogo:"https://jobinja.ir/logo.png",Notes:"Keep",Bookmark:true,Status:"applied",Tags:"later"},
    "Repeat upgrades preserve original job details and share bilingual profiles");
var profileId=legacy!.CompanyId;
Check(profileId!=null && (await db.Jobs.SingleAsync(j=>j.ExternalId=="another")).CompanyId!=profileId,"Different Snapp companies stay separate");
db.ChangeTracker.Clear();
async Task AddCompanyJob(string id,string name,string logo="")
{
    await collector.Save("irantalent",new Link(id,"https://www.irantalent.com/en/job/test/"+id),
        new Job {Source="irantalent",ExternalId=id,Company=name,Logo=logo,Title="Analyst"},default);
    db.ChangeTracker.Clear();
}
await AddCompanyJob("700","Snapp Food","https://images.irtalent.cloud/logo.jpg");
await AddCompanyJob("701","اسنپ‌فود");
var snapp=await db.List(new FindJobs(new Filters(Company:"snappfood")),default);
Check(snapp.Total==4 && snapp.Items.All(j=>j.CompanyId==profileId && j.AlternateLogo=="https://images.irtalent.cloud/logo.jpg"),"English and Persian aliases share the same backup logo");
Check((await db.List(new FindJobs(new Filters(Company:"اسنپ فود",ExactCompany:true)),default)).Total==4 &&
    (await db.List(new FindJobs(new Filters(Q:"Snappfood")),default)).Total==4, "Existing company filters and keyword searches follow aliases");
var json=JsonSerializer.Serialize(snapp.Items[0],JsonSerializerOptions.Web);
using (var doc=JsonDocument.Parse(json))
    Check(doc.RootElement.GetProperty("company").GetString()=="اسنپ فود | Snappfood" &&
        doc.RootElement.GetProperty("logo").GetString()=="https://jobinja.ir/logo.png","API displays canonical brand without exposing duplicate fields");
await AddCompanyJob("800","تست آزمایشی");
await AddCompanyJob("801","Example Demo");
await AddCompanyJob("802","تست آزمایشی | Example Demo");
Check((await db.List(new FindJobs(new Filters(Company:"Example Demo")),default)).Total==3,"Later bilingual listing links existing single-language records");
await AddCompanyJob("803","شرکت دیگر | Example Demo");
Check((await db.List(new FindJobs(new Filters(Company:"شرکت دیگر",ExactCompany:true)),default)).Total==1,"Conflicting bilingual names stay separate");
Check(PublicWeb.Allowed(new("https://jobvision.ir/company/logo/994.jpeg"),"logo") &&
    !PublicWeb.Allowed(new("https://jobvision.ir/users/1"),"logo") &&
    !PublicWeb.Allowed(new("https://jobvision.ir.example.net/company/logo/994.jpeg"),"logo"),"Logo fetches restricted to known image hosts and paths");
await db.Database.ExecuteSqlRawAsync("""
ALTER TABLE [Job] RENAME TO [Jobs];
ALTER TABLE [Company] RENAME TO [Companies];
ALTER TABLE [Site] RENAME TO [Sites];
ALTER TABLE [Run] RENAME TO [Runs];
ALTER TABLE [Search] RENAME TO [Searches];
ALTER TABLE [Alert] RENAME TO [Alerts];
""");
await JobUpgrade.Upgrade(db);
await JobUpgrade.Upgrade(db);
var tableNames = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'").ToListAsync();
Check(tableNames.ToHashSet().SetEquals(["Job","Company","Site","Run","Search","Alert"]), "Upgrades all six tables to singular names");
Check((await db.Get(oldJob.Id,default)) is {Notes:"Keep",Bookmark:true,DisplayCompany:"اسنپ فود | Snappfood"} &&
    await db.Alerts.CountAsync()==1, "Legacy table rename preserves jobs, employer links and notifications");
Check((await db.List(new FindJobs(new Filters(Q:"Analyst",TitleOnly:true)),default)).Total>0 &&
    (await db.List(new FindJobs(new Filters(Q:"Snappfood",TitleOnly:true)),default)).Total==0,
    "CV role searches require the role in the job title");
Check(JobSignals.Pay("از ۲۴,۰۰۰,۰۰۰ تومان","jobinja")== (24000000,(int?)null) &&
      JobSignals.Pay("از 21 الی 25 میلیون","iranestekhdam")== (21000000,25000000) &&
      JobSignals.Pay("۳ تا ۶ تومان","karboom")== ((int?)null,(int?)null) &&
      JobSignals.Pay("300000000 IRR","other")== (30000000,30000000), "Salary units, unknowns and Persian numbers");
Job Example(string source,string key,string title="Senior Engineer") => new() {
    Title=title,Source=source,ExternalId=key,Url="https://example.com/"+key,
    Company="Test Hospital",Location="Tehran",Experience="سه تا شش سال",Education="Bachelor",
    Salary="۳۰ تا ۵۰ میلیون تومان",Published=DateTime.UtcNow.AddMinutes(-2),Skills="Docker"
};
var sampleJob=Example("jobinja","unique1");
await collector.Save(sampleJob.Source,new Link(sampleJob.ExternalId,sampleJob.Url),sampleJob,default);
db.ChangeTracker.Clear();
var posted=await db.Jobs.Include(j=>j.Employer).SingleAsync(j=>j.ExternalId=="unique1");
posted.Employer!.Watched=true;posted.ReadAt=DateTime.UtcNow;posted.Notes="Keep on duplicate";
await db.SaveChangesAsync();db.ChangeTracker.Clear();
foreach(var source in new[]{"jobvision","quera"}){
    var record=Example(source,"second-"+source);
    if(source=="quera")record.Location="Shiraz";
    await collector.Save(source,new Link(record.ExternalId,record.Url),record,default);
    db.ChangeTracker.Clear();
}
var both=new Filters(Company:"Test Hospital",Seniority:"senior",MaxYears:3,Education:"bachelor",MinPay:40000000,MaxPay:55000000,Industry:"health");
var grouped=await db.List(new FindJobs(both,GroupDuplicates:true),default);
Check(grouped.Total==2 && grouped.Items.Single(j=>j.Copies.Count>0).Copies.Count==2,"Copies collapse across boards but stay separate across cities");
Check((await db.List(new FindJobs(both),default)).Total==3 && (await db.List(new FindJobs(both with {Source="jobinja"},GroupDuplicates:true),default)).Total==1,"Grouping is reversible and respects source");
Check((await db.List(new FindJobs(both with { MaxYears=2 }),default)).Total==0 &&
    (await db.List(new FindJobs(both with { MinPay=51000000 }),default)).Total==0,"Experience ceiling and salary overlap");
Check((await db.List(new FindJobs(both with {View="unseen"}),default)).Total==2 &&
    (await db.List(new FindJobs(both with {View="watching"}),default)).Total==3,"Read state and company watchlist");
await collector.Save(sampleJob.Source,new Link(sampleJob.ExternalId,sampleJob.Url),sampleJob,default);
db.ChangeTracker.Clear();
Check((await db.Get(posted.Id,default)) is {ReadAt:not null,Notes:"Keep on duplicate",Watched:true} &&
    (await db.Alerts.CountAsync(a=>a.SearchId==0))==2,"Refresh preserves personal state and sends one watch alert per new posting");
var report = JsonSerializer.SerializeToElement(await Insights.Report(db,default));
var totals = await Insights.Overview(db, DateTime.UtcNow,default);
Check(totals.Total==report.GetProperty("total").GetInt32() && totals.Watching==3 &&
    totals.Unseen==totals.Total-report.GetProperty("read").GetInt32(),"Sidebar counters and analytics use consistent active listings");
var docker = report.GetProperty("skills").EnumerateArray().Single(x=>x.GetProperty("key").GetString()=="Docker");
Check(docker.GetProperty("count").GetInt32()==await new Filters(Technology:"Docker").Apply(db.Jobs,DateTime.UtcNow).CountAsync(),
    "Analytics counts skills consistently with the technology filter");
Console.WriteLine($"{passed} checks passed.");
