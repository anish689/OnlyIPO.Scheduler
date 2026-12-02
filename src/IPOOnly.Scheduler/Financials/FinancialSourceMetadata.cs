using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace IPOOnly.Scheduler.Financials;

// No provider clients, raw snapshot serialization, configurable SQL or issuer inputs.
public static class FinancialSourceMetadata
{
    public const string Mode = "--financial-source-metadata";
    private static readonly Dictionary<string, string[]> Issuers = new(StringComparer.Ordinal)
    {
        ["integris-medtech-limited-ipo"] = ["Integris Medtech Limited", "Integris Medtech IPO", "Integris Medtech"],
        ["tmc-transformers-india-limited-ipo"] = ["TMC Transformers (India) Limited", "TMC Transformers (India) IPO", "TMC Transformers India Limited", "TMC Transformers India IPO"],
        ["travelstack-tech-limited-ipo"] = ["Travelstack Tech Limited", "Travelstack Tech IPO", "Travelstack Tech"]
    };

    public static void ValidateInvocation(string[] args, string? environment)
    {
        if (args.Length != 1 || args[0] != Mode || environment != "Staging")
            throw new InvalidOperationException("Source metadata requires the standalone staging diagnostic mode.");
    }

    public static void ValidateStagingConnection(string? connectionString)
    {
        NpgsqlConnectionStringBuilder settings;
        try { settings = new NpgsqlConnectionStringBuilder(connectionString); }
        catch (ArgumentException) { throw new InvalidOperationException("Invalid diagnostic database configuration."); }

        // Documented staging session-pooler identity; never accept a caller-selected target or CA.
        if (settings.Host != "aws-0-ap-southeast-1.pooler.supabase.com" || settings.Port != 5432
            || settings.Database != "postgres" || settings.Username != "onlyipo_scheduler.khkmdkyepgktwuqhvqwt"
            || string.IsNullOrWhiteSpace(settings.Password) || settings.SslMode != SslMode.VerifyFull
            || settings.RootCertificate != "/tmp/onlyipo-supabase-ca.crt")
            throw new InvalidOperationException("Diagnostic staging identity or verified TLS configuration is invalid.");
    }

    public static Task<int> RunAsync(string? connectionString, Action<string> report, CancellationToken token)
    {
        ValidateStagingConnection(connectionString);
        return ReadAndReportAsync(connectionString!, report, token);
    }

    // Test assembly can exercise the same read-only query with a disposable local database.
    // The CLI always enters through RunAsync's staging/TLS guard; there is no runtime override.
    internal static async Task<int> ReadAndReportAsync(string connectionString, Action<string> report, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("Diagnostic database configuration is required.");
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            // Enforce read-only at connection startup AND inside the explicit transaction.
            Options = "-c default_transaction_read_only=on", Pooling = false, Enlist = false,
            Multiplexing = false, IncludeErrorDetail = false, LogParameters = false,
            Timeout = 15, CommandTimeout = 20, ApplicationName = "YourIPO source metadata"
        };
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        var rows = await ReadAsync(connection, token);
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        foreach (var row in rows) report(JsonSerializer.Serialize(row, json));
        return rows.Count == 3 && rows.All(row => row.EvidenceState == "review_required") ? 0 : 1;
    }

    private static async Task<List<SourceMetadataEvidence>> ReadAsync(NpgsqlConnection connection, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await using (var guard = new NpgsqlCommand("""
            SET TRANSACTION READ ONLY;
            SET LOCAL statement_timeout = '15s';
            SET LOCAL lock_timeout = '2s';
            SET LOCAL TIME ZONE 'UTC';
            """, connection, transaction)) await guard.ExecuteNonQueryAsync(token);

        // Project only bounded identity/RHP fields; raw JSON never leaves PostgreSQL.
        await using var query = new NpgsqlCommand("""
            WITH targets(slug) AS (
                VALUES ('integris-medtech-limited-ipo'), ('tmc-transformers-india-limited-ipo'),
                       ('travelstack-tech-limited-ipo')
            )
            SELECT t.slug, i."Id" IS NOT NULL, s."CapturedAtUtc",
                   CASE WHEN octet_length(s."SourceRecordId") <= 256 THEN s."SourceRecordId" END,
                   CASE WHEN octet_length(s.data->>'id') <= 256 THEN s.data->>'id' END,
                   CASE WHEN octet_length(s.data->>'name') <= 256 THEN s.data->>'name' END,
                   CASE WHEN octet_length(s.data->>'rhp_url') <= 8192 THEN s.data->>'rhp_url' END,
                   coalesce(octet_length(s.data->>'rhp_url') > 8192, false)
            FROM targets t
            LEFT JOIN public.ipos i ON i."Slug" = t.slug
            LEFT JOIN LATERAL (
                SELECT "SourceRecordId", "CapturedAtUtc", "PayloadJson"::jsonb->'data' AS data
                FROM public."IpoSourceSnapshots"
                WHERE "IpoId" = i."Id" AND "SourceName" = 'Upstox'
                  AND "SourceEndpoint" = 'ipos/' || "SourceRecordId"
                  AND "SourceRecordId" NOT LIKE 'market:%'
                ORDER BY "CapturedAtUtc" DESC, "Id" DESC
                LIMIT 1
            ) s ON true
            ORDER BY t.slug
            """, connection, transaction);
        var rows = new List<SourceMetadataEvidence>();
        await using (var reader = await query.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                if (rows.Count == 3) throw new InvalidDataException("Diagnostic target cardinality is invalid.");
                string? Value(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
                rows.Add(Describe(reader.GetString(0), reader.GetBoolean(1),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                    Value(3), Value(4), Value(5), Value(6), reader.GetBoolean(7)));
            }
        }
        await transaction.RollbackAsync(token);
        return rows;
    }

    public static SourceMetadataEvidence Describe(string slug, bool ipoExists, DateTimeOffset? capturedAt,
        string? sourceId, string? detailId, string? issuerName, string? sourceUrl, bool oversized = false)
    {
        if (!Issuers.TryGetValue(slug, out var names)) throw new InvalidDataException("Unknown diagnostic issuer.");
        // Identity labels are fixed, never echoed from upstream/provider-controlled fields.
        var identityMatches = sourceId == slug && detailId == sourceId
            && names.Contains(issuerName?.Trim(), StringComparer.OrdinalIgnoreCase);
        var hash = !oversized && sourceUrl is not null && Encoding.UTF8.GetByteCount(sourceUrl) <= 8192
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceUrl))).ToLowerInvariant() : null;
        var state = !ipoExists ? "missing_ipo" : capturedAt is null ? "missing_detail_snapshot"
            : !identityMatches ? "identity_mismatch" : oversized || (sourceUrl is not null && hash is null) ? "url_oversized"
            : string.IsNullOrWhiteSpace(sourceUrl) ? "missing_rhp_url" : "url_withheld";
        string? host = null, path = null, kind = null;
        if (ipoExists && capturedAt is not null && identityMatches && !oversized && hash is not null
            && PublicDocument(sourceUrl!, out var publicHost, out var publicPath, out var publicKind))
        {
            host = publicHost; path = publicPath; kind = publicKind; state = "review_required";
        }
        return new(slug, names[0], capturedAt?.ToUniversalTime(), state, hash, host, path, kind);
    }

    private static bool PublicDocument(string value, out string? host, out string? path, out string? kind)
    {
        host = path = kind = null;
        if (!value.StartsWith("https://", StringComparison.Ordinal) || value.Length > 2048
            || value.Any(char.IsControl) || value != value.Trim() || value.IndexOfAny(['?', '#', '@', '\\']) >= 0
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
        // Only public filing/document directories supported by existing source evidence.
        // No arbitrary host/path, authentication route, encoded delimiter or traversal.
        var rawPath = value["https://".Length..];
        var slash = rawPath.IndexOf('/');
        if (slash < 0) return false;
        rawPath = rawPath[slash..];
        if (rawPath.Contains("/./", StringComparison.Ordinal) || rawPath.Contains("/../", StringComparison.Ordinal)
            || Regex.IsMatch(rawPath, @"%(?!(?:20|28|29))", RegexOptions.CultureInvariant)) return false;
        var decoded = Uri.UnescapeDataString(rawPath);
        const string month = "(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)-20[0-9]{2}";
        var filing = uri.Host == "www.sebi.gov.in" && Regex.IsMatch(decoded,
            "^/filings/public-issues/" + month + @"/[a-z0-9-]+_[0-9]+\.html$", RegexOptions.CultureInvariant);
        var pdf = (uri.Host == "www.sebi.gov.in" && Regex.IsMatch(decoded,
                "^/sebi_data/(?:attachdocs|commondocs)/" + month + @"/[A-Za-z0-9._() -]+\.[pP][dD][fF]$", RegexOptions.CultureInvariant))
            || (uri.Host == "assets.upstox.com" && Regex.IsMatch(decoded,
                @"^/ipo/documents/(?:rhp|drhp)/[A-Za-z0-9._() -]+\.[pP][dD][fF]$", RegexOptions.CultureInvariant));
        if (!filing && !pdf) return false;
        host = uri.Host; path = uri.AbsolutePath; kind = filing ? "sebi_filing_page" : "pdf_candidate";
        return true;
    }
}

public sealed record SourceMetadataEvidence(string Slug, string Issuer, DateTimeOffset? SnapshotCapturedAtUtc,
    string EvidenceState, string? SourceUrlSha256, string? PublicHost, string? PublicPath, string? PathKind);
