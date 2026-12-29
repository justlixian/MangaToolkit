using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MangaToolkit;

/// <summary>An error reported by SQLite.</summary>
public sealed class SqliteException : Exception
{
    public SqliteException(int code, string message) : base($"{message} (SQLite error {code})") => Code = code;

    public int Code { get; }
}

/// <summary>
/// A minimal SQLite connection over the system library: winsqlite3.dll, which ships with Windows 10 and 11,
/// so the exe needs no extra package or native file. (On other systems it uses libsqlite3, which is how the
/// tests run.) Only what SeriesDatabase needs: run statements, read rows, transactions. One connection, shared
/// by any number of threads; every call takes a lock.
/// </summary>
internal sealed class SqliteDb : IDisposable
{
    private const int Ok = 0, Row = 100, Done = 101;
    private const int OpenReadWrite = 0x2, OpenCreate = 0x4, OpenFullMutex = 0x10000;
    private const int TypeInteger = 1, TypeNull = 5;

    private static readonly IntPtr Transient = new(-1);          // SQLITE_TRANSIENT: SQLite copies the text
    private readonly object _gate = new();
    private IntPtr _db;

    private SqliteDb(IntPtr db) => _db = db;

    public static SqliteDb Open(string path)
    {
        var rc = Native.sqlite3_open_v2(Utf8(path), out var db, OpenReadWrite | OpenCreate | OpenFullMutex, IntPtr.Zero);
        if (rc != Ok)
        {
            var message = db == IntPtr.Zero ? "cannot open database" : ErrorMessage(db);
            if (db != IntPtr.Zero) Native.sqlite3_close_v2(db);
            throw new SqliteException(rc, message);
        }
        Native.sqlite3_busy_timeout(db, 5000);                    // wait up to 5 s for another connection's lock
        return new SqliteDb(db);
    }

    /// <summary>Run one statement, ignoring any rows it returns. Returns the number of rows it changed.</summary>
    public int Execute(string sql, params object?[] args)
    {
        lock (_gate)
        {
            RunStatement(sql, args, null);
            return Native.sqlite3_changes(Handle());
        }
    }

    /// <summary>Run a query and return every row. Values are string, long or null.</summary>
    public List<object?[]> Query(string sql, params object?[] args)
    {
        var rows = new List<object?[]>();
        lock (_gate) RunStatement(sql, args, rows);
        return rows;
    }

    /// <summary>Run <paramref name="work"/> in a transaction: committed if it returns, rolled back if it throws.</summary>
    public void InTransaction(Action work)
    {
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                work();
                Execute("COMMIT");
            }
            catch
            {
                try { Execute("ROLLBACK"); } catch (SqliteException) { }
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_db == IntPtr.Zero) return;
            Native.sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
        }
    }

    // ---- internals

    private IntPtr Handle() => _db != IntPtr.Zero ? _db : throw new ObjectDisposedException(nameof(SqliteDb));

    private void RunStatement(string sql, object?[] args, List<object?[]>? rows)
    {
        var db = Handle();
        var rc = Native.sqlite3_prepare_v2(db, Utf8(sql), -1, out var stmt, out _);
        if (rc != Ok) throw new SqliteException(rc, ErrorMessage(db));
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var index = i + 1;
                rc = args[i] switch
                {
                    null => Native.sqlite3_bind_null(stmt, index),
                    string s => BindText(stmt, index, s),
                    int n => Native.sqlite3_bind_int64(stmt, index, n),
                    long n => Native.sqlite3_bind_int64(stmt, index, n),
                    var other => BindText(stmt, index, Convert.ToString(other, System.Globalization.CultureInfo.InvariantCulture)!),
                };
                if (rc != Ok) throw new SqliteException(rc, ErrorMessage(db));
            }

            while ((rc = Native.sqlite3_step(stmt)) == Row)
            {
                if (rows is null) continue;
                var count = Native.sqlite3_column_count(stmt);
                var values = new object?[count];
                for (var c = 0; c < count; c++)
                {
                    var type = Native.sqlite3_column_type(stmt, c);
                    values[c] = type switch
                    {
                        TypeNull => null,
                        TypeInteger => Native.sqlite3_column_int64(stmt, c),
                        _ => Marshal.PtrToStringUTF8(Native.sqlite3_column_text(stmt, c), Native.sqlite3_column_bytes(stmt, c)),
                    };
                }
                rows.Add(values);
            }
            if (rc != Done) throw new SqliteException(rc, ErrorMessage(db));
        }
        finally
        {
            Native.sqlite3_finalize(stmt);
        }
    }

    private static int BindText(IntPtr stmt, int index, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Native.sqlite3_bind_text(stmt, index, bytes, bytes.Length, Transient);
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    private static string ErrorMessage(IntPtr db) => Marshal.PtrToStringUTF8(Native.sqlite3_errmsg(db)) ?? "unknown error";

    private static class Native
    {
        private const string Lib = "sqlite3";

        static Native()
        {
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
        }

        private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
        {
            if (name != Lib) return IntPtr.Zero;
            var candidates = OperatingSystem.IsWindows()
                ? new[] { "winsqlite3.dll", "sqlite3.dll" }
                : new[] { "libsqlite3.so.0", "libsqlite3.dylib", "libsqlite3" };
            foreach (var c in candidates)
                if (NativeLibrary.TryLoad(c, out var handle)) return handle;
            return IntPtr.Zero;
        }

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_close_v2(IntPtr db);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_busy_timeout(IntPtr db, int ms);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr sqlite3_errmsg(IntPtr db);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_changes(IntPtr db);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_step(IntPtr stmt);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_bind_null(IntPtr stmt, int index);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] text, int length, IntPtr destructor);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_column_count(IntPtr stmt);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_column_type(IntPtr stmt, int column);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern long sqlite3_column_int64(IntPtr stmt, int column);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern int sqlite3_column_bytes(IntPtr stmt, int column);
    }
}
