using System.Text.Json;
using JobSweepr.Application;
using JobSweepr.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.Infrastructure;

public sealed class Collector(Database db)
{
    // This local app runs one scheduler. Serialize its short writes across all boards
    // so two sources discovering an employer together cannot create two profiles.
    private static readonly SemaphoreSlim writers = new(1,1);
    public async Task<bool> Save(string source, Link link, Job? incoming, CancellationToken ct)
    {
        await writers.WaitAsync(ct);
        try { return await Persist(source, link, incoming, ct); }
        finally { writers.Release(); }
    }

    private async Task<bool> Persist(string source, Link link, Job? incoming, CancellationToken ct)
    {
        var row = await db.Jobs.SingleOrDefaultAsync(j => j.Source == source && j.ExternalId == link.Id, ct);
        bool added = row == null && incoming != null;
        var now = DateTime.UtcNow;
        if (incoming == null)
        {
            if (row != null) { row.Checked = now; row.Expired = true; }
            await db.SaveChangesAsync(ct);
            return false;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (row == null) { row = new Job(); db.Add(row); }
        row.Refresh(incoming, now);
        await CompanyDirectory.Assign(db,row,ct);
        await db.SaveChangesAsync(ct);
        if (!row.Expired && row.Published > now.AddHours(-24) && row.Published <= now)
        {
            var existing = await db.Alerts.Where(a => a.JobId == row.Id).Select(a => a.SearchId).ToListAsync(ct);
            if (added && row.Watched && !row.Hidden && !existing.Contains(0))
                db.Alerts.Add(new Alert {
                    JobId=row.Id, SearchId=0, Label=row.DisplayCompany,
                    Title=row.Title, Url=row.Url, Created=now, InApp=true
                });
            foreach (var search in await db.Searches.AsNoTracking().ToListAsync(ct))
            {
                if (existing.Contains(search.Id) || !(search.InApp || search.Desktop || search.Telegram)) continue;
                var filter = JsonSerializer.Deserialize<Filters>(search.Criteria, JsonSerializerOptions.Web)!;
                if (!filter.Apply(new[] { row }.AsQueryable(), now).Any()) continue;
                db.Alerts.Add(new Alert {
                    JobId = row.Id, SearchId = search.Id, Label = search.Name,
                    Title = row.Title + " · " + row.DisplayCompany, Url = row.Url, Created = now,
                    InApp = search.InApp, Desktop = search.Desktop, Telegram = search.Telegram
                });
            }
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return added;
    }
}
