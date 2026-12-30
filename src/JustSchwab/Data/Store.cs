using System.Globalization;
using System.Runtime.InteropServices;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;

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

    public string DataSource => _db.DataSource;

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
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT at,action,detail FROM audit ORDER BY at DESC,id DESC LIMIT $limit";
        c.Parameters.AddWithValue("$limit", limit);
        using var r = c.ExecuteReader();
        var entries = new List<AuditEntry>();
        while (r.Read())
        {
            var at = DateTime.Parse(r.GetString(0), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            entries.Add(new AuditEntry(at, r.GetString(1), r.GetString(2)));
        }

        return entries;
    }

    /// <summary>
    /// 先写临时文件再改名，导出中途失败不会损坏同名的旧备份。
    /// </summary>
    public void Export(string path)
    {
        var target = Path.GetFullPath(path);
        if (_db.DataSource != ":memory:" && target == Path.GetFullPath(_db.DataSource))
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
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT symbol,day,price FROM closes";
        using var r = c.ExecuteReader();
        var closes = new Dictionary<(string, DateOnly), decimal>();
        while (r.Read())
        {
            closes[(r.GetString(0), DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd"))] = r.GetDecimal(2);
        }

        return closes;
    }

    /// <summary>
    /// 写入历史价格；价格为 null 表示删除。
    /// </summary>
    public void SaveCloses(IEnumerable<(string Symbol, DateOnly Day, decimal? Price)> closes, string source)
    {
        using var tx = _db.BeginTransaction();
        // 日志只记代码和日期，不记价格；提交成功后才写。
        var changes = new List<string>();
        foreach (var (symbol, day, price) in closes)
        {
            var date = day.ToString("yyyy-MM-dd");
            if (price is not { } value)
            {
                Execute("DELETE FROM closes WHERE symbol=$p0 AND day=$p1", tx, symbol, date);
            }
            else if (value < 0)
            {
                throw new Exception("价格不能为负");
            }
            else
            {
                Execute("INSERT OR REPLACE INTO closes VALUES($p0,$p1,$p2,$p3)", tx, symbol, date, value, source);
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
        Execute("DELETE FROM trades", tx);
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
        foreach (var t in batch)
        {
            Execute("DELETE FROM trades WHERE id=$p0", tx, t.Id);
        }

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
        if (_db.DataSource == ":memory:")
        {
            return "（内存账本，未备份）";
        }

        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_db.DataSource))!, "backups");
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
        Execute("INSERT INTO audit(at,action,detail) VALUES(strftime('%Y-%m-%d %H:%M:%fZ','now'),$p0,$p1)", tx,
            action, detail);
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
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT symbol,kind FROM categories";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            if (book.Assets.TryGetValue(r.GetString(0), out var p) && p.Kind is "股票" or "基金" or "未分类")
            {
                p.Kind = r.GetString(1);
            }
        }
    }

    /// <summary>
    /// 保存类别；选“自动识别”表示删除手动设置。
    /// </summary>
    public void SetCategory(string symbol, string kind)
    {
        using var c = _db.CreateCommand();
        c.CommandText = kind == "自动识别"
            ? "DELETE FROM categories WHERE symbol=$symbol"
            : "INSERT OR REPLACE INTO categories VALUES($symbol,$kind)";
        c.Parameters.AddWithValue("$symbol", symbol);
        if (kind != "自动识别")
        {
            c.Parameters.AddWithValue("$kind", kind);
        }

        c.ExecuteNonQuery();
        Log.Info($"类别已设置：{symbol} {kind}");
    }

    /// <summary>
    /// 按日期和录入顺序读出全部交易。
    /// </summary>
    public List<Trade> Load(SqliteTransaction? tx = null)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx;
        c.CommandText =
            "SELECT id,day,action,symbol,qty,price,cents,note,source,added_utc,fee FROM trades ORDER BY day,id";
        using var r = c.ExecuteReader();
        var rows = new List<Trade>();
        while (r.Read())
        {
            rows.Add(new Trade(
                DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd"),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetInt64(6),
                r.GetString(7),
                r.GetString(8),
                r.GetInt64(0),
                r.IsDBNull(9)
                    ? null
                    : DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture),
                r.IsDBNull(10) ? null : r.GetInt64(10))
            );
        }

        return rows;
    }

    /// <summary>
    /// 代码 → 报价。
    /// </summary>
    public Dictionary<string, decimal> Prices()
    {
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT symbol,price FROM quotes";
        using var r = c.ExecuteReader();
        var prices = new Dictionary<string, decimal>();
        while (r.Read())
        {
            prices[r.GetString(0)] = r.GetDecimal(1);
        }

        return prices;
    }

    /// <summary>
    /// 代码 → 报价时间（UTC）。
    /// </summary>
    public Dictionary<string, string> QuoteTimes()
    {
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT symbol,updated FROM quotes";
        using var r = c.ExecuteReader();
        var times = new Dictionary<string, string>();
        while (r.Read())
        {
            times[r.GetString(0)] = r.GetString(1);
        }

        return times;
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

        if (remove != 0)
        {
            Run("DELETE FROM trades WHERE id=$p0", remove);
        }

        foreach (var t in fees ?? [])
        {
            Run("UPDATE trades SET fee=$p0 WHERE id=$p1 AND fee IS NULL", t.Fee!.Value, t.Id);
        }

        var added = UtcText(DateTimeOffset.UtcNow);
        foreach (var t in additions)
        {
            Run(
                "INSERT INTO trades(day,action,symbol,qty,price,cents,note,source,added_utc,fee) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)",
                t.Day.ToString("yyyy-MM-dd"), t.Action, t.Symbol, t.Qty, t.Price, t.Cents, t.Note, t.Source, added,
                (object?)t.Fee ?? DBNull.Value);
        }

        if (prices != null)
        {
            foreach (var (s, v) in prices)
            {
                if (v < 0)
                {
                    throw new Exception("报价不能为负");
                }

                Run("INSERT OR REPLACE INTO quotes VALUES($p0,$p1,$p2)", s, v,
                    timestamps?[s] ?? UtcText(DateTimeOffset.UtcNow));
            }
        }

        _ = new Book(Load(tx));
        tx.Commit();
        Log.Info(
            $"账本已保存：新增 {additions.Count}，删除 {(remove != 0 ? 1 : 0)}，补填手续费 {fees?.Count ?? 0}，报价 {prices?.Count ?? 0}");
        return;

        void Run(string sql, params object[] args)
        {
            Execute(sql, tx, args);
        }
    }

    /// <summary>释放账本连接。</summary>
    public void Dispose()
    {
        _db.Dispose();
    }
}
