using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace NR2003.SeasonManager.Infrastructure.Persistence;

/// <summary>
/// Where user data lives. Defaults to %LOCALAPPDATA%\NR2003SeasonManager (never beside the executable).
/// The NR2003SM_DATA_DIR environment variable or the constructor can redirect it (tests, portable use).
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }

    public AppPaths(string? root = null)
    {
        Root = root
            ?? Environment.GetEnvironmentVariable("NR2003SM_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "NR2003SeasonManager");
        Directory.CreateDirectory(Root);
        foreach (var d in new[] { SeasonsDir, NumberLogoCacheDir, UserArtDir, ExportsDir, LogsDir }) Directory.CreateDirectory(d);
    }

    public string DatabasePath => Path.Combine(Root, "seasonmanager.db");
    public string SettingsPath => Path.Combine(Root, "settings.json");
    public string SeasonsDir => Path.Combine(Root, "Seasons");
    public string NumberLogoCacheDir => Path.Combine(Root, "NumberLogos");
    public string UserArtDir => Path.Combine(Root, "UserNumberArt");
    public string ExportsDir => Path.Combine(Root, "Exports");
    public string LogsDir => Path.Combine(Root, "Logs");

    public string SeasonDir(Guid seasonId)
    {
        var d = Path.Combine(SeasonsDir, seasonId.ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    public string SeasonImportsDir(Guid seasonId)
    {
        var d = Path.Combine(SeasonDir(seasonId), "Imports");
        Directory.CreateDirectory(d);
        return d;
    }
}

/// <summary>Thin parameterized-SQL helper over Microsoft.Data.Sqlite with embedded migrations.</summary>
public sealed class Database
{
    private readonly string _connectionString;

    public Database(string path)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            Pooling = false,
        }.ToString();
    }

    public string Path { get; }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    public static IReadOnlyList<(int Version, string Name, string Sql)> EmbeddedMigrations()
    {
        var asm = typeof(Database).Assembly;
        return asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("Migrations.V", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n =>
            {
                var name = n["Migrations.".Length..];
                var version = int.Parse(name[1..name.IndexOf("__", StringComparison.Ordinal)], CultureInfo.InvariantCulture);
                using var s = asm.GetManifestResourceStream(n)!;
                using var r = new StreamReader(s);
                return (version, name, r.ReadToEnd());
            })
            .OrderBy(m => m.version)
            .ToList();
    }

    /// <summary>Applies any migration newer than the stored schema version, each in its own transaction.</summary>
    public int Migrate()
    {
        using var c = Open();
        Exec(c, null, "CREATE TABLE IF NOT EXISTS schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_utc TEXT NOT NULL)");
        var current = Convert.ToInt32(Scalar(c, null, "SELECT IFNULL(MAX(version),0) FROM schema_version") ?? 0, CultureInfo.InvariantCulture);
        var applied = 0;
        foreach (var (version, name, sql) in EmbeddedMigrations().Where(m => m.Version > current))
        {
            using var tx = c.BeginTransaction();
            Exec(c, tx, sql);
            Exec(c, tx, "INSERT INTO schema_version(version,name,applied_utc) VALUES ($v,$n,$t)", ("$v", version), ("$n", name), ("$t", Now()));
            tx.Commit();
            applied++;
        }
        return applied;
    }

    public static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    public static int Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public static List<T> Query<T>(SqliteConnection c, SqliteTransaction? tx, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private static SqliteCommand Command(SqliteConnection c, SqliteTransaction? tx, string sql, (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args)
        {
            cmd.Parameters.AddWithValue(n, v switch
            {
                null => DBNull.Value,
                Guid g => g.ToString(),
                bool b => b ? 1 : 0,
                Enum e => e.ToString(),
                _ => v,
            });
        }
        return cmd;
    }
}

public static class ReaderExtensions
{
    public static Guid G(this SqliteDataReader r, string col) => Guid.Parse(r.GetString(r.GetOrdinal(col)));
    public static Guid? GN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : Guid.Parse(r.GetString(i)); }
    public static string S(this SqliteDataReader r, string col) => r.GetString(r.GetOrdinal(col));
    public static string? SN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetString(i); }
    public static int I(this SqliteDataReader r, string col) => r.GetInt32(r.GetOrdinal(col));
    public static int? IN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetInt32(i); }
    public static bool B(this SqliteDataReader r, string col) => r.GetInt32(r.GetOrdinal(col)) != 0;
    public static bool? BN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetInt32(i) != 0; }
    public static double D(this SqliteDataReader r, string col) => r.GetDouble(r.GetOrdinal(col));
}
