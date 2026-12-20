// Optional local transport for Windows installations where SqlClient cannot start TLS.
// The private stdin/stdout pipe receives only parameterized commands produced by EF Core.
const readline = require('node:readline');
const sql = require('mssql');
const transactions = new Map();
const types = {
  String:sql.NVarChar(sql.MAX), Int64:sql.BigInt, Int32:sql.Int, Boolean:sql.Bit,
  DateTime2:sql.DateTime2(7), DateTime:sql.DateTime2(7), Date:sql.Date
};
let pool;
async function execute(m) {
  if (m.action === 'open') {
    pool = await new sql.ConnectionPool({
      server:'127.0.0.1',port:1433,user:m.user,password:m.password,database:'JobSweepr',
      options:{encrypt:true,trustServerCertificate:true,serverName:m.host,useUTC:true,appName:'JobSweepr'},
      pool:{min:0,max:8},requestTimeout:30000, connectionTimeout:12000
    }).connect();
    const result = await pool.request().query("SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) AS hostname, DB_NAME() AS dbname, encrypt_option AS encrypted FROM sys.dm_exec_connections WHERE session_id=@@SPID");
    const row = result.recordset[0];
    if (row.hostname.toLowerCase() !== m.server.toLowerCase() || row.dbname !== 'JobSweepr' || row.encrypted !== 'TRUE')
      throw Error('Unexpected SQL Server endpoint.');
    return {ok:true};
  }
  if (m.action === 'begin') {
    const tx = pool.transaction();
    await tx.begin(m.serial ? sql.ISOLATION_LEVEL.SERIALIZABLE : sql.ISOLATION_LEVEL.READ_COMMITTED);
    transactions.set(m.id, tx);
    return {ok:true};
  }
  const db = m.id ? transactions.get(m.id) : pool;
  if (!db) throw Error('Unknown transaction');
  if (m.action === 'commit' || m.action === 'rollback') {
    try { await db[m.action](); } finally { transactions.delete(m.id) }
    return {ok:true};
  }
  if (m.action !== 'query') throw Error('Unknown command');
  const req = db.request();
  req.arrayRowMode = true;
  for (const p of m.parameters){
    if (!Object.hasOwn(types,p.type)) throw Error('Unexpected parameter type');
    const v = p.type.startsWith('Date') && p.value != null ? new Date(p.value) : p.value;
    req.input(p.name,types[p.type],v);
  }
  const result = await req.query(m.text);
  return {
    affected:result.rowsAffected.reduce((a,b)=>a+b,0),
    sets:result.recordsets.map((rows,i)=>({
      types:result.columns[i].map(c=>c.type.name),
      names:result.columns[i].map(c=>c.name),rows
    }))
  };
}

(async()=>{
  const lines = readline.createInterface({input:process.stdin,crlfDelay:Infinity});
  for await(const line of lines) {
    let response;
    try { response = await execute(JSON.parse(line)); }
    catch(e) { response={error:String(e.number || e.code || 'SQL error')}; }
    process.stdout.write(JSON.stringify(response)+'\n');
  }
  if (pool) await pool.close();
})().catch(()=>process.exit(1));
