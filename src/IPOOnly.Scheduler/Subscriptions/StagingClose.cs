using IPOOnly.Scheduler.Financials;
using Npgsql;

namespace IPOOnly.Scheduler.Subscriptions;

internal static class StagingClose
{
    internal const string Command = "--staging-subscriptions";
    internal static DateOnly TargetDay(DateTimeOffset clock, bool manual)
    {
        var local = clock.ToOffset(Reading.India);
        // Restrict an operator recovery to the last close. No arbitrary dates or intraday validation.
        if (!manual && local.Hour is >= 9 and < 17) throw new InvalidOperationException("Outside close window.");
        return Reading.Day(local.Hour < 17 ? local.AddDays(-1) : local);
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is not [Command] || Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") != "Staging" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/main" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") is not ("schedule" or "workflow_dispatch"))
            throw new InvalidOperationException("Only the staging main workflow can run this job.");
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__IPOOnlyDatabase");
        FinancialSourceMetadata.ValidateStagingConnection(connection);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        await using var db = NpgsqlDataSource.Create(connection!);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4_000_000 };
        var day = TargetDay(DateTimeOffset.UtcNow, Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") == "workflow_dispatch");
        return await Refresh(db, http, day, Console.WriteLine, limit.Token);
    }

    internal static async Task<int> Refresh(NpgsqlDataSource db, HttpClient http, DateOnly day,
        Action<string> report, CancellationToken token)
    {
        // Use the offer window, including issues that already moved to Closed today.
        await using var select = db.CreateCommand("""
            SELECT "Id","Slug","CompanyName","MarketType",("OpenDate" AT TIME ZONE 'Asia/Kolkata')::date,
                   ("CloseDate" AT TIME ZONE 'Asia/Kolkata')::date,"LotSize"
            FROM ipos WHERE "Status" NOT IN ('Withdrawn','Listed','Draft')
              AND @day BETWEEN ("OpenDate" AT TIME ZONE 'Asia/Kolkata')::date AND ("CloseDate" AT TIME ZONE 'Asia/Kolkata')::date
            ORDER BY "Slug" LIMIT 51
            """);
        select.Parameters.AddWithValue("day", day);
        List<Offer> issues = [];
        await using (var reader = await select.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                issues.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetFieldValue<DateOnly>(4), reader.GetFieldValue<DateOnly>(5), reader.IsDBNull(6) ? null : reader.GetInt32(6)));
        }
        if (issues.Count > 50) throw new InvalidDataException("Offer bound exceeded.");
        var feed = new SubscriptionFeed(http, report);
        if (issues.Count > 0) await feed.LoadAsync(token);
        int current = 0;
        foreach (var issue in issues)
        {
            var slug = IpoSyncService.PublicSlug(issue.Slug);
            var step = "read";
            try
            {
                var reading = await feed.GetAsync(issue, day, token);
                step = "save";
                if (reading is not null) await Store(db, issue, reading, token);
                step = "verify";
                var snapshot = await Verify(db, issue, day, token);
                if (snapshot is { AfterClose: true }) current++;
                report(snapshot is null ? $"Missing {slug} day={day:yyyy-MM-dd}" :
                    $"{(snapshot.AfterClose ? "Verified" : "Delayed")} {slug} source={snapshot.Source} asOf={snapshot.AsOf:O} QIB={snapshot.Qib?.ToString() ?? "NA"} NII={snapshot.Nii} Retail={snapshot.Retail} Total={snapshot.Total}");
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                report($"Failed {slug} step={step} type={ex.GetType().Name} sqlState={(ex as PostgresException)?.SqlState}");
            }
        }
        report($"Close {day:yyyy-MM-dd} IST verified={current} eligible={issues.Count} gaps={issues.Count-current}");
        return current == issues.Count ? 0 : 1;
    }

    // A snapshot is one indivisible statement. A later ordinary Upstox import cannot replace it.
    internal static async Task Store(NpgsqlDataSource db, Offer issue, Reading sample, CancellationToken token)
    {
        if (!sample.Valid(issue, Reading.Day(sample.AsOf), DateTimeOffset.UtcNow) ||
            sample.Source is not (SubscriptionFeed.Markets or SubscriptionFeed.List)) throw new InvalidDataException();
        await using var cmd = db.CreateCommand("""
            INSERT INTO "IpoSubscriptionSnapshots"
            ("Id","IpoId","InvestorCategory","SubscriptionTimes","AvailabilityStatus","SourceName","SourceUpdatedAt","CapturedAtUtc")
            SELECT gen_random_uuid(), @id, r.category, r.times, CASE WHEN r.times IS NULL THEN 'NotApplicable' ELSE 'Available' END,
                   @source, @at, statement_timestamp()
            FROM (VALUES ('Overall',@total),('QIB',@qib),('NII',@nii),('Retail',@retail)) AS r(category,times)
            WHERE NOT EXISTS (SELECT 1 FROM "IpoSubscriptionSnapshots"
                WHERE "IpoId"=@id AND "SourceName" IN ('ipos.markets','theipolist.in') AND "SourceUpdatedAt">=@at)
            """);
        cmd.Parameters.AddWithValue("id", issue.Id);
        cmd.Parameters.AddWithValue("source", sample.Source);
        cmd.Parameters.AddWithValue("at", sample.AsOf);
        cmd.Parameters.AddWithValue("total", sample.Total);
        cmd.Parameters.AddWithValue("qib", NpgsqlTypes.NpgsqlDbType.Numeric, (object?)sample.Qib ?? DBNull.Value);
        cmd.Parameters.AddWithValue("nii", sample.Nii);
        cmd.Parameters.AddWithValue("retail", sample.Retail);
        await cmd.ExecuteNonQueryAsync(token);
    }

    private static async Task<Reading?> Verify(NpgsqlDataSource db, Offer issue, DateOnly day, CancellationToken token)
    {
        await using var cmd = db.CreateCommand("""
            SELECT "SourceName", "SourceUpdatedAt",
              max("SubscriptionTimes") FILTER (WHERE "InvestorCategory"='Overall'),
              max("SubscriptionTimes") FILTER (WHERE "InvestorCategory"='QIB'),
              max("SubscriptionTimes") FILTER (WHERE "InvestorCategory"='NII'),
              max("SubscriptionTimes") FILTER (WHERE "InvestorCategory"='Retail')
            FROM "IpoSubscriptionSnapshots"
            WHERE "IpoId"=@id AND "SourceName" IN ('ipos.markets','theipolist.in')
            GROUP BY "CapturedAtUtc","SourceName","SourceUpdatedAt"
            HAVING count(DISTINCT "InvestorCategory")=4
            ORDER BY "SourceUpdatedAt" DESC LIMIT 1
            """);
        cmd.Parameters.AddWithValue("id", issue.Id);
        await using var r = await cmd.ExecuteReaderAsync(token);
        if (!await r.ReadAsync(token)) return null;
        var value = new Reading(r.GetString(0), r.GetFieldValue<DateTimeOffset>(1), r.GetDecimal(2),
            r.IsDBNull(3) ? null : r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5));
        return value.Valid(issue, day, DateTimeOffset.UtcNow) ? value : null;
    }
}
