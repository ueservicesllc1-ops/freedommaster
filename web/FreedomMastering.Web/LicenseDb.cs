using System.Data.Common;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace FreedomMastering.Web;

public sealed record LicenseRecord(
    string LicenseKey,
    string Email,
    string Plan,
    int MaxDevices,
    string Status,
    string? StripeSessionId,
    DateTimeOffset CreatedAt);

public sealed record ActivationRecord(
    string LicenseKey,
    string MachineId,
    string MachineName,
    DateTimeOffset ActivatedAt,
    DateTimeOffset LastSeenAt);

/// <summary>
/// Dual-engine license database:
/// - Uses PostgreSQL automatically when DATABASE_URL is set (Railway / Supabase / Render).
/// - Uses local SQLite (data/licenses.db) automatically when running locally.
/// </summary>
public sealed class LicenseDb
{
    private readonly bool _isPostgres;
    private readonly string _connStr;

    public LicenseDb(string? databaseUrl)
    {
        if (!string.IsNullOrWhiteSpace(databaseUrl))
        {
            _isPostgres = true;
            _connStr = ConvertPostgresUrl(databaseUrl);
        }
        else
        {
            _isPostgres = false;
            var dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            _connStr = $"Data Source={Path.Combine(dir, "licenses.db")}";
        }
        InitSchema();
    }

    public string EngineName => _isPostgres ? "PostgreSQL" : "SQLite (local)";

    private DbConnection Open()
    {
        DbConnection conn = _isPostgres ? new NpgsqlConnection(_connStr) : new SqliteConnection(_connStr);
        conn.Open();
        return conn;
    }

    private void InitSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS licenses (
                license_key TEXT PRIMARY KEY,
                email TEXT NOT NULL,
                plan TEXT NOT NULL DEFAULT 'Pro',
                max_devices INTEGER NOT NULL DEFAULT 2,
                status TEXT NOT NULL DEFAULT 'active',
                stripe_session_id TEXT UNIQUE,
                stripe_subscription_id TEXT,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS activations (
                license_key TEXT NOT NULL,
                machine_id TEXT NOT NULL,
                machine_name TEXT NOT NULL,
                activated_at TEXT NOT NULL,
                last_seen_at TEXT NOT NULL,
                PRIMARY KEY (license_key, machine_id)
            );
            """;
        cmd.ExecuteNonQuery();
        try
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE licenses ADD COLUMN stripe_subscription_id TEXT";
            alter.ExecuteNonQuery();
        }
        catch { /* column already exists */ }
    }

    public LicenseRecord CreateOrGetByStripeSession(string email, string plan, int maxDevices, string? stripeSessionId, string? stripeSubscriptionId = null)
    {
        if (!string.IsNullOrWhiteSpace(stripeSessionId))
        {
            var existing = GetByStripeSession(stripeSessionId);
            if (existing is not null) return existing;
        }

        var key = LicenseCrypto.GenerateLicenseKey();
        var now = DateTimeOffset.UtcNow;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO licenses (license_key, email, plan, max_devices, status, stripe_session_id, stripe_subscription_id, created_at)
            VALUES (@k, @e, @p, @m, 'active', @s, @sub, @c)
            """;
        AddParam(cmd, "@k", key);
        AddParam(cmd, "@e", email.Trim().ToLowerInvariant());
        AddParam(cmd, "@p", plan);
        AddParam(cmd, "@m", maxDevices);
        AddParam(cmd, "@s", (object?)stripeSessionId ?? DBNull.Value);
        AddParam(cmd, "@sub", (object?)stripeSubscriptionId ?? DBNull.Value);
        AddParam(cmd, "@c", now.ToString("O"));
        cmd.ExecuteNonQuery();
        return new LicenseRecord(key, email.Trim().ToLowerInvariant(), plan, maxDevices, "active", stripeSessionId, now);
    }

    public void UpdateStatusBySubscription(string stripeSubscriptionId, string newStatus)
    {
        if (string.IsNullOrWhiteSpace(stripeSubscriptionId)) return;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE licenses SET status = @st WHERE stripe_subscription_id = @sub";
        AddParam(cmd, "@st", newStatus);
        AddParam(cmd, "@sub", stripeSubscriptionId);
        cmd.ExecuteNonQuery();
    }

    public LicenseRecord? GetByKey(string licenseKey)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT license_key, email, plan, max_devices, status, stripe_session_id, created_at FROM licenses WHERE UPPER(license_key) = UPPER(@k)";
        AddParam(cmd, "@k", licenseKey.Trim());
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadLicense(r) : null;
    }

    public LicenseRecord? GetByStripeSession(string stripeSessionId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT license_key, email, plan, max_devices, status, stripe_session_id, created_at FROM licenses WHERE stripe_session_id = @s";
        AddParam(cmd, "@s", stripeSessionId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadLicense(r) : null;
    }

    public List<ActivationRecord> GetActivations(string licenseKey)
    {
        var list = new List<ActivationRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT license_key, machine_id, machine_name, activated_at, last_seen_at FROM activations WHERE UPPER(license_key) = UPPER(@k) ORDER BY activated_at ASC";
        AddParam(cmd, "@k", licenseKey.Trim());
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ActivationRecord(
                r.GetString(0), r.GetString(1), r.GetString(2),
                DateTimeOffset.Parse(r.GetString(3)), DateTimeOffset.Parse(r.GetString(4))));
        }
        return list;
    }

    public void UpsertActivation(string licenseKey, string machineId, string machineName)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO activations (license_key, machine_id, machine_name, activated_at, last_seen_at)
            VALUES (@k, @m, @n, @t, @t)
            ON CONFLICT (license_key, machine_id) DO UPDATE SET machine_name = @n, last_seen_at = @t
            """;
        AddParam(cmd, "@k", licenseKey.Trim().ToUpperInvariant());
        AddParam(cmd, "@m", machineId.Trim());
        AddParam(cmd, "@n", string.IsNullOrWhiteSpace(machineName) ? "Windows PC" : machineName.Trim());
        AddParam(cmd, "@t", now);
        cmd.ExecuteNonQuery();
    }

    public bool RemoveActivation(string licenseKey, string machineId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM activations WHERE UPPER(license_key) = UPPER(@k) AND machine_id = @m";
        AddParam(cmd, "@k", licenseKey.Trim());
        AddParam(cmd, "@m", machineId.Trim());
        return cmd.ExecuteNonQuery() > 0;
    }

    private static LicenseRecord ReadLicense(DbDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5), DateTimeOffset.Parse(r.GetString(6)));

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    private static string ConvertPostgresUrl(string url)
    {
        if (!url.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return url;
        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);
        var b = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "",
            SslMode = SslMode.Prefer,
        };
        return b.ConnectionString;
    }
}
