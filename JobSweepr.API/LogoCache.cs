using System.Collections.Concurrent;
using JobSweepr.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace JobSweepr.API;

public sealed record CompanyLogo(byte[] Bytes, string ContentType);

// Resolve logos by company ID only. No browser-provided URL is fetched.
public sealed class LogoCache(IServiceScopeFactory factory) : IDisposable
{
    readonly MemoryCache entries = new(new MemoryCacheOptions { SizeLimit=24*1024*1024 });
    readonly SemaphoreSlim slots = new(4);
    readonly ConcurrentDictionary<int, Lazy<Task<CompanyLogo?>>> requests = new();

    public async Task<CompanyLogo?> Get(int id)
    {
        if (entries.TryGetValue(id,out CompanyLogo? result)) return result;
        var item = requests.GetOrAdd(id, key => new Lazy<Task<CompanyLogo?>>(()=>Load(key)));
        try { return await item.Value; }
        finally { requests.TryRemove(new KeyValuePair<int,Lazy<Task<CompanyLogo?>>>(id,item)); }
    }

    async Task<CompanyLogo?> Load(int id)
    {
        await slots.WaitAsync();
        try
        {
            using var scope = factory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Database>();
            var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id);
            if (company == null) return null;
            var web = scope.ServiceProvider.GetRequiredService<PublicWeb>();
            foreach (var url in new[]{company.Logo, company.AlternateLogo}.Distinct())
            {
                if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || !PublicWeb.Allowed(uri,"logo")) continue;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                    var bytes = await web.Fetch(uri, "logo", timeout.Token);
                    if (bytes.Length is 0 or > 1048576) continue;
                    var mime = bytes switch
                    {
                        [0xff,0xd8,0xff,..] => "image/jpeg",
                        [137,80,78,71,13,10,26,10,..] => "image/png",
                        [71,73,70,56,55 or 57,97,..] => "image/gif",
                        [82,73,70,70,_,_,_,_,87,69,66,80,..] => "image/webp",
                        _ => null
                    };
                    if (mime == null) continue;
                    var result = new CompanyLogo(bytes,mime);
                    entries.Set(id,result,new MemoryCacheEntryOptions().SetSize(bytes.Length).SetAbsoluteExpiration(TimeSpan.FromHours(6)));
                    return result;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { }
            }
            entries.Set<CompanyLogo?>(id,null,new MemoryCacheEntryOptions().SetSize(128).SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
            return null;
        }
        finally { slots.Release(); }
    }
    public void Dispose() { entries.Dispose(); slots.Dispose(); }
}
