using System.Text;
using JobSweepr.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.API;

internal static class SqlStartup
{
    public static string Connection(IConfiguration config)
    {
        var original = config["Database:ConnectionString"] ?? throw new InvalidOperationException("Missing database configuration.");
        var user = config["Database:Login"];
        if (string.IsNullOrWhiteSpace(user)) return original;
        if (Console.IsInputRedirected) throw new InvalidOperationException("Use an interactive terminal for SQL sign-in.");
        var builder = new SqlConnectionStringBuilder(original)
        {
            UserID = user, IntegratedSecurity = false, PersistSecurityInfo = false, Encrypt = true
        };
        Console.Write($"SQL Server password for {user} on {builder.DataSource} (input hidden): ");
        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Escape) throw new OperationCanceledException("SQL sign-in cancelled.");
            if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; }
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        }
        Console.WriteLine();
        if (value.Length == 0) throw new InvalidOperationException("A SQL password is required.");
        builder.Password = value.ToString();
        value.Clear();
        return builder.ConnectionString;
    }

    // Called only from the explicit one-time import command. Never merge or overwrite data.
    public static async Task Import(Database target, string sqlite)
    {
        var file = new SqliteConnectionStringBuilder(sqlite) { Mode = SqliteOpenMode.ReadOnly };
        await using var source = new Database(new DbContextOptionsBuilder<Database>().UseSqlite(file.ConnectionString).Options);
        await using var snapshot = await source.Database.BeginTransactionAsync();
        await using var tx = await target.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (await target.Jobs.AnyAsync() || await target.Searches.AnyAsync() || await target.Runs.AnyAsync() ||
            await target.Sites.AnyAsync() || await target.Alerts.AnyAsync())
            throw new InvalidOperationException("Import cancelled. The target database must be empty.");

        await TableNames.PrepareImport(source);
        async Task Copy<T>(string table, string? enableIdentity = null, string? disableIdentity = null) where T : class
        {
            var from = source.Set<T>().AsNoTracking();
            var count = await from.CountAsync();
            if (enableIdentity != null) await target.Database.ExecuteSqlRawAsync(enableIdentity);
            int copied = 0;
            await foreach (var row in from.AsAsyncEnumerable())
            {
                // Profiles are rebuilt from the imported source names and logos.
                if (row is Domain.Job job) job.CompanyId = null;
                target.Add(row);
                if (++copied % 100 != 0) continue;
                await target.SaveChangesAsync();
                target.ChangeTracker.Clear();
            }
            await target.SaveChangesAsync();
            target.ChangeTracker.Clear();
            if (disableIdentity != null) await target.Database.ExecuteSqlRawAsync(disableIdentity);
            if (copied != count || await target.Set<T>().CountAsync() != count)
                throw new InvalidDataException("Row verification failed for " + table);
            Console.WriteLine($"{table} verified: {count}");
        }
        await Copy<Domain.Site>("Site");
        await Copy<Domain.Job>("Job", "SET IDENTITY_INSERT [dbo].[Job] ON", "SET IDENTITY_INSERT [dbo].[Job] OFF");
        await Copy<Domain.Run>("Run", "SET IDENTITY_INSERT [dbo].[Run] ON", "SET IDENTITY_INSERT [dbo].[Run] OFF");
        await Copy<Domain.Search>("Search", "SET IDENTITY_INSERT [dbo].[Search] ON", "SET IDENTITY_INSERT [dbo].[Search] OFF");
        await Copy<Domain.Alert>("Alert", "SET IDENTITY_INSERT [dbo].[Alert] ON", "SET IDENTITY_INSERT [dbo].[Alert] OFF");
        await JobUpgrade.Upgrade(target);
        await tx.CommitAsync();
        Console.WriteLine("Import committed.");
    }
}
