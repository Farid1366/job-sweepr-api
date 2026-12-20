using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace JobSweepr.Infrastructure;

// Optional transport for local SQL Server when Windows' native TLS stack is unavailable.
// EF still generates the SQL and parameters. No listening socket or database credentials in argv.
public sealed class LocalSql : IDisposable
{
    readonly Process child;
    readonly SemaphoreSlim gate = new(1);
    public LocalSql(string connectionString)
    {
        var sql = new SqlConnectionStringBuilder(connectionString);
        var parts = sql.DataSource.Split('\\', 2);
        var host = Environment.MachineName;
        var local = parts[0] is "." or "(local)" or "127.0.0.1" ||
            parts[0].Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            parts[0].Equals(host, StringComparison.OrdinalIgnoreCase);
        var server = parts.Length == 1 ? host : host + "\\" + parts[1];
        if (sql.IntegratedSecurity || !local || sql.InitialCatalog != "JobSweepr")
            throw new InvalidOperationException("The local driver requires the dedicated local JobSweepr database and SQL sign-in.");
        var script = Path.GetFullPath("SqlDriver/sql.cjs");
        child = Process.Start(new ProcessStartInfo("node")
        {
            WorkingDirectory = Path.GetDirectoryName(script)!, ArgumentList = { script },
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true
        })!;
        try { Send(new {action="open",host,server,user=sql.UserID,password=sql.Password}); }
        catch { Dispose(); throw; }
    }

    // A request waiting on a transaction's locks must never get ahead of its commit on this pipe.
    internal void EnterTransaction() => gate.Wait();
    internal void LeaveTransaction() => gate.Release();
    internal JsonElement Send(object message, bool inTransaction = false) =>
        SendAsync(message,default,inTransaction).GetAwaiter().GetResult();
    internal async Task<JsonElement> SendAsync(object message, CancellationToken token, bool inTransaction = false)
    {
        if (!inTransaction) await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message)).ConfigureAwait(false);
            // Always consume this reply before letting another command through, even after a cancelled HTTP request.
            string? line = await child.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            var response = JsonSerializer.Deserialize<JsonElement>(line ?? throw new IOException("SQL driver disconnected."));
            if (response.TryGetProperty("error", out var error)) throw new DataException("Local SQL command failed: " + error.GetString());
            return response;
        }
        finally { if (!inTransaction) gate.Release(); }
    }
    public void Dispose()
    {
        child.StandardInput.Close();
        if (!child.WaitForExit(2000)) child.Kill();
        child.Dispose();
        gate.Dispose();
    }
}

public sealed class LocalConnection(LocalSql sql) : DbConnection
{
    [AllowNull] public override string ConnectionString { get; set; } = "Server=127.0.0.1,1433;Database=JobSweepr;Encrypt=True";
    public override string Database => "JobSweepr";
    public override string DataSource => "127.0.0.1,1433";
    public override string ServerVersion => "16.0";
    private ConnectionState state = ConnectionState.Closed;
    public override ConnectionState State => state;
    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
    public override void Close() => state = ConnectionState.Closed;
    public override void Open() => state = ConnectionState.Open;
    protected override DbCommand CreateDbCommand() => new LocalCommand(this,sql);
    protected override DbTransaction BeginDbTransaction(IsolationLevel level) => new LocalTransaction(this,sql,level);
}

sealed class LocalTransaction : DbTransaction
{
    readonly LocalSql sql;
    readonly LocalConnection connection;
    public readonly string Id = Guid.NewGuid().ToString("N");
    bool finished;
    public override IsolationLevel IsolationLevel {get;}
    protected override DbConnection DbConnection => connection;
    public LocalTransaction(LocalConnection conn, LocalSql driver, IsolationLevel level)
    {
        sql = driver; connection = conn; IsolationLevel = level;
        sql.EnterTransaction();
        try { sql.Send(new { action="begin",id=Id,serial=level==IsolationLevel.Serializable }, true); }
        catch { sql.LeaveTransaction(); throw; }
    }
    void Finish(string action)
    {
        if (finished) return;
        finished = true;
        try { sql.Send(new {action,id=Id}, true); }
        finally { sql.LeaveTransaction(); }
    }
    public override void Commit() => Finish("commit");
    public override void Rollback() => Finish("rollback");
    protected override void Dispose(bool disposing)
    {
        if (disposing && !finished) Rollback();
        base.Dispose(disposing);
    }
}

sealed class LocalCommand(LocalConnection connection,LocalSql sql) : DbCommand
{
    private readonly SqlCommand parameters = new();
    protected override DbParameterCollection DbParameterCollection => parameters.Parameters;
    protected override DbParameter CreateDbParameter() => new SqlParameter();
    protected override DbTransaction? DbTransaction {get; set;}
    protected override DbConnection? DbConnection {get; set;} = connection;
    [AllowNull] public override string CommandText {get; set;} = "";
    public override int CommandTimeout {get; set;} = 30;
    public override CommandType CommandType {get; set;} = CommandType.Text;
    public override bool DesignTimeVisible {get; set;}
    public override UpdateRowSource UpdatedRowSource {get; set;}
    public override void Prepare() {}
    public override void Cancel() {}
    protected override void Dispose(bool disposing) { if (disposing) parameters.Dispose(); base.Dispose(disposing); }

    Task<JsonElement> Run(CancellationToken ct) => sql.SendAsync(new {
        action="query",id=(DbTransaction as LocalTransaction)?.Id, text=CommandText,
        parameters=parameters.Parameters.Cast<SqlParameter>().Select(p => new {
            name=p.ParameterName.TrimStart('@'),type=p.DbType.ToString(),value=p.Value is DBNull ? null : p.Value
        }).ToArray()
    },ct,DbTransaction is LocalTransaction);

    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(default).GetAwaiter().GetResult();
    public override async Task<int> ExecuteNonQueryAsync(CancellationToken ct)
        => (await Run(ct).ConfigureAwait(false)).GetProperty("affected").GetInt32();
    public override object? ExecuteScalar()
    {
        using var reader = ExecuteReader();
        return reader.Read() ? reader.GetValue(0) : null;
    }
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        => ExecuteDbDataReaderAsync(behavior,default).GetAwaiter().GetResult();
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken ct)
    {
        var reply=await Run(ct).ConfigureAwait(false);
        var tables = new List<DataTable>();
        foreach (var set in reply.GetProperty("sets").EnumerateArray())
        {
            var table = new DataTable();
            var names = set.GetProperty("names");
            int idx = 0;
            foreach (var kind in set.GetProperty("types").EnumerateArray())
            {
                var name=names[idx].GetString();
                table.Columns.Add(string.IsNullOrEmpty(name) || table.Columns.Contains(name) ? "field"+idx : name, kind.GetString()?.ToLowerInvariant() switch {
                    "int" or "smallint" or "tinyint" => typeof(int), "bigint" => typeof(long), "bit" => typeof(bool),
                    "datetime2" or "datetime" or "date" => typeof(DateTime), _ => typeof(string)
                });
                idx++;
            }
            foreach (var row in set.GetProperty("rows").EnumerateArray())
            {
                var cells=new object[table.Columns.Count];
                for (int i=0;i<cells.Length;i++)
                {
                    var v=row[i];
                    var t=table.Columns[i].DataType;
                    cells[i] = v.ValueKind==JsonValueKind.Null ? DBNull.Value :
                        t==typeof(bool) ? v.GetBoolean() : t==typeof(int) ? v.GetInt32() :
                        t==typeof(long) ? long.Parse(v.ToString(),System.Globalization.CultureInfo.InvariantCulture) :
                        t==typeof(DateTime) ? v.GetDateTime() : v.ToString();
                }
                table.Rows.Add(cells);
            }
            tables.Add(table);
        }
        if (tables.Count==0) tables.Add(new DataTable());
        return new DataTableReader(tables.ToArray());
    }
}
