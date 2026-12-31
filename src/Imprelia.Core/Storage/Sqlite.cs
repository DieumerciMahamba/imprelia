using System.Runtime.InteropServices;
using System.Text;

namespace Imprelia.Storage;

public sealed class SqliteException(string message, int code) : Exception(message) { public int Code { get; } = code; }

/// <summary>Acces minimal au SQLite fourni avec Windows (winsqlite3.dll) : aucune bibliotheque a livrer.</summary>
public sealed unsafe class SqliteDb : IDisposable
{
    const string Lib = "winsqlite3.dll";
    [DllImport(Lib)] static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport(Lib)] static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(nint db, byte[] sql, int n, out nint stmt, nint tail);
    [DllImport(Lib)] static extern int sqlite3_step(nint stmt);
    [DllImport(Lib)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Lib)] static extern int sqlite3_bind_text(nint stmt, int i, byte* v, int n, nint d);
    [DllImport(Lib)] static extern int sqlite3_bind_int64(nint stmt, int i, long v);
    [DllImport(Lib)] static extern int sqlite3_bind_double(nint stmt, int i, double v);
    [DllImport(Lib)] static extern int sqlite3_bind_null(nint stmt, int i);
    [DllImport(Lib)] static extern int sqlite3_column_count(nint stmt);
    [DllImport(Lib)] static extern int sqlite3_column_type(nint stmt, int i);
    [DllImport(Lib)] static extern long sqlite3_column_int64(nint stmt, int i);
    [DllImport(Lib)] static extern double sqlite3_column_double(nint stmt, int i);
    [DllImport(Lib)] static extern nint sqlite3_column_text(nint stmt, int i);
    [DllImport(Lib)] static extern int sqlite3_column_bytes(nint stmt, int i);
    [DllImport(Lib)] static extern nint sqlite3_errmsg(nint db);
    [DllImport(Lib)] static extern long sqlite3_last_insert_rowid(nint db);
    [DllImport(Lib)] static extern int sqlite3_changes(nint db);
    [DllImport(Lib)] static extern int sqlite3_busy_timeout(nint db, int ms);

    nint _db;
    readonly Lock _gate = new();

    public SqliteDb(string path)
    {
        var rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out _db, 0x2 | 0x4 | 0x10000, 0);
        if (rc != 0) { var m = Error(); sqlite3_close_v2(_db); throw new SqliteException($"Ouverture de la base impossible : {m}", rc); }
        sqlite3_busy_timeout(_db, 5000);
    }

    string Error() => _db == 0 ? "?" : Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "?";

    public int Execute(string sql, params object?[] args)
    {
        lock (_gate) { Run(sql, args, null); return sqlite3_changes(_db); }
    }

    public long Insert(string sql, params object?[] args)
    {
        lock (_gate) { Run(sql, args, null); return sqlite3_last_insert_rowid(_db); }
    }

    public List<object?[]> Query(string sql, params object?[] args)
    {
        var rows = new List<object?[]>();
        lock (_gate) Run(sql, args, rows);
        return rows;
    }

    public void Transaction(Action work)
    {
        lock (_gate)
        {
            Run("BEGIN IMMEDIATE", [], null);
            try { work(); Run("COMMIT", [], null); }
            catch { try { Run("ROLLBACK", [], null); } catch { } throw; }
        }
    }

    void Run(string sql, object?[] args, List<object?[]>? rows)
    {
        ObjectDisposedException.ThrowIf(_db == 0, this);
        var b = Encoding.UTF8.GetBytes(sql + "\0");
        var rc = sqlite3_prepare_v2(_db, b, b.Length, out var st, 0);
        if (rc != 0) throw new SqliteException($"{Error()} [{sql}]", rc);
        try
        {
            for (var i = 0; i < args.Length; i++) Bind(st, i + 1, args[i]);
            while ((rc = sqlite3_step(st)) == 100)
            {
                if (rows is null) continue;
                var n = sqlite3_column_count(st);
                var row = new object?[n];
                for (var i = 0; i < n; i++)
                    row[i] = sqlite3_column_type(st, i) switch
                    {
                        1 => sqlite3_column_int64(st, i),
                        2 => sqlite3_column_double(st, i),
                        5 => null,
                        _ => Text(st, i)
                    };
                rows.Add(row);
            }
            if (rc != 101) throw new SqliteException($"{Error()} [{sql}]", rc);
        }
        finally { sqlite3_finalize(st); }
    }

    static string Text(nint st, int i)
    {
        var p = sqlite3_column_text(st, i);
        return p == 0 ? "" : Encoding.UTF8.GetString((byte*)p, sqlite3_column_bytes(st, i));
    }

    static void Bind(nint st, int i, object? v)
    {
        switch (v)
        {
            case null: sqlite3_bind_null(st, i); break;
            case string s:
                var b = Encoding.UTF8.GetBytes(s);
                if (b.Length == 0) b = [0];
                fixed (byte* p = b) sqlite3_bind_text(st, i, p, s.Length == 0 ? 0 : b.Length, -1);
                break;
            case double d: sqlite3_bind_double(st, i, d); break;
            case decimal m: sqlite3_bind_double(st, i, (double)m); break;
            case bool f: sqlite3_bind_int64(st, i, f ? 1 : 0); break;
            case DateTime t: sqlite3_bind_int64(st, i, new DateTimeOffset(t.ToUniversalTime()).ToUnixTimeMilliseconds()); break;
            case Enum e: sqlite3_bind_int64(st, i, Convert.ToInt64(e)); break;
            default: sqlite3_bind_int64(st, i, Convert.ToInt64(v)); break;
        }
    }

    public void Dispose()
    {
        lock (_gate) { if (_db != 0) sqlite3_close_v2(_db); _db = 0; }
    }
}
