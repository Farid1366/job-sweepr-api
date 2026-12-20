using JobSweepr.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.API;

public sealed class TelegramWorker(IConfiguration cfg, IServiceScopeFactory scopes,
    IHttpClientFactory clients, ILogger<TelegramWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        string? token = cfg["Telegram:Token"], chat = cfg["Telegram:ChatId"];
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chat)) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Database>();
                var item = await db.Alerts.Where(a => a.Telegram && (a.Retry == null || a.Retry < DateTime.UtcNow))
                    .OrderBy(a => a.Id).FirstOrDefaultAsync(ct);
                if (item == null) { await Task.Delay(10000, ct); continue; }
                item.Retry = DateTime.UtcNow.AddMinutes(5);
                await db.SaveChangesAsync(ct);
                using var client = clients.CreateClient("telegram");
                using var r = await client.PostAsJsonAsync($"https://api.telegram.org/bot{token}/sendMessage",
                    new { chat_id = chat, text = $"{item.Label}\n{item.Title}\n{item.Url}" }, ct);
                if (r.IsSuccessStatusCode) item.Telegram = false;
                else log.LogWarning("Telegram delivery failed with {Code}", (int)r.StatusCode);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { log.LogWarning("Telegram delivery unavailable. Will retry."); }
            await Task.Delay(2000, ct);
        }
    }
}
