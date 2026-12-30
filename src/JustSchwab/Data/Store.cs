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
internal record AuditEntry(DateTime AtUtc, string Action, string Detail);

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
    public static string UtcText(DateTimeOffset time) =>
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

    /// <summary>
    /// 打开账本：建表和触发器，缺少手续费列的账本先备份再升级。
    /// </summary>
    public Store(string file)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _db.Open();
        // SQLite 打开内存库后返回的文件名为空，保留内存标识以跳过自动备份。
        DataSource = file == ":memory:" ? file : _db.DataSource;
        var upgrade = NeedsFeeColumn();
        if (upgrade)
        {
            AutoBackup("升级前");
        }

        using var tx = _db.BeginTransaction();
        if (upgrade)
        {
            // 交易触发器要重建，操作记录才会包含手续费。
            Execute("""
                    ALTER TABLE trades ADD COLUMN fee INTEGER;
                    DROP TRIGGER IF EXISTS trade_added;
                    DROP TRIGGER IF EXISTS trade_changed;
                    DROP TRIGGER IF EXISTS trade_deleted;
                    """, tx);
        }

        Execute(Schema(), tx);
        tx.Commit();
        if (upgrade)
        {
            Log.Info("账本已升级，已添加手续费列");
        }

        using var c = _db.CreateCommand();
        c.CommandText = "SELECT type FROM pragma_table_info('trades') WHERE name='added_utc'";
        if (c.ExecuteScalar() is "TEXT")
        {
            return;
        }

        _db.Dispose();
        throw new Exception("账本是旧格式，请改名备份后重新启动：" + file);
    }

    /// <summary>
    /// 只升级当前时间格式的账本；更早的格式保持原样，由构造函数拒绝。
    /// </summary>
    private bool NeedsFeeColumn()
    {
        using var c = _db.CreateCommand();
        c.CommandText = """
                        SELECT EXISTS(SELECT 1 FROM pragma_table_info('trades') WHERE name='added_utc' AND type='TEXT')
                            AND NOT EXISTS(SELECT 1 FROM pragma_table_info('trades') WHERE name='fee')
                        """;
        return (long)c.ExecuteScalar()! == 1;
    }

    /// <summary>读取内嵌的建表和触发器脚本。</summary>
    private static string Schema()
    {
        using var stream = typeof(Store).Assembly.GetManifestResourceStream("Schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 读取最近的操作记录，新的在前。
    /// </summary>
    public List<AuditEntry> Audit(int limit = 500)
    {
        using var db = new LedgerContext(_db);
        return db.Audit.OrderByDescending(a => a.AtUtc)
            .ThenByDescending(a => EF.Property<long>(a, "id"))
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
            Log.Info("导出备份：" + target);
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
            using var c = db.CreateCommand();
            c.CommandText = """
                            SELECT count(*) FROM pragma_table_info('trades') WHERE name IN
                                ('id','day','action','symbol','qty','price','cents','note','source','added_utc')
                            """;
            if ((long)c.ExecuteScalar()! != 10)
            {
                throw new Exception("所选文件不是 JustSchwab 备份");
            }

            c.CommandText = "SELECT type FROM pragma_table_info('trades') WHERE name='added_utc'";
            if (c.ExecuteScalar() is not "TEXT")
            {
                throw new Exception("所选备份是旧格式，当前版本无法恢复");
            }

            c.CommandText = "SELECT count(*) FROM trades";
            return (int)(long)c.ExecuteScalar()!;
        }
        catch (SqliteException e)
        {
            throw new Exception("无法读取备份文件", e);
        }
    }

    /// <summary>检查备份是否包含手续费列。</summary>
    private static bool HasFee(string path)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var c = db.CreateCommand();
        c.CommandText = "SELECT count(*) FROM pragma_table_info('trades') WHERE name='fee'";
        return (long)c.ExecuteScalar()! == 1;
    }

    /// <summary>
    /// 判断现在的 SQLite 里面有没有某张表
    /// </summary>
    /// <param name="path"></param>
    /// <param name="name"></param>
    /// <returns></returns>
    private static bool HasTable(string path, string name)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var c = db.CreateCommand();
        c.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$name";
        c.Parameters.AddWithValue("$name", name);
        return (long)c.ExecuteScalar()! == 1;
    }

    /// <summary>
    /// (代码, 估值日) -&gt; 历史收盘价。
    /// </summary>
    public Dictionary<(string, DateOnly), decimal> Closes()
    {
        using var db = new LedgerContext(_db);
        return db.Closes.ToDictionary(c => (c.Symbol, c.Day), c => c.Price);
    }

    /// <summary>
    /// 写入历史价格；价格为 null 表示删除。
    /// </summary>
    public void SaveCloses(IEnumerable<(string Symbol, DateOnly Day, decimal? Price)> closes, string source)
    {
        using var tx = _db.BeginTransaction();
        using var db = new LedgerContext(_db, tx);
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
                db.Database.ExecuteSql(
                    $"INSERT OR REPLACE INTO closes(symbol,day,price,source) VALUES({symbol},{day},{value},{source})");
            }

            changes.Add($"历史价格已{(price == null ? "删除" : "保存")}：{symbol} {date}（{source}）");
        }

        tx.Commit();
        foreach (var change in changes)
        {
            Log.Info(change);
        }
    }

    /// <summary>
    /// 清空交易，保留分类和报价。返回清空前自动备份的路径。
    /// </summary>
    public string Clear(List<Trade> current)
    {
        var backup = AutoBackup("清空前");
        using var tx = _db.BeginTransaction();
        CheckCurrent(current, tx);
        Record("清空交易", $"{current.Count} 笔，备份 {backup}", tx);
        using var db = new LedgerContext(_db, tx);
        db.Trades.ExecuteDelete();
        tx.Commit();
        Log.Info($"清空交易：{current.Count} 笔，备份 {backup}");
        return backup;
    }

    /// <summary>
    /// 同一次导入的交易共用一个 added_utc。手动记录和没有添加时间的旧记录不算导入。
    /// </summary>
    public static List<Trade> LastImport(List<Trade> rows)
    {
        var imported = rows.FindAll(t => t.Source != "手记" && t.Added != null);
        var latest = imported.Max(t => t.Added);
        return [.. imported.Where(t => t.Added == latest)];
    }

    /// <summary>
    /// 删除最近一次导入的交易。返回撤销前自动备份的路径。
    /// </summary>
    public string UndoImport(List<Trade> current)
    {
        var batch = LastImport(current);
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

        var backup = AutoBackup("撤销导入前");
        using var tx = _db.BeginTransaction();
        CheckCurrent(current, tx);
        Record("撤销导入", $"{batch.Count} 笔，备份 {backup}", tx);
        using var db = new LedgerContext(_db, tx);
        var ids = batch.ConvertAll(t => t.Id);
        db.Trades.Where(t => EF.Parameter(ids).Contains(t.Id)).ExecuteDelete();

        tx.Commit();
        Log.Info($"撤销导入：{batch.Count} 笔，备份 {backup}");
        return backup;
    }

    /// <summary>
    /// 用备份替换交易、报价和分类。审计记录只合并、不覆盖。
    /// </summary>
    public string Restore(string path, List<Trade> current)
    {
        Inspect(path);
        // 旧版备份没有手续费列。
        var fee = HasFee(path) ? "fee" : "NULL";
        // 没有历史价格表的旧备份，保留当前的历史价格。
        var closes = HasTable(path, "closes")
            ? "DELETE FROM main.closes; INSERT INTO main.closes SELECT symbol,day,price,source FROM src.closes;"
            : "";
        var temp = Path.GetTempFileName();
        try
        {
            File.Copy(path, temp, true);
            var backup = AutoBackup("恢复前");
            Execute("ATTACH DATABASE $p0 AS src", null, temp);
            try
            {
                using var tx = _db.BeginTransaction();
                CheckCurrent(current, tx);
                Record("从备份恢复", $"{Path.GetFullPath(path)}，原账本备份 {backup}", tx);
                Execute($"""
                         INSERT INTO audit(at,action,detail)
                         SELECT at,action,detail FROM src.audit s WHERE NOT EXISTS(
                             SELECT 1 FROM main.audit m WHERE m.at=s.at AND m.action=s.action AND m.detail=s.detail);
                         DELETE FROM main.trades;
                         DELETE FROM main.quotes;
                         DELETE FROM main.categories;
                         INSERT INTO main.trades(id,day,action,symbol,qty,price,cents,note,source,added_utc,fee)
                             SELECT id,day,action,symbol,qty,price,cents,note,source,added_utc,{fee} FROM src.trades;
                         INSERT INTO main.quotes SELECT symbol,price,updated FROM src.quotes;
                         INSERT INTO main.categories SELECT symbol,kind FROM src.categories;
                         {closes}
                         """, tx);
                _ = new Book(Load(tx));
                tx.Commit();
                Log.Info($"从备份恢复：{Path.GetFullPath(path)}，原账本备份 {backup}");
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
    private string AutoBackup(string reason)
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
    private void Execute(string sql, SqliteTransaction? tx, params object[] args)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx;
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
    /// <param name="tx">所在事务，可为空。</param>
    private void Record(string action, string detail, SqliteTransaction? tx = null)
    {
        using var db = new LedgerContext(_db, tx);
        db.Audit.Add(new AuditEntry(DateTime.UtcNow, action, detail));
        db.SaveChanges();
    }

    /// <summary>
    /// 防止多开窗口互相覆盖：界面上的数据和库里的不一致就拒绝写入。
    /// </summary>
    private void CheckCurrent(List<Trade> current, SqliteTransaction tx)
    {
        if (!Load(tx).SequenceEqual(current))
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
            db.Database.ExecuteSql($"INSERT OR REPLACE INTO categories(symbol,kind) VALUES({symbol},{kind})");
        }

        Log.Info($"类别已设置：{symbol} {kind}");
    }

    /// <summary>
    /// 按日期和录入顺序读出全部交易。
    /// </summary>
    public List<Trade> Load(SqliteTransaction? tx = null)
    {
        using var db = new LedgerContext(_db, tx);
        return db.Trades.OrderBy(t => t.Day).ThenBy(t => t.Id).ToList();
    }

    /// <summary>
    /// 代码 → 报价。
    /// </summary>
    public Dictionary<string, decimal> Prices()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.Price);
    }

    /// <summary>
    /// 代码 → 报价时间（UTC）。
    /// </summary>
    public Dictionary<string, string> QuoteTimes()
    {
        using var db = new LedgerContext(_db);
        return db.Quotes.ToDictionary(q => q.Symbol, q => q.Updated);
    }

    /// <summary>
    /// 日常写入的统一入口：删除一笔（remove 为交易 id，0 表示不删）、新增交易、更新报价、补填手续费。
    /// 全部在一个事务里，提交前用 new Book 校验，任何一步出错整体回滚。
    /// </summary>
    public void Save(List<Trade> current, List<Trade> additions, long remove = 0,
        Dictionary<string, decimal>? prices = null,
        Dictionary<string, string>? timestamps = null, List<Trade>? fees = null)
    {
        using var tx = _db.BeginTransaction();
        CheckCurrent(current, tx);

        using var db = new LedgerContext(_db, tx);
        if (remove != 0)
        {
            db.Trades.Where(t => t.Id == remove).ExecuteDelete();
        }

        foreach (var trade in fees ?? [])
        {
            var fee = trade.Fee!.Value;
            db.Trades.Where(t => t.Id == trade.Id && t.Fee == null)
                .ExecuteUpdate(update => update.SetProperty(t => t.Fee, fee));
        }

        // 同批交易共用时间。复制后再入库，避免生成的主键改动界面上的原记录。
        var added = DateTimeOffset.UtcNow;
        foreach (var trade in additions)
        {
            db.Trades.Add(trade with { Id = 0, Added = added });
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

                var updated = timestamps?[s] ?? UtcText(DateTimeOffset.UtcNow);
                db.Database.ExecuteSql(
                    $"INSERT OR REPLACE INTO quotes(symbol,price,updated) VALUES({s},{v},{updated})");
            }
        }

        _ = new Book(Load(tx));
        tx.Commit();
        Log.Info(
            $"账本已保存：新增 {additions.Count}，删除 {(remove != 0 ? 1 : 0)}，补填手续费 {fees?.Count ?? 0}，报价 {prices?.Count ?? 0}");
    }

    /// <summary>释放账本连接。</summary>
    public void Dispose()
    {
        _db.Dispose();
    }
}
