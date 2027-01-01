using System.Globalization;
using System.Runtime.InteropServices;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Data;

/// <summary>账本的数据库访问层。所有读写 SQLite 的代码都在这里。</summary>
internal class Store : IDisposable
{
    /// <summary>当前账本格式版本，与 Schema.sql 中的 user_version 保持一致。</summary>
    internal const int SchemaVersion = 3;

    private readonly ILogger<Store> _logger;
    private readonly SqliteConnection _db;

    public string DataSource { get; }

    /// <summary>库里统一的时间写法：UTC，末尾的 Z 表示 UTC。</summary>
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


    /// <summary>只初始化空库，不修改不兼容的旧账本。</summary>
    public Store(string file, ILogger<Store> logger)
    {
        _logger = logger;
        _db = Open(file);
        DataSource = _db.DataSource;
        try
        {
            using var transaction = _db.BeginTransaction();
            using var command = _db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT count(*) FROM sqlite_schema";
            // 数据库中没有任何 Schema 对象并且数据库没有设置过非零的版本号 (之前开发时版本号为 0), 才执行建表语句
            if ((long)command.ExecuteScalar()! == 0 && GetSchemaVersion(command) == 0)
            {
                Execute(ReadSchema(), transaction);
            }
            else
            {
                CheckFormat(command);
            }

            transaction.Commit();
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }


    /// <summary>读取最近的操作记录，新的在前。</summary>
    public List<AuditEntry> GetAuditEntries(int limit = 500)
    {
        using var db = new LedgerContext(_db);
        return
        [
            .. db.Audit.OrderByDescending(a => a.InsertTime)
                .ThenByDescending(a => a.Id)
                .Take(limit)
        ];
    }

    /// <summary>后台用独立只读连接生成一致性快照，避免写入导出审计导致下次重复备份。</summary>
    internal void CreateSnapshot(string target)
    {
        using var source = Open(DataSource, SqliteOpenMode.ReadOnly);
        using var copy = Open(target);
        source.BackupDatabase(copy);
        using var command = copy.CreateCommand();
        CheckFormat(command);
        command.CommandText = "PRAGMA quick_check";
        if (command.ExecuteScalar() as string != "ok")
        {
            throw new InvalidDataException("账本完整性检查失败");
        }
    }

    /// <summary>先写临时文件再改名，导出中途失败不会损坏同名的旧备份。</summary>
    public void Export(string path)
    {
        var target = Path.GetFullPath(path);
        if (target == Path.GetFullPath(DataSource))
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
            AddAudit("导出备份", target);
            _logger.LogInformation("导出备份：{Path}", target);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>返回备份里的交易笔数；不是本程序的账本就抛出异常。只读打开，不改动源文件。</summary>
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

    /// <summary>(代码, 估值日) -> 历史收盘价。</summary>
    public Dictionary<(string, DateOnly), decimal> GetClosingPrices()
    {
        using var db = new LedgerContext(_db);
        return db.Closes.ToDictionary(c => (c.Symbol, c.Day), c => c.Price);
    }

    /// <summary>写入历史价格；价格为 null 表示删除。</summary>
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
                var now = FormatUtcTime(DateTimeOffset.UtcNow);
                db.Database.ExecuteSql(
                    $"""
                     INSERT INTO closes(symbol, day, price, source, insert_time, update_time)
                     VALUES({symbol}, {day}, {value}, {source}, {now}, {now})
                     ON CONFLICT(symbol, day) DO UPDATE SET
                         price = excluded.price,
                         source = excluded.source,
                         update_time = excluded.update_time
                     """
                );
            }

            var action = price == null ? "删除" : "保存";
            changes.Add($"历史价格已{action}：{symbol} {date}（{source}）");
        }

        transaction.Commit();
        foreach (var change in changes)
        {
            _logger.LogInformation("{Change}", change);
        }
    }

    /// <summary>清空交易，保留分类和报价。返回清空前自动备份的路径。</summary>
    public string Clear(List<Trade> current)
    {
        var backup = CreateAutoBackup("清空前");
        using var transaction = _db.BeginTransaction();
        AddAudit("清空交易", $"{current.Count} 笔，备份 {backup}", transaction);
        using var db = new LedgerContext(_db, transaction);
        db.Trades.ExecuteDelete();
        transaction.Commit();
        _logger.LogInformation("清空交易：{Count} 笔，备份 {Backup}", current.Count, backup);
        return backup;
    }

    /// <summary>同一次导入的交易共用一个 insert_time。手动记录不算导入。</summary>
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

    /// <summary>删除最近一次导入的交易。返回撤销前自动备份的路径。</summary>
    public string UndoImport(List<Trade> current)
    {
        var lastImportBatch = GetLastImportBatch(current);
        if (lastImportBatch.Count == 0)
        {
            throw new Exception("没有可撤销的导入");
        }

        try
        {
            Book.ValidateTrades([.. current.Except(lastImportBatch)]);
        }
        catch (FormatException e)
        {
            throw new Exception("无法撤销：之后的交易依赖这批导入，请先处理这些交易。\n" + e.Message, e);
        }

        var backup = CreateAutoBackup("撤销导入前");
        using var transaction = _db.BeginTransaction();
        AddAudit("撤销导入", $"{lastImportBatch.Count} 笔，备份 {backup}", transaction);
        using var db = new LedgerContext(_db, transaction);
        var ids = lastImportBatch.ConvertAll(t => t.Id);
        // 将 ID 集合作为单个 JSON 参数传递，避免大批量删除时超过 SQLite 参数数量上限。
        db.Trades.Where(t => EF.Parameter(ids).Contains(t.Id)).ExecuteDelete();

        transaction.Commit();
        _logger.LogInformation("撤销导入：{Count} 笔，备份 {Backup}", lastImportBatch.Count, backup);
        return backup;
    }

    /// <summary>用备份替换交易、报价和分类。审计记录只合并、不覆盖。</summary>
    public string Restore(string path)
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
                var source = Path.GetFullPath(path);
                AddAudit("从备份恢复", $"{source}，原账本备份 {backup}", transaction);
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
                        """, transaction
                );
                Book.ValidateTrades(Load(transaction));
                transaction.Commit();
                _logger.LogInformation("从备份恢复：{Path}，原账本备份 {Backup}", source, backup);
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


    /// <summary>用用户手动指定的类别覆盖自动识别结果；期权和国债不受影响。</summary>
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

    /// <summary>保存类别；选“自动识别”表示删除手动设置。</summary>
    public void SetCategory(string symbol, string kind)
    {
        using var db = new LedgerContext(_db);
        if (kind == "自动识别")
        {
            db.Categories.Where(c => c.Symbol == symbol).ExecuteDelete();
        }
        else
        {
            var now = FormatUtcTime(DateTimeOffset.UtcNow);
            db.Database.ExecuteSql(
                $"""
                 INSERT INTO categories(symbol, kind, insert_time, update_time)
                 VALUES({symbol}, {kind}, {now}, {now})
                 ON CONFLICT(symbol) DO UPDATE SET
                     kind = excluded.kind,
                     update_time = excluded.update_time
                 WHERE categories.kind <> excluded.kind
                 """
            );
        }

        _logger.LogInformation("类别已设置：{Symbol} {Kind}", symbol, kind);
    }

    /// <summary>按日期和录入顺序读出全部交易。</summary>
    public List<Trade> Load(SqliteTransaction? transaction = null)
    {
        using var db = new LedgerContext(_db, transaction);
        return [.. db.Trades.OrderBy(t => t.TradeDate).ThenBy(t => t.Id)];
    }

    /// <summary>代码 → 报价。</summary>
    public Dictionary<string, decimal> GetLatestPrices()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.Price);
    }

    /// <summary>代码 → 报价时间（UTC）。</summary>
    public Dictionary<string, string> GetQuoteTimes()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.QuoteTime);
    }

    /// <summary>
    /// 日常写入的统一入口：删除一笔（remove 为交易 id，0 表示不删）、新增交易、更新报价、补填手续费。
    /// 全部在一个事务里，提交前用 new Book 校验，任何一步出错整体回滚。
    /// </summary>
    public void Save(List<Trade> additions, long remove = 0,
        Dictionary<string, decimal>? prices = null,
        Dictionary<string, string>? timestamps = null, List<Trade>? fees = null)
    {
        using var transaction = _db.BeginTransaction();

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
                db.Database.ExecuteSql(
                    $"""
                     INSERT INTO quotes(symbol, price, quote_time, insert_time, update_time)
                     VALUES({s}, {v}, {quoteTime}, {now}, {now})
                     ON CONFLICT(symbol) DO UPDATE SET
                         price = excluded.price,
                         quote_time = excluded.quote_time,
                         update_time = excluded.update_time
                     """
                );
            }
        }

        Book.ValidateTrades(Load(transaction));
        transaction.Commit();
        _logger.LogInformation("账本已保存：新增 {Added}，删除 {Removed}，补填手续费 {Fees}，报价 {Quotes}",
            additions.Count, remove != 0 ? 1 : 0, fees?.Count ?? 0, prices?.Count ?? 0);
    }

    /// <summary>释放账本连接。</summary>
    public void Dispose()
    {
        _db.Dispose();
    }

    /// <summary>读取 SQLite 文件头中的应用自定义版本号。</summary>
    private static long GetSchemaVersion(SqliteCommand command)
    {
        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>打开和恢复使用使用相同版本的数据库版本</summary>
    private static void CheckFormat(SqliteCommand command)
    {
        if (GetSchemaVersion(command) != SchemaVersion)
        {
            throw new InvalidDataException("账本格式不兼容。请使用匹配版本的程序，或从完整的交易 CSV 重新导入。");
        }
    }

    /// <summary>读取内嵌的建表和触发器脚本。</summary>
    private static string ReadSchema()
    {
        using var stream = typeof(Store).Assembly.GetManifestResourceStream("Schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }


    /// <summary>危险操作前的自动备份，放在账本旁的 backups/ 目录。</summary>
    private string CreateAutoBackup(string reason)
    {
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
                { DataSource = file, Mode = mode, Pooling = false }.ToString()
        );
        db.Open();
        return db;
    }

    /// <summary>执行一条 SQL，args 依次绑定到 $p0、$p1……（参数化，不拼接字符串）。</summary>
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
    /// 手动写一条操作记录（增删改数据本身由触发器记录）。诊断日志由调用方在提交成功后写。
    /// </summary>
    /// <param name="action">操作名。</param>
    /// <param name="detail">操作详情。</param>
    /// <param name="transaction">所在事务，可为空。</param>
    private void AddAudit(string action, string detail, SqliteTransaction? transaction = null)
    {
        using var db = new LedgerContext(_db, transaction);
        db.Audit.Add(new AuditEntry(0, DateTimeOffset.UtcNow, action, detail));
        db.SaveChanges();
    }
}
