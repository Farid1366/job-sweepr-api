using System.Linq.Expressions;
using JobSweepr.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.Infrastructure;

public static class Insights
{
    public sealed record Totals(int Total,int Fresh,int Unseen,int Watching,int Saved,int Tracking);

    public static async Task<Totals> Overview(Database db, DateTime now, CancellationToken ct)
    {
        // One statement keeps sidebar totals consistent while the collectors are adding jobs.
        var active = new Filters().Apply(db.Jobs.AsNoTracking(),now);
        var since = now.AddHours(-24);
        return await active.GroupBy(_=>1).Select(g=>new Totals(
            g.Count(),g.Count(j=>j.Published>since && j.Published<=now),
            g.Count(j=>j.ReadAt==null),g.Count(j=>j.Employer!=null && j.Employer.Watched),
            g.Count(j=>j.Bookmark),g.Count(j=>j.Status!="")
        )).SingleOrDefaultAsync(ct) ?? new Totals(0,0,0,0,0,0);
    }

    static readonly string[] Skills = [".NET","Python","JavaScript","C#","Java","PHP","React","Angular","Docker","Node.js","SQL Server","Excel","WordPress","Figma","Linux","SEO"];

    // Project one boolean per term in a single pass. Only the flags cross the SQL driver.
    static Expression<Func<string,bool[]>> SkillFlags()
    {
        var index=Expression.Parameter(typeof(string),"index");
        var matches=Skills.Select(key=>Expression.Call(index,nameof(string.Contains),null,
            Expression.Constant(" "+Technology.Normalize(key)+" ")));
        return Expression.Lambda<Func<string,bool[]>>(Expression.NewArrayInit(typeof(bool),matches),index);
    }

    public static async Task<object> Report(Database db,CancellationToken ct)
    {
        var now=DateTime.UtcNow;
        var today=now.AddMinutes(210).Date;
        var active=new Filters().Apply(db.Jobs.AsNoTracking(),now);
        var rows=await active.Select(j=>new {
            j.CompanyId,j.Source,j.Published,j.Remote,j.PayFrom,j.PayTo,j.ReadAt,j.Bookmark,j.Status,j.Seniority,j.Industry
        }).ToListAsync(ct);
        var days=Enumerable.Range(0,14).Select(i=>today.AddDays(i-13)).Select(date => new {
            date=date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            count=rows.Count(r=>r.Published?.AddMinutes(210).Date==date && r.Published<=now)
        }).ToArray();
        var sources=rows.GroupBy(r=>r.Source).Select(g=>new {key=g.Key,count=g.Count(),
            fresh=g.Count(r=>r.Published>now.AddHours(-24) && r.Published<=now)})
            .OrderByDescending(x=>x.count).ToArray();
        // Indexed terms are already lowercased and normalized. Use literal comparisons on SQL Server.
        var indexes=db.Database.IsSqlServer()
            ? active.Select(j=>EF.Functions.Collate(j.TechIndex,"Latin1_General_100_BIN2"))
            : active.Select(j=>j.TechIndex);
        var hits=new int[Skills.Length];
        await foreach(var flags in indexes.Select(SkillFlags()).AsAsyncEnumerable().WithCancellation(ct))
            for(int i=0;i<flags.Length;i++) if(flags[i])hits[i]++;
        var skills=Skills.Select((key,i)=>new {key,count=hits[i]}).Where(s=>s.count>0);
        return new {
            total=rows.Count,remote=rows.Count(r=>r.Remote),read=rows.Count(r=>r.ReadAt!=null),
            tracking=rows.Count(r=>r.Status!=""),saved=rows.Count(r=>r.Bookmark),
            paid=rows.Count(r=>r.PayFrom!=null||r.PayTo!=null),
            companies=rows.Where(r=>r.CompanyId!=null).Select(r=>r.CompanyId).Distinct().Count(),
            days,sources,skills,
            levels=rows.Where(r=>r.Seniority!="").GroupBy(r=>r.Seniority).Select(g=>new {key=g.Key,count=g.Count()}).OrderByDescending(x=>x.count),
            sectors=rows.Where(r=>r.Industry!="").GroupBy(r=>r.Industry).Select(g=>new {key=g.Key,count=g.Count()}).OrderByDescending(x=>x.count)
        };
    }
}
