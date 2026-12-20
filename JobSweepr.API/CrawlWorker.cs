using System.Collections.Concurrent;
using System.Threading.Channels;
using JobSweepr.Application;
using JobSweepr.Domain;
using JobSweepr.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.API;

public sealed class Scheduler
{
    private readonly ConcurrentDictionary<string, Channel<bool>> signals = new();
    public Channel<bool> For(string name) => signals.GetOrAdd(name, _ => Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }));
    public ConcurrentDictionary<string, bool> Running { get; } = new();
}

public sealed class CrawlWorker(IServiceScopeFactory factory, IEnumerable<IJobSource> sources,
    Scheduler scheduler, ILogger<CrawlWorker> log, IConfiguration config) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.WhenAll(sources.Select(source => Schedule(source, ct)));

    private async Task Schedule(IJobSource source, CancellationToken ct)
    {
        var name = source.Name;
        var reader = scheduler.For(name).Reader;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = factory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Database>();
                var site = await db.Sites.SingleAsync(s => s.Name == name, ct);
                bool manual = reader.TryRead(out var request) && request;
                if (!manual && (!site.Enabled || site.NextRun > DateTime.UtcNow))
                {
                    var wait = site.Enabled ? site.NextRun!.Value - DateTime.UtcNow : TimeSpan.FromMinutes(5);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(100));
                    try { await reader.WaitToReadAsync(timeout.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) {}
                    continue;
                }
                scheduler.Running[name] = true;
                await Crawl(db, source, site, reader, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Schedule error for {Site}: {Error}", name, e.Message);
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            finally { scheduler.Running.TryRemove(name, out _); }
        }
    }

    private async Task Crawl(Database db, IJobSource source, Site site, ChannelReader<bool> signal, CancellationToken ct)
    {
        var run = new Run { Started = DateTime.UtcNow, Source = source.Name };
        db.Runs.Add(run);
        site.LastRun = run.Started;
        site.NextRun = run.Started.AddMinutes(site.Minutes);
        site.Error = "";
        await db.SaveChangesAsync(ct);
        try
        {
            var known = await db.Jobs.AsNoTracking().Where(j => j.Source == source.Name)
                .Select(j => new { j.ExternalId, j.Checked, j.Url, j.Expired, j.Expires, j.Published })
                .ToDictionaryAsync(j => j.ExternalId, ct);
            var justChecked = new HashSet<string>();
            var links = new Dictionary<string, Link>();
            int failed = 0;
            async Task Fetch(Link link)
            {
                Job? fields;
                try
                {
                    fields = await source.Read(link, ct);
                    failed = 0;
                }
                catch (Exception e) when (!ct.IsCancellationRequested &&
                    (e is InvalidDataException or TaskCanceledException ||
                     e is HttpRequestException { StatusCode: null or System.Net.HttpStatusCode.RequestTimeout
                         or >= System.Net.HttpStatusCode.MultipleChoices and < System.Net.HttpStatusCode.BadRequest
                         or >= System.Net.HttpStatusCode.InternalServerError }))
                {
                    if (++failed >= 4) throw;
                    run.Error = $"Skipped listing {link.Id}: {e.Message}";
                    await Task.Delay(TimeSpan.FromSeconds(2 * failed * failed), ct);
                    return;
                }
                using var scope = factory.CreateScope();
                var collector = scope.ServiceProvider.GetRequiredService<Collector>();
                if (await collector.Save(source.Name, link, fields, ct)) run.Added++;
                run.Checked++;
                site.Pending = Math.Max(0,site.Pending-1);
                if (run.Checked <= 5 || run.Checked % 10 == 0) await db.SaveChangesAsync(ct);
                await Task.Delay(Math.Max(1100, config.GetValue("Crawler:DelayMs", 1800)), ct);
            }
            bool Stop() => signal.TryPeek(out _) || DateTime.UtcNow >= site.NextRun;
            await foreach (var link in source.Discover(ct))
            {
                if (Stop()) break;
                if (!links.TryAdd(link.Id, link)) continue;
                // Show the first batch while additional category and search pages are still being read.
                if ((source.Name == "jobinja" || source.Name is "karboom" or "irantalent" && justChecked.Count < 25)
                    && (!known.TryGetValue(link.Id,out var seen) || source.Name=="jobinja" && seen.Published == null))
                {
                    await Fetch(link);
                    justChecked.Add(link.Id);
                }
            }
            if (links.Count == 0 && !Stop()) throw new InvalidDataException("No recognized listings. Previous jobs retained.");
            var refreshBefore = DateTime.UtcNow.AddDays(-3);
            // Absence from a sitemap never expires a job. Recheck its own URL first.
            var missing = known.Values.Where(j => !links.ContainsKey(j.ExternalId) && !j.Expired &&
                    !(j.Expires < DateTime.UtcNow) && j.Checked < refreshBefore)
                .OrderBy(j => j.Checked).Take(12).Select(j => new Link(j.ExternalId, j.Url));
            var due = links.Values.Where(link => !justChecked.Contains(link.Id) &&
                    (!known.TryGetValue(link.Id, out var last) || link.Modified > last.Checked || last.Checked < refreshBefore))
                .OrderBy(link => known.ContainsKey(link.Id))
                .ThenByDescending(link => link.Modified).ThenByDescending(link => long.TryParse(link.Id,out var n) ? n : 0)
                .ToList();
            var pending = due.Take(30).Concat(missing).Concat(due.Skip(30)).ToList();
            site.Pending = pending.Count;
            await db.SaveChangesAsync(ct);
            foreach (var link in pending)
            {
                if (Stop()) break;
                await Fetch(link);
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            site.Error = run.Error = error is DbUpdateException ? "Could not save listing." : error.Message;
            log.LogWarning("{Site} crawl stopped: {Reason}", site.Name, site.Error);
        }
        finally
        {
            run.Ended = DateTime.UtcNow;
            if (ct.IsCancellationRequested)
            {
                run.Error = "Interrupted";
                site.NextRun = DateTime.UtcNow;
                db.Entry(site).Property(s => s.NextRun).IsModified = true;
            }
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }
}
