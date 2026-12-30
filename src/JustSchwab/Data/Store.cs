using System.Globalization;
using System.Runtime.InteropServices;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JustSchwab.Data;

/// <summary>
/// 一条操作记录。
/// </summary>
internal record AuditEntry(long Id, DateTimeOffset InsertTime, string Action, string Detail);

/// <summary>
/// 账本的数据库访问层。所有读写 SQLite 的代码都在这里。
/// </summary>
internal class Store : IDisposable
{
    private readonly SqliteConnection _db;

    public string DataSource { get; }

    /// <summary>
    /// 库里统一的时间写法：UTC，末尾的 Z 表示 UTC。
    /// </summary>
    public static string FormatUtcTime(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>为当前平台注册 SQLite 原生库。</summary>
    static Store()
    {
        NativeLibrary.SetDllImportResolver(
            typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
            (name, assembly, _) => name != "sqlite3"
                ? IntPtr.Zero
                : OperatingSystem.IsWindows()
                    ? NativeLibrary.Load("e_sqlite3", assembly, null)
                    : NativeLibrary.Load("libsqlite3.so.0")
        );
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
    }

    /// <summary>首个带版本号的账本格式，旧库没有版本号。</summary>
    internal const int SchemaVersion = 1;

    /// <summary>只初始化空库，不修改不兼容的旧账本。</summary>
    public Store(string file)
    {
        _db = Open(file);
        DataSource = file == ":memory:" ? file : _db.DataSource;
        try
        {
            using var transaction = _db.BeginTransaction();
            using var command = _db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT count(*) FROM sqlite_schema";
            if ((long)command.ExecuteScalar()! == 0 && GetSchemaVersion(command) == 0)
            {
                Execute(ReadSchema(), transaction);
            }

            CheckFormat(command);
            transaction.Commit();
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    /// <summary>读取 SQLite 文件头中的应用自定义版本号。</summary>
    private static long GetSchemaVersion(SqliteCommand command)
    {
        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>打开和恢复使用相同的格式要求，拒绝其他应用恰好同版本的数据库。</summary>
    private static void CheckFormat(SqliteCommand command)
    {
        if (GetSchemaVersion(command) == SchemaVersion)
        {
            command.CommandText = """
                SELECT count(*) FROM pragma_table_info('trades')
                WHERE name IN ('id','day','action','symbol','qty','price','cents','note','source','fee','insert_time','update_time')
                """;
            if ((long)command.ExecuteScalar()! == 12)
            {
                return;
            }
        }

        throw new InvalidDataException("账本格式不兼容。请使用匹配版本的程序，或从完整的交易 CSV 重新导入。");
    }

    /// <summary>读取内嵌的建表和触发器脚本。</summary>
    private static string ReadSchema()
    {
        using var stream = typeof(Store).Assembly.GetManifestResourceStream("Schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 读取最近的操作记录，新的在前。
    /// </summary>
    public List<AuditEntry> GetAuditEntries(int limit = 500)
    {
        using var db = new LedgerContext(_db);
        return db.Audit.OrderByDescending(a => a.InsertTime)
            .ThenByDescending(a => a.Id)
            .Take(limit).ToList();
    }

    /// <summary>
    /// 先写临时文件再改名，导出中途失败不会损坏同名的旧备份。
    /// </summary>
    public void Export(string path)
    {
        var target = Path.GetFullPath(path);
        if (DataSource != ":memory:" && target == Path.GetFullPath(DataSource))
        {
            throw new Exception("不能导出到正在使用的账本文件");
        }

        var temp = target + ".tmp";
        File.Delete(temp);
        try
        {
            using (var copy = Open(temp))
            {
                _db.BackupDatabase(copy);
            }

            File.Move(temp, target, true);
            Record("导出备份", target);
            Log.WriteInformation("导出备份：" + target);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// 返回备份里的交易笔数；不是本程序的账本就抛出异常。只读打开，不改动源文件。
    /// </summary>
    public static int Inspect(string path)
    {
        try
        {
            using var db = Open(path, SqliteOpenMode.ReadOnly);
            using var command = db.CreateCommand();
            CheckFormat(command);
            using var ledger = new LedgerContext(db);
            return ledger.Trades.Count();
        }
        catch (SqliteException e)
        {
            throw new Exception("无法读取备份文件", e);
        }
    }

    /// <summary>
    /// (代码, 估值日) -&gt; 历史收盘价。
    /// </summary>
    public Dictionary<(string, DateOnly), decimal> GetClosingPrices()
    {
        using var db = new LedgerContext(_db);
        return db.Closes.ToDictionary(c => (c.Symbol, c.Day), c => c.Price);
    }

    /// <summary>
    /// 写入历史价格；价格为 null 表示删除。
    /// </summary>
    public void SaveCloses(IEnumerable<(string Symbol, DateOnly Day, decimal? Price)> closes, string source)
    {
        using var transaction = _db.BeginTransaction();
        using var db = new LedgerContext(_db, transaction);
        // 日志只记代码和日期，不记价格；提交成功后才写。
        var changes = new List<string>();
        foreach (var (symbol, day, price) in closes)
        {
            var date = day.ToString("yyyy-MM-dd");
            if (price is not { } value)
            {
                db.Closes.Where(c => c.Symbol == symbol && c.Day == day).ExecuteDelete();
            }
            else if (value < 0)
            {
                throw new Exception("价格不能为负");
            }
            else
            {
                // 手记价格的审计依赖 INSERT 触发器。
                var now = FormatUtcTime(DateTimeOffset.UtcNow);
                db.Database.ExecuteSql($"""
                    INSERT OR REPLACE INTO closes(symbol,day,price,source,insert_time,update_time)
                    VALUES({symbol},{day},{value},{source},
                        coalesce((SELECT insert_time FROM closes WHERE symbol={symbol} AND day={day}),{now}),{now})
                    """);
            }

            changes.Add($"历史价格已{(price == null ? "删除" : "保存")}：{symbol} {date}（{source}）");
        }

        transaction.Commit();
        foreach (var change in changes)
        {
            Log.WriteInformation(change);
        }
    }

    /// <summary>
    /// 清空交易，保留分类和报价。返回清空前自动备份的路径。
    /// </summary>
    public string Clear(List<Trade> current)
    {
        var backup = CreateAutoBackup("清空前");
        using var transaction = _db.BeginTransaction();
        CheckCurrent(current, transaction);
        Record("清空交易", $"{current.Count} 笔，备份 {backup}", transaction);
        using var db = new LedgerContext(_db, transaction);
        db.Trades.ExecuteDelete();
        transaction.Commit();
        Log.WriteInformation($"清空交易：{current.Count} 笔，备份 {backup}");
        return backup;
    }

    /// <summary>
    /// 同一次导入的交易共用一个 insert_time。手动记录不算导入。
    /// </summary>
    public static List<Trade> GetLastImportBatch(List<Trade> rows)
    {
        var imported = rows.FindAll(t => t.Source != "手记" && t.InsertTime != default);
        if (imported.Count == 0)
        {
            return [];
        }

        var latest = imported.Max(t => t.InsertTime);
        return [.. imported.Where(t => t.InsertTime == latest)];
    }

    /// <summary>
    /// 删除最近一次导入的交易。返回撤销前自动备份的路径。
    /// </summary>
    public string UndoImport(List<Trade> current)
    {
        var batch = GetLastImportBatch(current);
        if (batch.Count == 0)
        {
            throw new Exception("没有可撤销的导入");
        }

        try
        {
            _ = new Book([.. current.Except(batch)]);
        }
        catch (FormatException e)
        {
            throw new Exception("无法撤销：之后的交易依赖这批导入，请先处理这些交易。\n" + e.Message, e);
        }

        var backup = CreateAutoBackup("撤销导入前");
        using var transaction = _db.BeginTransaction();
        CheckCurrent(current, transaction);
        Record("撤销导入", $"{batch.Count} 笔，备份 {backup}", transaction);
        using var db = new LedgerContext(_db, transaction);
        var ids = batch.ConvertAll(t => t.Id);
        db.Trades.Where(t => EF.Parameter(ids).Contains(t.Id)).ExecuteDelete();

        transaction.Commit();
        Log.WriteInformation($"撤销导入：{batch.Count} 笔，备份 {backup}");
        return backup;
    }

    /// <summary>
    /// 用备份替换交易、报价和分类。审计记录只合并、不覆盖。
    /// </summary>
    public string Restore(string path, List<Trade> current)
    {
        Inspect(path);
        var temp = Path.GetTempFileName();
        try
        {
            File.Copy(path, temp, true);
            var backup = CreateAutoBackup("恢复前");
            Execute("ATTACH DATABASE $p0 AS src", null, temp);
            try
            {
                using var transaction = _db.BeginTransaction();
                CheckCurrent(current, transaction);
                Record("从备份恢复", $"{Path.GetFullPath(path)}，原账本备份 {backup}", transaction);
                Execute("""
                         INSERT INTO audit(insert_time,action,detail)
                         SELECT insert_time,action,detail FROM src.audit s WHERE NOT EXISTS(
                             SELECT 1 FROM main.audit m WHERE m.insert_time=s.insert_time AND m.action=s.action AND m.detail=s.detail);
                         DELETE FROM main.trades;
                         DELETE FROM main.quotes;
                         DELETE FROM main.categories;
                         INSERT INTO main.trades(id,day,action,symbol,qty,price,cents,note,source,insert_time,update_time,fee)
                             SELECT id,day,action,symbol,qty,price,cents,note,source,insert_time,update_time,fee FROM src.trades;
                         INSERT INTO main.quotes(symbol,price,quote_time,insert_time,update_time)
                             SELECT symbol,price,quote_time,insert_time,update_time FROM src.quotes;
                         INSERT INTO main.categories(symbol,kind,insert_time,update_time)
                             SELECT symbol,kind,insert_time,update_time FROM src.categories;
                         DELETE FROM main.closes;
                         INSERT INTO main.closes(symbol,day,price,source,insert_time,update_time)
                             SELECT symbol,day,price,source,insert_time,update_time FROM src.closes;
                         """, transaction);
                _ = new Book(Load(transaction));
                transaction.Commit();
                Log.WriteInformation($"从备份恢复：{Path.GetFullPath(path)}，原账本备份 {backup}");
            }
            finally
            {
                Execute("DETACH DATABASE src", null);
            }

            return backup;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// 危险操作前的自动备份，放在账本旁的 backups/ 目录。
    /// </summary>
    private string CreateAutoBackup(string reason)
    {
        if (DataSource == ":memory:")
        {
            return "（内存账本，未备份）";
        }

        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(DataSource))!, "backups");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{reason}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.sqlite");
        Export(path);
        return path;
    }

    /// <summary>以指定访问模式打开独立的数据库连接。</summary>
    private static SqliteConnection Open(string file, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = mode, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    /// <summary>
    /// 执行一条 SQL，args 依次绑定到 $p0、$p1……（参数化，不拼接字符串）。
    /// </summary>
    private void Execute(string sql, SqliteTransaction? transaction, params object[] args)
    {
        using var c = _db.CreateCommand();
        c.Transaction = transaction;
        c.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
        {
            c.Parameters.AddWithValue("$p" + i, args[i]);
        }

        c.ExecuteNonQuery();
    }

    /// <summary>
    /// 手动写一条操作记录（增删改数据本身由触发器记录）。
    /// 诊断日志由调用方在提交成功后写。
    /// </summary>
    /// <param name="action">操作名。</param>
    /// <param name="detail">操作详情。</param>
    /// <param name="transaction">所在事务，可为空。</param>
    private void Record(string action, string detail, SqliteTransaction? transaction = null)
    {
        using var db = new LedgerContext(_db, transaction);
        db.Audit.Add(new AuditEntry(0, DateTimeOffset.UtcNow, action, detail));
        db.SaveChanges();
    }

    /// <summary>
    /// 防止多开窗口互相覆盖：界面上的数据和库里的不一致就拒绝写入。
    /// </summary>
    private void CheckCurrent(List<Trade> current, SqliteTransaction transaction)
    {
        if (!Load(transaction).SequenceEqual(current))
        {
            throw new Exception("其他窗口已更新账本，请重新打开");
        }
    }

    /// <summary>
    /// 用用户手动指定的类别覆盖自动识别结果；期权和国债不受影响。
    /// </summary>
    public void ApplyCategories(Book book)
    {
        using var db = new LedgerContext(_db);
        foreach (var category in db.Categories)
        {
            if (book.Assets.TryGetValue(category.Symbol, out var p) && p.Kind is "股票" or "基金" or "未分类")
            {
                p.Kind = category.Kind;
            }
        }
    }

    /// <summary>
    /// 保存类别；选“自动识别”表示删除手动设置。
    /// </summary>
    public void SetCategory(string symbol, string kind)
    {
        using var db = new LedgerContext(_db);
        if (kind == "自动识别")
        {
            db.Categories.Where(c => c.Symbol == symbol).ExecuteDelete();
        }
        else
        {
            // 与报价一样，INSERT 触发器只记录实际变化。
            var now = FormatUtcTime(DateTimeOffset.UtcNow);
            db.Database.ExecuteSql($"""
                INSERT OR REPLACE INTO categories(symbol,kind,insert_time,update_time)
                VALUES({symbol},{kind},coalesce((SELECT insert_time FROM categories WHERE symbol={symbol}),{now}),{now})
                """);
        }

        Log.WriteInformation($"类别已设置：{symbol} {kind}");
    }

    /// <summary>
    /// 按日期和录入顺序读出全部交易。
    /// </summary>
    public List<Trade> Load(SqliteTransaction? transaction = null)
    {
        using var db = new LedgerContext(_db, transaction);
        return db.Trades.OrderBy(t => t.TradeDate).ThenBy(t => t.Id).ToList();
    }

    /// <summary>
    /// 代码 → 报价。
    /// </summary>
    public Dictionary<string, decimal> GetLatestPrices()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.Price);
    }

    /// <summary>
    /// 代码 → 报价时间（UTC）。
    /// </summary>
    public Dictionary<string, string> GetQuoteTimes()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.QuoteTime);
    }

    /// <summary>
    /// 日常写入的统一入口：删除一笔（remove 为交易 id，0 表示不删）、新增交易、更新报价、补填手续费。
    /// 全部在一个事务里，提交前用 new Book 校验，任何一步出错整体回滚。
    /// </summary>
    public void Save(List<Trade> current, List<Trade> additions, long remove = 0,
        Dictionary<string, decimal>? prices = null,
        Dictionary<string, string>? timestamps = null, List<Trade>? fees = null)
    {
        using var transaction = _db.BeginTransaction();
        CheckCurrent(current, transaction);

        using var db = new LedgerContext(_db, transaction);
        if (remove != 0)
        {
            db.Trades.Where(t => t.Id == remove).ExecuteDelete();
        }

        var added = DateTimeOffset.UtcNow;
        var now = FormatUtcTime(added);
        foreach (var trade in fees ?? [])
        {
            var fee = trade.FeeInCents!.Value;
            db.Trades.Where(t => t.Id == trade.Id && t.FeeInCents == null)
                .ExecuteUpdate(update => update
                    .SetProperty(t => t.FeeInCents, fee)
                    .SetProperty(t => t.UpdateTime, added));
        }

        // 同批交易共用时间。复制后再入库，避免生成的主键改动界面上的原记录。
        foreach (var trade in additions)
        {
            db.Trades.Add(trade with { Id = 0, InsertTime = added, UpdateTime = added });
        }

        db.SaveChanges();

        if (prices != null)
        {
            foreach (var (s, v) in prices)
            {
                if (v < 0)
                {
                    throw new Exception("报价不能为负");
                }

                var quoteTime = timestamps?[s] ?? now;
                db.Database.ExecuteSql($"""
                    INSERT OR REPLACE INTO quotes(symbol,price,quote_time,insert_time,update_time)
                    VALUES({s},{v},{quoteTime},coalesce((SELECT insert_time FROM quotes WHERE symbol={s}),{now}),{now})
                    """);
            }
        }

        _ = new Book(Load(transaction));
        transaction.Commit();
        Log.WriteInformation(
            $"账本已保存：新增 {additions.Count}，删除 {(remove != 0 ? 1 : 0)}，补填手续费 {fees?.Count ?? 0}，报价 {prices?.Count ?? 0}");
    }

    /// <summary>释放账本连接。</summary>
    public void Dispose()
    {
        _db.Dispose();
    }
}
