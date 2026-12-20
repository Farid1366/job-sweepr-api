using JobSweepr.Application;
using JobSweepr.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace JobSweepr.Infrastructure;

public sealed class Database(DbContextOptions<Database> options) : DbContext(options), IUnitOfWork, IJobRepository
{
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<CompanyProfile> Companies => Set<CompanyProfile>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<Search> Searches => Set<Search>();
    public DbSet<Alert> Alerts => Set<Alert>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Site>().ToTable("Site").HasKey(x => x.Name);
        builder.Entity<Run>().ToTable("Run");
        builder.Entity<Alert>().ToTable("Alert");
        builder.Entity<Search>().ToTable("Search");
        builder.Entity<Site>().Property(x => x.Name).HasMaxLength(20);
        var company = builder.Entity<CompanyProfile>().ToTable("Company");
        company.Property(x => x.NativeKey).HasMaxLength(400);
        company.Property(x => x.LatinKey).HasMaxLength(400);
        company.HasIndex(x => x.NativeKey);
        company.HasIndex(x => x.LatinKey);
        var job = builder.Entity<Job>().ToTable("Job");
        job.HasOne(j=>j.Employer).WithMany().HasForeignKey(j=>j.CompanyId);
        job.Property(x=>x.GroupKey).HasMaxLength(64);
        job.Property(x=>x.Industry).HasMaxLength(32);
        job.Property(x=>x.Seniority).HasMaxLength(16);
        job.HasIndex(x=>new {x.CompanyId,x.GroupKey});
        job.HasIndex(x=>x.CompanyId);
        job.Property(x => x.Source).HasMaxLength(20);
        job.Property(x => x.ExternalId).HasMaxLength(180);
        if (Database.IsSqlServer()) job.Property(x => x.ExternalId).UseCollation("Latin1_General_100_BIN2");
        job.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique();
        job.HasIndex(x => new { x.Hidden, x.Expired, x.Published });
        builder.Entity<Alert>().HasIndex(x => new { x.SearchId, x.JobId }).IsUnique();
        var utc = new ValueConverter<DateTime,DateTime>(d => d, d => DateTime.SpecifyKind(d, DateTimeKind.Utc));
        foreach (var p in builder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
            if (p.ClrType == typeof(DateTime) || p.ClrType == typeof(DateTime?)) p.SetValueConverter(utc);
    }

    public Task<Job?> Get(long id, CancellationToken ct) => Jobs.Include(j=>j.Employer).SingleOrDefaultAsync(j => j.Id == id, ct);
    public async Task<Page> List(FindJobs query, CancellationToken ct)
    {
        const int size = 25;
        var selection = query.Filters.Apply(Jobs.AsNoTracking(), DateTime.UtcNow);
        var groups = new Dictionary<long,List<ListingCopy>>();
        if (query.GroupDuplicates && string.IsNullOrWhiteSpace(query.Filters.Source))
        {
            // First narrow to potential copies using the company/title/location index.
            // Only fold postings that survived the current filters, before counting or paging.
            var possible = await selection.Where(j=>j.CompanyId!=null && j.GroupKey!="" &&
                Jobs.Any(x=>x.CompanyId==j.CompanyId && x.GroupKey==j.GroupKey && x.Source!=j.Source))
                .OrderByDescending(j=>j.Published).ThenByDescending(j=>j.Id)
                .Select(j=>new {j.CompanyId,j.GroupKey,j.Id,j.Source,j.Title,j.Url,j.ReadAt,j.Discovered,j.Published})
                .ToListAsync(ct);
            var folded=new List<long>();
            foreach(var set in possible.GroupBy(x=>(x.CompanyId,x.GroupKey)))
            {
                if(set.Select(x=>x.Source).Distinct().Count()<2)continue;
                var ordered = query.Filters.Sort=="discovered" ? set.OrderByDescending(x=>x.Discovered).ToList() : set.ToList();
                var head=ordered[0];
                // Leave reposts from the same board and older advertising cycles individually accessible.
                var copies=ordered.Where(x=>Math.Abs(((x.Published??x.Discovered)-(head.Published??head.Discovered)).TotalDays)<=45)
                    .DistinctBy(x=>x.Source).Select(x=>new ListingCopy(x.Id,x.Source,x.Url,x.Title,x.ReadAt!=null)).ToList();
                if(copies.Count<2)continue;
                groups[head.Id]=copies;
                folded.AddRange(copies.Skip(1).Select(c=>c.Id));
            }
            if (folded.Count>0) selection=selection.Where(j=>!folded.Contains(j.Id));
        }
        var count = await selection.CountAsync(ct);
        var sorted = query.Filters.Sort switch
        {
            "company" => selection.OrderBy(j => j.Employer != null ? j.Employer.Name : j.Company),
            "discovered" => selection.OrderByDescending(j => j.Discovered),
            _ => selection.OrderByDescending(j => j.Published)
        };
        var jobs = await sorted.ThenByDescending(j => j.Id).Include(j=>j.Employer).Skip((Math.Clamp(query.Page,1,1000000)-1)*size)
            .Take(size).ToListAsync(ct);
        foreach (var job in jobs)
        {
            job.Expired |= job.Expires <= DateTime.UtcNow;
            if(groups.TryGetValue(job.Id,out var copies))job.Copies=copies;
        }
        return new Page(jobs, count, size);
    }
}
