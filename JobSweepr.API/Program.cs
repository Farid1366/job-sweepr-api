using System.Net;
using System.Text.Json;
using FluentValidation;
using JobSweepr.API;
using JobSweepr.Application;
using JobSweepr.Domain;
using JobSweepr.Infrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args.Where(a => a is not "--open" and not "--schema" and not "--import-preview" and not "--check-sql" and not "--check-dashboard").ToArray());
var cfg = builder.Configuration;
var services = builder.Services;
bool portable = cfg["Database:Provider"] == "SQLite";
var sqlString = portable || args.Contains("--schema") ? cfg["Database:ConnectionString"] : SqlStartup.Connection(cfg);
var docker = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
int port = cfg.GetValue("Dashboard:Port", 5284);
builder.WebHost.UseUrls(docker ? "http://0.0.0.0:8080" : $"http://127.0.0.1:{port}");
builder.Host.UseSerilog((_, logger) => logger.MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning).WriteTo.Console());
bool localSql = !portable && cfg["Database:Transport"] == "node";
if (localSql) services.AddSingleton(_ => new LocalSql(sqlString!));
services.AddDbContext<Database>((sp,opt) =>
{
    if (portable) opt.UseSqlite(cfg["Database:Local"] ?? "Data Source=JobSweepr.db");
    else if (localSql) opt.UseSqlServer(new LocalConnection(sp.GetRequiredService<LocalSql>()), contextOwnsConnection:true);
    else opt.UseSqlServer(sqlString);
});
services.AddScoped<IJobRepository>(sp => sp.GetRequiredService<Database>());
services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<Database>());
services.AddScoped<IValidator<EditJob>, EditValidator>();
services.AddMediatR(c => c.RegisterServicesFromAssemblyContaining<FindHandler>());
services.AddScoped<Collector>();
services.AddSingleton<Scheduler>();
services.AddSingleton<LogoCache>();
services.AddHttpClient<PublicWeb>(c => {
    c.Timeout = TimeSpan.FromSeconds(55);
    c.MaxResponseContentBufferSize = 32 * 1024 * 1024;
    c.DefaultRequestHeaders.UserAgent.ParseAdd("JobSweepr/1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler {
    AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false, UseCookies = false
});
services.AddHttpClient("telegram").RemoveAllLoggers();
services.AddTransient<IJobSource, Jobvision>();
services.AddTransient<IJobSource, Jobinja>();
services.AddTransient<IJobSource, Quera>();
services.AddTransient<IJobSource, IranTalent>();
services.AddTransient<IJobSource, Karboom>();
services.AddTransient<IJobSource, IranEstekhdam>();
if (!cfg.GetValue<bool>("Crawler:Paused")) services.AddHostedService<CrawlWorker>();
services.AddHostedService<TelegramWorker>();

var app = builder.Build();
string[] crawlerNames;
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Database>();
    if (args.Contains("--schema"))
    {
        Console.Write(db.Database.GenerateCreateScript());
        return;
    }
    if (args.Contains("--check-dashboard"))
    {
        // Read-only check for an existing installation, without upgrades or workers.
        var totals=await Insights.Overview(db,DateTime.UtcNow,default);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        var report=JsonSerializer.SerializeToElement(await Insights.Report(db,default));
        Console.WriteLine($"Dashboard ready. {totals.Total} active jobs, {report.GetProperty("skills").GetArrayLength()} skills. Analytics took {timer.ElapsedMilliseconds} ms.");
        return;
    }
    if (args.Contains("--check-sql"))
    {
        if (portable) throw new InvalidOperationException("SQL check requires SQL Server.");
        var check = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(sqlString);
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(check.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) + N' / ' + DB_NAME()";
        Console.WriteLine("SQL connected to " + await command.ExecuteScalarAsync());
        return;
    }
    if (args.Contains("--import-preview"))
    {
        if (portable) throw new InvalidOperationException("Use SQL Server as the import target.");
        await db.Database.EnsureCreatedAsync();
        await JobUpgrade.Upgrade(db);
        await SqlStartup.Import(db, cfg["Database:Local"] ?? "Data Source=JobSweepr.db");
        return;
    }
    if (!localSql) await db.Database.EnsureCreatedAsync();
    await JobUpgrade.Upgrade(db);
    if (db.Database.IsSqlite())
        await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=10000;");
    crawlerNames = scope.ServiceProvider.GetServices<IJobSource>().Select(source => source.Name).ToArray();
    foreach (var name in crawlerNames)
        if (!await db.Sites.AnyAsync(s => s.Name == name)) db.Sites.Add(new Site { Name = name });
    if (!cfg.GetValue<bool>("Crawler:Paused"))
    foreach (var run in await db.Runs.Where(x => x.Ended == null).ToListAsync())
    {
        run.Ended = DateTime.UtcNow;
        run.Error = "Interrupted";
        var site = await db.Sites.SingleOrDefaultAsync(s => s.Name == run.Source);
        if (site?.Enabled == true) site.NextRun = DateTime.UtcNow;
    }
    await db.SaveChangesAsync();
}
app.Use(async (ctx, next) => {
    var req = ctx.Request;
    if (req.Method != "GET" && req.Method != "HEAD" && req.Headers.Origin.Count > 0 &&
        req.Headers.Origin != $"{req.Scheme}://{req.Host}" && req.Headers.Origin != "http://localhost:4200")
    { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    try { await next(); }
    catch (ValidationException ex) { await Results.ValidationProblem(ex.Errors.GroupBy(x=>x.PropertyName)
        .ToDictionary(g=>g.Key,g=>g.Select(x=>x.ErrorMessage).ToArray())).ExecuteAsync(ctx); }
});
app.UseDefaultFiles();
app.UseStaticFiles();
var api = app.MapGroup("/api");
api.MapPost("/jobs/query", (FindJobs query, ISender sender, CancellationToken ct) => sender.Send(query, ct));
api.MapGet("/jobs", (string? q, string? source, int? page, ISender sender, CancellationToken ct) =>
    sender.Send(new FindJobs(new Filters(Q: q ?? "", Source: source ?? ""), page ?? 1), ct));
api.MapGet("/jobs/{id:long}", async (long id, Database db, CancellationToken ct) =>
    await db.Get(id, ct) is {} job ? Results.Ok(job) : Results.NotFound());
api.MapPut("/jobs/{id:long}", async (long id, EditJob edit, ISender sender, CancellationToken ct) =>
    await sender.Send(edit with { Id = id }, ct) is {} job ? Results.Ok(job) : Results.NotFound());
api.MapPut("/jobs/{id:long}/read", async (long id, ReadState state, Database db, CancellationToken ct) =>
{
    DateTime? time = state.Read ? DateTime.UtcNow : null;
    var changed = await db.Jobs.Where(j=>j.Id==id).ExecuteUpdateAsync(s=>s.SetProperty(j=>j.ReadAt,time),ct);
    return changed==0 ? Results.NotFound() : Results.Ok(new { readAt=time });
});
api.MapPut("/companies/{id:int}/watch", async (int id, WatchState state, Database db, CancellationToken ct) =>
{
    var changed = await db.Companies.Where(c=>c.Id==id).ExecuteUpdateAsync(s=>s.SetProperty(c=>c.Watched,state.Watched),ct);
    return changed==0 ? Results.NotFound() : Results.Ok(new { state.Watched });
});
api.MapGet("/analytics",(Database db,CancellationToken ct)=>Insights.Report(db,ct));
api.MapGet("/companies/{id:int}/logo", async (int id, LogoCache logos, HttpResponse response) =>
{
    var logo = await logos.Get(id);
    if (logo == null) return Results.NotFound();
    response.Headers.CacheControl = "private, max-age=21600";
    return Results.Bytes(logo.Bytes, logo.ContentType);
});
api.MapGet("/companies", async (string? q, int? page, string? sort, bool? watched, Database db, CancellationToken ct) =>
{
    var now = DateTime.UtcNow;
    var since = now.AddHours(-24);
    var rows = new Filters(Company:q??"").Apply(db.Jobs.AsNoTracking(),now).Where(j=>j.CompanyId!=null);
    if (watched==true) rows=rows.Where(j=>j.Employer!.Watched);
    var groups = rows.GroupBy(j=>new { j.CompanyId,j.Employer!.Name,j.Employer.Logo,j.Employer.AlternateLogo,j.Employer.Watched }).Select(g=>new {
        id=g.Key.CompanyId, watched=g.Key.Watched, linkedin=g.Count(j=>j.Source=="linkedin"), name=g.Key.Name, total=g.Count(), fresh=g.Count(j=>j.Published > since && j.Published <= now),
        logo=g.Key.Logo, alternateLogo=g.Key.AlternateLogo, city=g.Min(j=>j.Location),
        jobinja=g.Count(j=>j.Source=="jobinja"), jobvision=g.Count(j=>j.Source=="jobvision"),
        quera=g.Count(j=>j.Source=="quera"), irantalent=g.Count(j=>j.Source=="irantalent"),
        karboom=g.Count(j=>j.Source=="karboom"), iranestekhdam=g.Count(j=>j.Source=="iranestekhdam")
    });
    var ordered = sort switch
    {
        "name" => groups.OrderBy(g=>g.name),
        "new" => groups.OrderByDescending(g=>g.fresh).ThenByDescending(g=>g.total).ThenBy(g=>g.name),
        _ => groups.OrderByDescending(g=>g.total).ThenBy(g=>g.name)
    };
    return new { total=await groups.CountAsync(ct), items=await ordered.Skip((Math.Clamp(page??1,1,100000)-1)*24).Take(24).ToListAsync(ct) };
});
api.MapGet("/overview", async (Database db, Scheduler scheduler, CancellationToken ct) =>
{
    var now = DateTime.UtcNow;
    var totals = await Insights.Overview(db,now,ct);
    var sites = await db.Sites.AsNoTracking().Where(s => crawlerNames.Contains(s.Name))
        .OrderBy(x => x.Name).ToListAsync(ct);
    var recent = await db.Runs.AsNoTracking().Where(r => crawlerNames.Contains(r.Source))
        .OrderByDescending(r => r.Id).Take(20).ToListAsync(ct);
    return new {
        storage = portable ? "SQLite" : "SQL Server",
        totals.Total,totals.Fresh,totals.Unseen,totals.Watching,totals.Saved,totals.Tracking,
        sites = sites.Select(s => new { s.Name,s.Enabled,s.Minutes,s.LastRun,s.NextRun,s.Pending,s.Error,
            running = scheduler.Running.ContainsKey(s.Name), latest = recent.FirstOrDefault(r => r.Source == s.Name) }),
        runs = recent,
        telegramReady = !string.IsNullOrWhiteSpace(cfg["Telegram:Token"]) && !string.IsNullOrWhiteSpace(cfg["Telegram:ChatId"]),
        searches = await db.Searches.AsNoTracking().OrderBy(s=>s.Name).ToListAsync(ct),
        alerts = await db.Alerts.AsNoTracking().Where(a=>a.InApp).OrderByDescending(a=>a.Id).Take(40).ToListAsync(ct),
        desktop = await db.Alerts.AsNoTracking().Where(a=>a.Desktop).OrderBy(a=>a.Id).Take(8).ToListAsync(ct)
    };
});
api.MapPut("/sites/{name}", async (string name, Setting setting, Database db, Scheduler scheduler, CancellationToken ct) => {
    if (!crawlerNames.Contains(name)) return Results.NotFound();
    var site = await db.Sites.FindAsync([name],ct);
    if (site == null || setting.Minutes is < 1 or > 10080) return Results.BadRequest();
    site.Enabled = setting.Enabled;
    site.Minutes = setting.Minutes;
    site.NextRun = setting.Enabled ? site.LastRun?.AddMinutes(setting.Minutes) ?? DateTime.UtcNow : null;
    await db.SaveChangesAsync(ct);
    scheduler.For(name).Writer.TryWrite(false);
    return Results.Ok(site);
});
api.MapPost("/sites/{name}/run", async (string name, Database db, Scheduler scheduler, CancellationToken ct) => {
    if (!crawlerNames.Contains(name) || !await db.Sites.AnyAsync(s=>s.Name == name, ct)) return Results.NotFound();
    if (!scheduler.Running.ContainsKey(name)) scheduler.For(name).Writer.TryWrite(true);
    return Results.Accepted();
});
api.MapPost("/searches", async (Saved saved, Database db, CancellationToken ct) => {
    if (string.IsNullOrWhiteSpace(saved.Name) || saved.Name.Length>90 || saved.Filters == null) return Results.BadRequest();
    var search = saved.Id == 0 ? new Search() : await db.Searches.FindAsync([saved.Id],ct);
    if (search == null) return Results.NotFound();
    if (saved.Id == 0) db.Add(search);
    search.Name = saved.Name.Trim();
    search.Criteria = JsonSerializer.Serialize(saved.Filters, JsonSerializerOptions.Web);
    search.InApp = saved.InApp; search.Desktop = saved.Desktop; search.Telegram = saved.Telegram;
    await db.SaveChangesAsync(ct);
    if (!saved.Desktop || !saved.Telegram)
        await db.Alerts.Where(a => a.SearchId == search.Id).ExecuteUpdateAsync(set => set
            .SetProperty(a=>a.Desktop,a=>a.Desktop && saved.Desktop)
            .SetProperty(a=>a.Telegram,a=>a.Telegram && saved.Telegram),ct);
    return Results.Ok(search);
});
api.MapDelete("/searches/{id:int}", async (int id, Database db,CancellationToken ct) => {
    await db.Alerts.Where(a=>a.SearchId==id).ExecuteDeleteAsync(ct);
    await db.Searches.Where(s=>s.Id==id).ExecuteDeleteAsync(ct);
    return Results.NoContent();
});
api.MapPost("/alerts/read", async (Database db, CancellationToken ct) => {
    await db.Alerts.Where(a=>a.InApp && !a.Seen).ExecuteUpdateAsync(s=>s.SetProperty(a=>a.Seen,true),ct);
    return Results.NoContent();
});
api.MapPost("/alerts/desktop", async (long[] ids,Database db,CancellationToken ct) => {
    await db.Alerts.Where(a=>ids.Contains(a.Id)).ExecuteUpdateAsync(s=>s.SetProperty(a=>a.Desktop,false),ct);
    return Results.NoContent();
});
app.MapFallbackToFile("index.html");
if (args.Contains("--open") && !docker && OperatingSystem.IsWindows())
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://127.0.0.1:{port}") { UseShellExecute = true });
        }
        catch { app.Logger.LogInformation("Open http://127.0.0.1:{Port} in a browser.", port); }
    });
}
await app.RunAsync();

record ReadState(bool Read);
record WatchState(bool Watched);
record Setting(bool Enabled, int Minutes);
record Saved(int Id, string Name, Filters Filters, bool InApp, bool Desktop, bool Telegram);
