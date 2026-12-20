using JobSweepr.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSweepr.Infrastructure;

public static class JobUpgrade
{
    private static async Task CompanySchema(Database db)
    {
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS Company (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, NativeKey TEXT NOT NULL,
                    LatinKey TEXT NOT NULL, Logo TEXT NOT NULL, AlternateLogo TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS IX_Company_NativeKey ON Company (NativeKey);
                CREATE INDEX IF NOT EXISTS IX_Company_LatinKey ON Company (LatinKey);
                """);
            var columns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Job')").ToListAsync();
            if (!columns.Contains("CompanyId"))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD CompanyId INTEGER NULL REFERENCES Company(Id)");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_Job_CompanyId ON Job (CompanyId)");
            return;
        }
        await db.Database.ExecuteSqlRawAsync("""
            IF OBJECT_ID(N'dbo.Company',N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Company (
                    Id int NOT NULL IDENTITY CONSTRAINT PK_Company PRIMARY KEY,
                    Name nvarchar(max) NOT NULL, NativeKey nvarchar(400) NOT NULL,
                    LatinKey nvarchar(400) NOT NULL, Logo nvarchar(max) NOT NULL, AlternateLogo nvarchar(max) NOT NULL);
                CREATE INDEX IX_Company_NativeKey ON dbo.Company(NativeKey);
                CREATE INDEX IX_Company_LatinKey ON dbo.Company(LatinKey);
            END;
            IF COL_LENGTH('dbo.Job','CompanyId') IS NULL
                ALTER TABLE dbo.Job ADD CompanyId int NULL CONSTRAINT FK_Job_Company_CompanyId REFERENCES dbo.Company(Id);
            """);
        await db.Database.ExecuteSqlRawAsync("""
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Job') AND name='IX_Job_CompanyId')
                CREATE INDEX IX_Job_CompanyId ON dbo.Job(CompanyId);
            """);
    }

    private static async Task FeatureSchema(Database db)
    {
        if (db.Database.IsSqlite())
        {
            var job = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Job')").ToListAsync();
            var company = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Company')").ToListAsync();
            if (!company.Contains("Watched")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Company ADD Watched INTEGER NOT NULL DEFAULT 0");
            if (!job.Contains("ReadAt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD ReadAt TEXT NULL");
            if (!job.Contains("YearsRequired")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD YearsRequired INTEGER NULL");
            if (!job.Contains("PayFrom")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD PayFrom INTEGER NULL");
            if (!job.Contains("PayTo")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD PayTo INTEGER NULL");
            if (!job.Contains("Industry")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD Industry TEXT NOT NULL DEFAULT ''");
            if (!job.Contains("Seniority")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD Seniority TEXT NOT NULL DEFAULT ''");
            if (!job.Contains("GroupKey")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD GroupKey TEXT NOT NULL DEFAULT ''");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_Job_CompanyId_GroupKey ON Job (CompanyId,GroupKey)");
            return;
        }
        await db.Database.ExecuteSqlRawAsync("""
            IF COL_LENGTH('dbo.Company','Watched') IS NULL ALTER TABLE dbo.Company ADD Watched bit NOT NULL DEFAULT 0;
            IF COL_LENGTH('dbo.Job','ReadAt') IS NULL ALTER TABLE dbo.Job ADD ReadAt datetime2 NULL;
            IF COL_LENGTH('dbo.Job','YearsRequired') IS NULL ALTER TABLE dbo.Job ADD YearsRequired int NULL;
            IF COL_LENGTH('dbo.Job','PayFrom') IS NULL ALTER TABLE dbo.Job ADD PayFrom int NULL;
            IF COL_LENGTH('dbo.Job','PayTo') IS NULL ALTER TABLE dbo.Job ADD PayTo int NULL;
            IF COL_LENGTH('dbo.Job','Industry') IS NULL ALTER TABLE dbo.Job ADD Industry nvarchar(32) NOT NULL DEFAULT N'';
            IF COL_LENGTH('dbo.Job','Seniority') IS NULL ALTER TABLE dbo.Job ADD Seniority nvarchar(16) NOT NULL DEFAULT N'';
            IF COL_LENGTH('dbo.Job','GroupKey') IS NULL ALTER TABLE dbo.Job ADD GroupKey nvarchar(64) NOT NULL DEFAULT N'';
            """);
        await db.Database.ExecuteSqlRawAsync("""
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Job') AND name='IX_Job_CompanyId_GroupKey')
                CREATE INDEX IX_Job_CompanyId_GroupKey ON dbo.Job(CompanyId,GroupKey);
            """);
    }

    public static async Task Upgrade(Database db)
    {
        await TableNames.Upgrade(db);
        await CompanySchema(db);
        await FeatureSchema(db);
        if (db.Database.IsSqlite())
        {
            var existing = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Job')").ToListAsync();
            if (!existing.Contains("TechIndex")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD TechIndex TEXT NOT NULL DEFAULT ''");
            if (!existing.Contains("DayOnly")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD DayOnly INTEGER NOT NULL DEFAULT 0");
            if (!existing.Contains("Logo")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Job ADD Logo TEXT NOT NULL DEFAULT ''");
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Job') AND name='ExternalId' AND collation_name <> 'Latin1_General_100_BIN2')
                BEGIN
                  DROP INDEX IX_Job_Source_ExternalId ON dbo.Job;
                  ALTER TABLE dbo.Job ALTER COLUMN ExternalId nvarchar(180) COLLATE Latin1_General_100_BIN2 NOT NULL;
                  CREATE UNIQUE INDEX IX_Job_Source_ExternalId ON dbo.Job(Source, ExternalId);
                END;
                IF COL_LENGTH('dbo.Job','TechIndex') IS NULL ALTER TABLE dbo.Job ADD TechIndex nvarchar(max) NOT NULL DEFAULT N'';
                IF COL_LENGTH('dbo.Job','DayOnly') IS NULL ALTER TABLE dbo.Job ADD DayOnly bit NOT NULL DEFAULT 0;
                IF COL_LENGTH('dbo.Job','Logo') IS NULL ALTER TABLE dbo.Job ADD Logo nvarchar(max) NOT NULL DEFAULT N'';
                """);
        }
        await CompanyDirectory.Backfill(db);
        while (true)
        {
            var rows=await db.Jobs.Where(j=>j.TechIndex=="" || j.GroupKey=="").OrderBy(j=>j.Id).Take(180).ToListAsync();
            if(rows.Count==0)break;
            foreach(var row in rows)
            {
                if (row.TechIndex=="") row.IndexTechnology();
                row.Location = row.Location.Replace("\n", " ").Replace(" ،", "،");
                JobSignals.Update(row);
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
    }
}
