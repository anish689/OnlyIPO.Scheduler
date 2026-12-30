using IPOOnly.Scheduler.Persistence;
using IPOOnly.Scheduler.Upstox;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class OfferReviewTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-30T00:06:00Z");
    private static IpoRecord Map(string slug, string isin, string? date, DateTimeOffset now) =>
        new UpstoxIpoMapper().Map(new() { Id = slug, Name = "Example Chemicals", Isin = isin, IssueType = "regular", Status = "closed" },
            new() { Id = slug, Isin = isin, LotSize = 105, MaximumPrice = 142, ListingDate = date }, now);

    private static async Task Run(Func<NpgsqlDataSource,IpoRepository,Task> action)
    {
        var schema = "offer_" + Guid.NewGuid().ToString("N");
        var connection = Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connection);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
            var columns = typeof(IpoRecord).GetProperties().Select(p => $"\"{p.Name}\" " + (p.PropertyType == typeof(string) ? "text" : p.PropertyType == typeof(int?) || p.PropertyType == typeof(int) ? "integer" : p.PropertyType == typeof(decimal?) ? "numeric" : "timestamptz")).ToList();
            columns.AddRange(new[] { "LogoUrl", "OfferType", "LeadManagers", "ExchangeAnnouncementUrl", "CompanyWebsiteUrl" }.Select(n => $"\"{n}\" text"));
            columns.AddRange(new[] { "FreshIssueAmount", "OfferForSaleAmount", "RetailQuotaPercentage", "QibQuotaPercentage", "NiiQuotaPercentage", "EmployeeQuotaPercentage", "RetailSubscription", "QibSubscription", "NiiSubscription", "EmployeeSubscription" }.Select(n => $"\"{n}\" numeric"));
            await using (var setup = db.CreateCommand($"CREATE TABLE ipos (\"Id\" uuid PRIMARY KEY, {string.Join(',', columns)}, UNIQUE(\"Slug\"))")) await setup.ExecuteNonQueryAsync();
            await OfferSchema.Create(db);
            await action(db, new IpoRepository(db));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task<object?> Sql(NpgsqlDataSource db, string sql)
    {
        await using var command = db.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }

    private static async Task Check(NpgsqlDataSource db, string? date)
    {
        var value = await Sql(db, """
            SELECT coalesce(to_char(i."ListingDate" AT TIME ZONE 'UTC','YYYY-MM-DD'),'-')
            FROM ipos i JOIN "IpoTimelineEvents" t ON t."IpoId"=i."Id" AND t."EventType"='ListingDate'
            WHERE i."ListingDate" IS NOT DISTINCT FROM t."EventDate"
            AND t."AvailabilityStatus"=CASE WHEN i."ListingDate" IS NULL THEN 'NotAnnounced' ELSE 'Available' END
            """);
        Assert.Equal(date ?? "-",value);
    }

    [PostgreSqlFact]
    public async Task Sentinel_replay_in_both_orders_and_stale_observation()
    {
        foreach (var (slug, isin, sequence) in new[] {
            ("supreet-chemicals-limited-ipo","INE0LDS01021","IDDID"),
            ("supreet-chemicals-limited-ipo","INE0LDS01021","DDII"),
            ("sagar-defence-engineering-limited-ipo","INE0H1W01021","IDDI"),
            ("sagar-defence-engineering-limited-ipo","INE0H1W01021","DIDI"),
            ("krishna-buildspace-limited-ipo","INE1L6W01015","II") })
        foreach (var lag in new[] { 0, -12 })
            await Run(async (db,repo) =>
            {
                var ids = new HashSet<Guid>();
                string? expected = null;
                foreach (var symbol in sequence)
                {
                    var date = symbol == 'D' ? "2026-12-30" : null;
                    expected ??= date;
                    var input = Map(slug,isin,date,Now.AddHours(date == null ? lag : 0));
                    ids.Add(await repo.UpsertAsync(input,default));
                    await Check(db,expected);
                    Assert.Equal(1L,await Sql(db,"""SELECT count(*) FROM ipos WHERE "Status"='Closed' AND "LotSize"=105 AND "PriceBandMaximum"=142"""));
                }
                Assert.Single(ids);
            });
    }

    [PostgreSqlFact]
    public Task Ambiguous_slug_requires_explicit_offer_review_and_preserves_existing_links() => Run(async (db,repo) =>
    {
        var input = Map("original","INE0LDS01021","2026-12-30",Now);
        var id = await repo.UpsertAsync(input,default);
        var alias = input with { Slug="other", ListingDate=null };
        await Assert.ThrowsAsync<InvalidDataException>(() => repo.UpsertAsync(alias,default));
        await Sql(db,"""
            CREATE TABLE existing_links AS SELECT "Id" AS id FROM ipos;
            INSERT INTO ipo_offer_alias SELECT 'other',"Id",'synthetic reviewed offer reference 123' FROM ipos;
            """);
        Assert.Equal(id,await repo.UpsertAsync(alias,default));
        Assert.Equal(id,await Sql(db,"SELECT id FROM existing_links"));
        await Check(db,"2026-12-30");
        await Assert.ThrowsAsync<InvalidDataException>(() => repo.UpsertAsync(alias with { InstrumentIsin="INE0H1W01021" },default));
        Assert.Equal(1L,await Sql(db,"SELECT count(*) FROM ipos"));
    });

    [PostgreSqlFact]
    public Task Concurrent_aliases_and_separate_windows() => Run(async (db,repo) =>
    {
        var input = Map("first","INE0LDS01021","2026-12-30",Now) with { OpenDate=Now.AddDays(-9), CloseDate=Now.AddDays(-6) };
        var alternate = input with { Slug="other", ListingDate=null };
        var ids = await Task.WhenAll(Enumerable.Range(0,8).Select(i=>repo.UpsertAsync(i%2==0 ? input : alternate,default)));
        Assert.Single(ids.Distinct());
        await Check(db,"2026-12-30");
        var next = input with { Slug="second", OpenDate=Now.AddMonths(6), CloseDate=Now.AddMonths(6).AddDays(2), ListingDate=null };
        Assert.NotEqual(ids[0],await repo.UpsertAsync(next,default));
        Assert.Equal(2L,await Sql(db,"SELECT count(*) FROM ipos"));
        await Assert.ThrowsAsync<InvalidDataException>(() => repo.UpsertAsync(next with { Slug="first" },default));
    });

    [PostgreSqlFact]
    public Task Legacy_pair_needs_checked_evidence_and_remains_reversible() => Run(async (db,repo) =>
    {
        var first = Map("first","INE0LDS01021","2026-12-30",Now) with
            { OpenDate=Now.AddDays(-9), CloseDate=Now.AddDays(-6) };
        var id = await repo.UpsertAsync(first,default);
        var legacy = Guid.NewGuid();
        await using var duplicate = db.CreateCommand("""
            INSERT INTO ipos SELECT (jsonb_populate_record(null::ipos,to_jsonb(i) ||
                jsonb_build_object('Id',@id,'Slug','other'))).* FROM ipos i
            """);
        duplicate.Parameters.AddWithValue("id",legacy);
        await duplicate.ExecuteNonQueryAsync();
        async Task<object?> Link(string isin)
        {
            await using var command = db.CreateCommand(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"link-reviewed.sql")));
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue=id });
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue=legacy });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue=isin });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue="reviewed synthetic offer 42" });
            return await command.ExecuteScalarAsync();
        }
        Assert.Null(await Link("INE0H1W01021"));
        Assert.Equal(id,await Link("INE0LDS01021"));
        Assert.Null(await Link("INE0LDS01021"));
        Assert.Equal(id,await repo.UpsertAsync(first with { Slug="other", ListingDate=null },default));
        await Sql(db,File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"down.sql")));
        Assert.Equal(legacy,await Sql(db,"""SELECT "Id" FROM ipos WHERE "Slug"='other'"""));
    });

    [PostgreSqlFact]
    public Task Reviewed_correction_tombstone_and_transaction_rollback() => Run(async (db,repo) =>
    {
        var input = Map("original","INE0LDS01021","2026-12-30",Now);
        await repo.UpsertAsync(input,default);
        await Sql(db,"""
            INSERT INTO ipo_listing_review SELECT "Id",'2026-12-29T00:00Z','2026-12-28',false,'old' FROM ipos;
            INSERT INTO ipo_listing_review SELECT "Id",'2026-12-30T01:00Z','2027-01-04',false,'correction' FROM ipos;
            INSERT INTO ipo_listing_review SELECT "Id",'2026-12-30T02:00Z',NULL,true,'withdrawal' FROM ipos;
            """);
        await repo.UpsertAsync(input with { ListingDate=Now.AddDays(9) },default);
        await Check(db,"2026-12-30");
        var tick = input with { UpdatedAt=Now.AddHours(1), SourceUpdatedAt=Now.AddHours(1), ListingDate=null };
        await Sql(db,"""ALTER TABLE "IpoTimelineEvents" ADD CONSTRAINT fail_insert CHECK(false) NOT VALID""");
        await Assert.ThrowsAsync<PostgresException>(()=>repo.UpsertAsync(tick,default));
        await Check(db,"2026-12-30");
        await Sql(db,"""ALTER TABLE "IpoTimelineEvents" DROP CONSTRAINT fail_insert""");
        await repo.UpsertAsync(tick,default);
        await Check(db,"2027-01-04");
        await repo.UpsertAsync(tick with { UpdatedAt=Now.AddHours(2) },default);
        await repo.UpsertAsync(input,default);
        await Check(db,null);
        Assert.Equal("Withdrawn",await Sql(db,"""SELECT "Status" FROM ipos"""));
        await Sql(db,File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"down.sql")));
        await Check(db,null);
    });
}
