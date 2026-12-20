using Microsoft.EntityFrameworkCore;

namespace JobSweepr.Infrastructure;

public static class TableNames
{
    private static readonly (string Old, string Current)[] Pairs =
    [
        ("Jobs","Job"), ("Companies","Company"), ("Sites","Site"),
        ("Runs","Run"), ("Searches","Search"), ("Alerts","Alert")
    ];

    static async Task<HashSet<string>> Names(Database db)
    {
        string sql = db.Database.IsSqlite() ? "SELECT name AS Value FROM sqlite_master WHERE type='table'"
            : "SELECT name AS Value FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo')";
        return (await db.Database.SqlQueryRaw<string>(sql).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static async Task Upgrade(Database db)
    {
        var names = await Names(db);
        var pending = Pairs.Where(p=>names.Contains(p.Old)).ToList();
        if (pending.Count == 0) return;
        if (pending.Any(p=>names.Contains(p.Current)))
            throw new InvalidOperationException("Both legacy and current tables exist. No tables were renamed.");
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
        foreach (var (oldName, newName) in pending)
        {
            if (db.Database.IsSqlite())
            {
                // These identifiers come exclusively from the constant list above.
                var sql = $"ALTER TABLE [{oldName}] RENAME TO [{newName}]";
                await db.Database.ExecuteSqlRawAsync(sql);
            }
            else
            {
                string oldPath = $"dbo.{oldName}";
                await db.Database.ExecuteSqlAsync($"EXEC sys.sp_rename {oldPath}, {newName}, N'OBJECT'");
                string newPath = $"dbo.{newName}";
                string pk = $"dbo.PK_{oldName}", newPk = $"PK_{newName}";
                await db.Database.ExecuteSqlAsync($"IF OBJECT_ID({pk}, N'PK') IS NOT NULL EXEC sys.sp_rename {pk}, {newPk}, N'OBJECT'");
                var indexes = await db.Database.SqlQuery<string>($"SELECT name AS Value FROM sys.indexes WHERE object_id=OBJECT_ID({newPath}) AND is_primary_key=0 AND name IS NOT NULL").ToListAsync();
                foreach (string index in indexes.Where(i=>i.StartsWith($"IX_{oldName}_",StringComparison.Ordinal)))
                {
                    var oldIndex = newPath + "." + index;
                    var newIndex = "IX_" + newName + index[(oldName.Length+3)..];
                    await db.Database.ExecuteSqlAsync($"EXEC sys.sp_rename {oldIndex}, {newIndex}, N'INDEX'");
                }
            }
        }
        if (!db.Database.IsSqlite())
            await db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID(N'dbo.FK_Jobs_Companies_CompanyId',N'F') IS NOT NULL
                    EXEC sys.sp_rename N'dbo.FK_Jobs_Companies_CompanyId', N'FK_Job_Company_CompanyId', N'OBJECT'
                """);
        var after = await Names(db);
        if (pending.Any(p=>!after.Contains(p.Current) || after.Contains(p.Old)))
            throw new InvalidOperationException("Table rename verification failed.");
        if (tx != null) await tx.CommitAsync();
    }

    // The optional preview import is read-only. Accept both generations of the SQLite schema.
    public static async Task PrepareImport(Database source)
    {
        var names = await Names(source);
        foreach (var (oldName, currentName) in Pairs)
        {
            var table = names.Contains(currentName) ? currentName : oldName;
            if (!names.Contains(table)) continue;
            string extra = "";
            if (currentName == "Job")
            {
                string inspect = $"SELECT name AS Value FROM pragma_table_info('{table}')";
                var columns = await source.Database.SqlQueryRaw<string>(inspect).ToListAsync();
                foreach (string field in new[]{"CompanyId","ReadAt","YearsRequired","PayFrom","PayTo"})
                    if(!columns.Contains(field)) extra += $",NULL AS [{field}]";
                foreach (string field in new[]{"GroupKey","Industry","Seniority","TechIndex","Logo"})
                    if(!columns.Contains(field)) extra += $",'' AS [{field}]";
                if(!columns.Contains("DayOnly")) extra += ",0 AS DayOnly";
            }
            if(table == currentName && extra=="") continue;
            string sql = $"CREATE TEMP VIEW [{currentName}] AS SELECT *{extra} FROM main.[{table}]";
            await source.Database.ExecuteSqlRawAsync(sql);
        }
    }
}
