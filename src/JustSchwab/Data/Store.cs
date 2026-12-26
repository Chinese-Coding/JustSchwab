using System.Runtime.InteropServices;
using JustSchwab.Models;
using JustSchwab.Services;
using Microsoft.Data.Sqlite;

namespace JustSchwab.Data;

internal class Store : IDisposable
{
    private readonly SqliteConnection _db;

    public string DataSource => _db.DataSource;

    static Store()
    {
        NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
            (name, assembly, _) => name != "sqlite3"
                ? IntPtr.Zero
                : OperatingSystem.IsWindows()
                    ? NativeLibrary.Load("e_sqlite3", assembly, null)
                    : NativeLibrary.Load("libsqlite3.so.0"));
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
    }

    public Store(string file)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _db.Open();
        using var c = _db.CreateCommand();
        c.CommandText = """
                        CREATE TABLE IF NOT EXISTS trades(id INTEGER PRIMARY KEY,day TEXT,action TEXT,symbol TEXT,
                            qty TEXT,price TEXT,cents INTEGER,note TEXT,source TEXT) STRICT;
                        CREATE INDEX IF NOT EXISTS history ON trades(symbol,day);
                        CREATE TABLE IF NOT EXISTS quotes(symbol TEXT PRIMARY KEY,price TEXT,updated TEXT) STRICT;
                        CREATE TABLE IF NOT EXISTS categories(symbol TEXT PRIMARY KEY,kind TEXT NOT NULL) STRICT;
                        """;
        c.ExecuteNonQuery();
        c.CommandText = "SELECT count(*) FROM pragma_table_info('trades') WHERE name='added_utc'";
        if ((long)c.ExecuteScalar()! != 0)
        {
            return;
        }

        c.CommandText = "ALTER TABLE trades ADD COLUMN added_utc INTEGER";
        c.ExecuteNonQuery();
    }

    public void ApplyCategories(Book book)
    {
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT symbol,kind FROM categories";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            if (book.assets.TryGetValue(r.GetString(0), out var p) && p.kind is "股票" or "基金" or "未分类")
            {
                p.kind = r.GetString(1);
            }
        }
    }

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
    }

    public List<Trade> Load(SqliteTransaction? tx = null)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT * FROM trades ORDER BY day,id";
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
                r.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(9)))
            );
        }

        return rows;
    }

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

    public void Save(List<Trade> current, List<Trade> additions, long remove = 0,
        Dictionary<string, decimal>? prices = null,
        Dictionary<string, string>? timestamps = null)
    {
        using var tx = _db.BeginTransaction();
        if (!Load(tx).SequenceEqual(current))
        {
            throw new Exception("其他窗口已更新账本，请重新打开");
        }

        if (remove != 0)
        {
            Run("DELETE FROM trades WHERE id=$p0", remove);
        }

        var added = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var t in additions)
        {
            Run(
                "INSERT INTO trades(day,action,symbol,qty,price,cents,note,source,added_utc) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8)",
                t.Day.ToString("yyyy-MM-dd"), t.Action, t.Symbol, t.Qty, t.Price, t.Cents, t.Note, t.Source, added);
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
                    timestamps?[s] ?? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            }
        }

        _ = new Book(Load(tx));
        tx.Commit();
        return;

        void Run(string sql, params object[] args)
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
    }

    public void Dispose()
    {
        _db.Dispose();
    }
}
