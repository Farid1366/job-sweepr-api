using JobSweepr.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.Infrastructure;

internal static class CompanyDirectory
{
    static CompanyProfile? Choose(CompanyProfile incoming, List<CompanyProfile> matches)
    {
        // If two bilingual employers share just one alias, never guess between them.
        var exact = matches.FirstOrDefault(p => p.NativeKey == incoming.NativeKey && p.LatinKey == incoming.LatinKey);
        if (exact != null) return exact;
        if (matches.Count == 1) return matches[0];
        if (matches.Count == 2 && incoming.NativeKey != "" && incoming.LatinKey != "" &&
            matches.Any(p => p.LatinKey == "") && matches.Any(p => p.NativeKey == ""))
            return matches.First(p=>p.LatinKey=="");
        return null;
    }

    public static async Task Assign(Database db, Job job, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(job.Company)) return;
        var incoming = CompanyProfile.From(job.Company, job.Logo);
        var candidates = await db.Companies.Where(c =>
            incoming.NativeKey != "" && c.NativeKey == incoming.NativeKey ||
            incoming.LatinKey != "" && c.LatinKey == incoming.LatinKey).ToListAsync(ct);
        var matches = candidates.Where(incoming.Compatible).ToList();
        var chosen = Choose(incoming, matches);
        if (chosen == null)
        {
            db.Companies.Add(incoming);
            job.Employer = incoming;
            return;
        }
        chosen.Enrich(incoming);
        job.Employer = chosen;
        // A bilingual posting can connect two previously independent, single-language records.
        if (incoming.NativeKey != "" && incoming.LatinKey != "")
        foreach (var old in matches.Where(c => c != chosen && (c.NativeKey == "" || c.LatinKey == "")))
        {
            chosen.Enrich(old);
            await db.Jobs.Where(j => j.CompanyId == old.Id).ExecuteUpdateAsync(u => u.SetProperty(j => j.CompanyId, chosen.Id),ct);
            db.Companies.Remove(old);
        }
    }

    // Read only the source fields needed to build the directory. Attach stubs so that
    // backfilling older installations writes only the new foreign key on each job.
    public static async Task Backfill(Database db)
    {
        var rows = await db.Jobs.AsNoTracking().Where(j=>j.CompanyId==null && j.Company!="")
            .Select(j=>new {j.Id,j.Company,j.Logo,j.Checked}).ToListAsync();
        if (rows.Count == 0) return;
        var profiles = await db.Companies.ToListAsync();
        var index = new Dictionary<string,List<CompanyProfile>>();
        void AddKey(string key, CompanyProfile profile)
        {
            if (key == "") return;
            if (!index.TryGetValue(key,out var list)) index[key]=list=[];
            if (!list.Contains(profile)) list.Add(profile);
        }
        void Index(CompanyProfile profile)
        {
            AddKey(profile.NativeKey,profile);
            AddKey(profile.LatinKey,profile);
        }
        foreach (var profile in profiles) Index(profile);
        foreach (var row in rows.OrderByDescending(r => r.Company.Contains('|')).ThenByDescending(r => r.Checked))
        {
            var incoming = CompanyProfile.From(row.Company,row.Logo);
            var matches = (index.GetValueOrDefault(incoming.NativeKey) ?? [])
                .Concat(index.GetValueOrDefault(incoming.LatinKey) ?? []).Distinct().Where(incoming.Compatible).ToList();
            var company = Choose(incoming,matches);
            if (company == null)
            {
                company = incoming;
                db.Companies.Add(company);
            }
            else company.Enrich(incoming);
            Index(company);
            var job = new Job { Id = row.Id };
            db.Attach(job);
            job.Employer = company;
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}
