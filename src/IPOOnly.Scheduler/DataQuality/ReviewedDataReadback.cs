using System.Data;
using Npgsql;

namespace IPOOnly.Scheduler.DataQuality;

internal static class ReviewedDataReadback
{
    internal const string Mode = "--verify-reviewed-data";
    internal static void ValidateInvocation(string[] args, string? trigger, string? branch)
    {
        if (args.Length != 1 || args[0] != Mode || trigger != "workflow_dispatch" || branch != "refs/heads/main")
            throw new InvalidOperationException("Reviewed readback requires standalone manual main-branch acceptance.");
    }

    internal static async Task RunAsync(string? connectionString, string? environment, Action<string> report, CancellationToken token)
    {
        if (environment == "Staging") Financials.FinancialSourceMetadata.ValidateStagingConnection(connectionString);
        else if (environment == "Production") ProductionConnectionGuard.Validate(connectionString);
        else throw new InvalidOperationException("Reviewed readback environment is not supported.");
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Options = "-c default_transaction_read_only=on", Pooling = false, Enlist = false,
            Multiplexing = false, IncludeErrorDetail = false, LogParameters = false, Timeout = 10, CommandTimeout = 10
        };
        await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
        await VerifyAsync(db, report, token);
    }

    internal static async Task VerifyAsync(NpgsqlDataSource db, Action<string> report, CancellationToken token)
    {
        await using var connection = await db.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await using (var guard = new NpgsqlCommand("SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = '5s'; SET LOCAL lock_timeout = '2s';", connection, transaction))
            await guard.ExecuteNonQueryAsync(token);
        await using var query = new NpgsqlCommand("""
            SELECT i."Slug", i."CompanyName", i."IssueSize", (i."AllotmentDate" AT TIME ZONE 'UTC')::date,
                   i."Exchanges", i."Status", i."SourceName", (t."EventDate" AT TIME ZONE 'UTC')::date,
                   t."SourceName", t."SourceUpdatedAt"
            FROM ipos i LEFT JOIN "IpoTimelineEvents" t
              ON t."IpoId" = i."Id" AND t."EventType" = 'AllotmentDate'
            WHERE i."Slug" = ANY(@slugs) ORDER BY i."Slug"
            """, connection, transaction);
        query.Parameters.AddWithValue("slugs", ReviewedIpoData.Data.Corrections.Select(x => x.Slug).ToArray());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await using (var rows = await query.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                var entry = ReviewedIpoData.Find(rows.GetString(0))!;
                var fields = entry.Fields;
                if (!seen.Add(entry.Slug) || !ReviewedIpoData.SameIssuer(rows.GetString(1), entry.CompanyName)
                    || (fields.IssueSize is { } size && (rows.IsDBNull(2) || rows.GetDecimal(2) != size))
                    || (fields.AllotmentDate is { } date && (rows.IsDBNull(3) || rows.GetFieldValue<DateOnly>(3) != date
                        || rows.IsDBNull(7) || rows.GetFieldValue<DateOnly>(7) != date))
                    || (fields.Exchanges is { } exchanges && rows.GetInt32(4) != exchanges)
                    || (fields.ConfirmedListingDate.HasValue && rows.GetString(5) is not ("Listed" or "Withdrawn"))
                    || rows.GetString(6) != "Upstox + reviewed public sources"
                    || rows.IsDBNull(8) || rows.GetString(8) != rows.GetString(6)
                    || rows.IsDBNull(9) || rows.GetDateTime(9) != entry.ReviewedAtUtc.UtcDateTime)
                    throw new InvalidDataException("Reviewed catalogue readback mismatch.");
            }
        }
        if (seen.Count != ReviewedIpoData.Data.Corrections.Length)
            throw new InvalidDataException("Reviewed catalogue readback row count mismatch.");
        await transaction.CommitAsync(token);
        report($"Reviewed catalogue readback verified: {seen.Count} issuers; basis dates, detail timelines, issue sizes, exchange overrides, listing guards and provenance matched ledger {ReviewedIpoData.Data.Version}.");
    }
}
