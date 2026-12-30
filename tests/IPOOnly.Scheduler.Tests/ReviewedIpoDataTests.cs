using IPOOnly.Scheduler.DataQuality;
using IPOOnly.Scheduler.Persistence;
using IPOOnly.Scheduler.Upstox;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class ReviewedIpoDataTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-10T10:00:00Z");
    private static IpoRecord Map(string slug = "swara-baby-products-limited-ipo", string name = "Swara Baby Products Limited", decimal subscription = 1m) =>
        new UpstoxIpoMapper().Map(new() { Id = slug, Name = name, Status = "closed", IssueType = "regular", IssueSize = 800 },
            new() { Id = slug, LotSize = 135, MaximumPrice = 111, AllotmentDate = "2026-12-08", BiddingStartDate = "2026-12-02",
                BiddingEndDate = "2026-12-04", ListingDate = "2026-12-09", TotalSubscription = subscription }, Now);

    [Fact]
    public void Every_reviewed_entry_has_a_source_and_preserves_only_approved_fields()
    {
        Assert.Equal(33, ReviewedIpoData.Data.Corrections.Length);
        foreach (var c in ReviewedIpoData.Data.Corrections)
        {
            var unreviewed = new UpstoxIpoMapper().Map(new() { Id = "ordinary", Name = c.CompanyName, Status = "upcoming", IssueType = "regular" }, null, Now)
                with { Slug = c.Slug, IssueSize = 999m, OverallSubscription = 5m };
            var applied = ReviewedIpoData.Apply(unreviewed);
            Assert.Equal(c.Fields.IssueSize, applied.IssueSize);
            Assert.Equal(ReviewedIpoData.AtUtc(c.Fields.AllotmentDate!.Value), applied.AllotmentDate);
            Assert.Equal(5m, applied.OverallSubscription);
            var repeated = ReviewedIpoData.Apply(unreviewed with { OverallSubscription = 6m, UpdatedAt = Now.AddDays(1) });
            Assert.Equal(applied.IssueSize, repeated.IssueSize);
            Assert.Equal(applied.AllotmentDate, repeated.AllotmentDate);
            Assert.Equal(6m, repeated.OverallSubscription);
            Assert.NotNull(ReviewedIpoData.Snapshot(Guid.NewGuid(), repeated));
        }
    }

    [Fact]
    public void Swara_revision_and_confirmed_listing_survive_later_stale_source()
    {
        var first = Map(); var next = Map(subscription: 2m);
        Assert.Equal(631.69m, first.IssueSize);
        Assert.Equal("Listed", first.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), first.AllotmentDate);
        Assert.Equal(first.IssueSize, next.IssueSize);
        Assert.Equal(2m, next.OverallSubscription);
    }

    [Fact]
    public void Wrong_issuer_or_changed_offer_window_requires_review()
    {
        Assert.Throws<InvalidDataException>(() => Map(name: "Another issuer"));
        Assert.Throws<InvalidDataException>(() => ReviewedIpoData.Apply(Map() with { CloseDate = Now.AddDays(1) }));
    }

    [Theory]
    [InlineData(66, 2000, null, 264000)]
    [InlineData(81, 1600, 1600, 259200)]
    [InlineData(70, 2000, 4000, 280000)]
    [InlineData(42, 3000, null, 252000)]
    [InlineData(106, 1200, 2400, 254400)]
    public void Current_sme_minimum_uses_application_quantity(decimal price, int lot, int? quantity, decimal expected) =>
        Assert.Equal(expected, UpstoxIpoMapper.MinimumApplication(price, lot, quantity, "SME", Now));

    [Fact]
    public void Minimum_quantity_is_not_lot_size_and_invalid_or_unknown_values_are_not_invented()
    {
        Assert.Null(UpstoxIpoMapper.MinimumApplication(100, 1000, null, "SME", null));
        Assert.Null(UpstoxIpoMapper.MinimumApplication(50, 1000, null, "SME", Now));
        Assert.Throws<InvalidDataException>(() => UpstoxIpoMapper.MinimumApplication(100, 1000, 1500, "SME", Now));
        Assert.Equal(100000, UpstoxIpoMapper.MinimumApplication(100, 1000, 1000, "SME", Now.AddYears(-2)));
        var mapped = new UpstoxIpoMapper().Map(new() { Id = "ordinary", Name = "Ordinary", Status = "upcoming", IssueType = "regular", MaximumPrice = 100 },
            new() { MinimumQuantity = 100 }, Now);
        Assert.Null(mapped.LotSize);
        Assert.Equal(10000, mapped.MinimumInvestment);
    }

    [Fact]
    public void Calendar_status_uses_India_day_but_never_invents_a_listing()
    {
        var open = DateTimeOffset.Parse("2026-12-11T00:00:00Z"); var close = open.AddDays(4);
        Assert.Equal("Upcoming", ReviewedIpoData.ScheduledStatus(open, close, open.AddHours(-6), "Open"));
        Assert.Equal("Open", ReviewedIpoData.ScheduledStatus(open, close, open.AddMinutes(-330), "Upcoming"));
        Assert.Equal("Closed", ReviewedIpoData.ScheduledStatus(open, close, close.AddDays(10), "Open"));
        Assert.Equal("Withdrawn", ReviewedIpoData.ScheduledStatus(open, close, close, "Withdrawn"));
        Assert.Equal("Withdrawn", ReviewedIpoData.Apply(Map() with { Status = "Withdrawn" }).Status);
    }

    [Fact]
    public void Basis_date_and_confirmed_list_summary_win_over_later_settlement_and_stale_detail()
    {
        var mapped = new UpstoxIpoMapper().Map(new() { Id = "new-issuer", Name = "New issuer", Status = "listed", IssueType = "regular" },
            new() { Id = "new-issuer", Status = "closed", AllotmentStartDate = "2026-12-07", AllotmentDate = "2026-12-08" }, Now);
        Assert.Equal("Listed", mapped.Status);
        Assert.Equal(7, mapped.AllotmentDate!.Value.Day);
    }

    [PostgreSqlFact]
    public async Task Repeated_provider_writes_preserve_corrections_and_supplements_cannot_overwrite_provider_data()
    {
        var schema = "ipo_review_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
            var columns = typeof(IpoRecord).GetProperties().Select(p => $"\"{p.Name}\" " + (p.PropertyType == typeof(string) ? "text" : p.PropertyType == typeof(int?) || p.PropertyType == typeof(int) ? "integer" : p.PropertyType == typeof(decimal?) ? "numeric" : "timestamptz")).ToList();
            columns.AddRange(new[] { "LogoUrl", "OfferType", "LeadManagers", "ExchangeAnnouncementUrl", "CompanyWebsiteUrl" }.Select(n => $"\"{n}\" text"));
            columns.AddRange(new[] { "FreshIssueAmount", "OfferForSaleAmount", "RetailQuotaPercentage", "QibQuotaPercentage", "NiiQuotaPercentage", "EmployeeQuotaPercentage", "RetailSubscription", "QibSubscription", "NiiSubscription", "EmployeeSubscription" }.Select(n => $"\"{n}\" numeric"));
            await using (var setup = db.CreateCommand($"CREATE TABLE ipos (\"Id\" uuid PRIMARY KEY, {string.Join(',', columns)}, UNIQUE(\"Slug\"))")) await setup.ExecuteNonQueryAsync();
            await OfferSchema.Create(db);
            var repository = new IpoRepository(db);
            var id = await repository.UpsertAsync(Map(), CancellationToken.None);
            Assert.Equal(id, await repository.UpsertAsync(Map(subscription: 9m), CancellationToken.None));
            await using (var read = db.CreateCommand("SELECT \"IssueSize\", \"AllotmentDate\", \"Status\", \"OverallSubscription\" FROM ipos"))
            await using (var rows = await read.ExecuteReaderAsync())
            {
                Assert.True(await rows.ReadAsync()); Assert.Equal(631.69m, rows.GetDecimal(0));
                Assert.Equal(7, rows.GetDateTime(1).Day); Assert.Equal("Listed", rows.GetString(2)); Assert.Equal(9m, rows.GetDecimal(3));
            }
            // The database also prevents a later source partition from regressing a confirmed listing.
            await repository.UpsertAsync(Map() with { Status = "Closed" }, CancellationToken.None);
            await using (var read = db.CreateCommand("SELECT \"Status\" FROM ipos")) Assert.Equal("Listed", await read.ExecuteScalarAsync());
            var supplement = ReviewedIpoData.Data.Supplements.Single().ToRecord(Now);
            var supplementaryId = await repository.UpsertSupplementAsync(supplement, CancellationToken.None);
            Assert.NotNull(supplementaryId);
            Assert.Equal(supplementaryId, await repository.UpsertSupplementAsync(supplement, CancellationToken.None));
            await repository.UpsertAsync(supplement with { SourceName = "Upstox", OverallSubscription = 3m }, CancellationToken.None);
            Assert.Null(await repository.UpsertSupplementAsync(supplement, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() => repository.UpsertAsync(supplement with { Slug = "another-govindah-slug" }, CancellationToken.None));
            await using (var read = db.CreateCommand("SELECT COUNT(*) FROM ipos")) Assert.Equal(2L, await read.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE"); await drop.ExecuteNonQueryAsync();
        }
    }
}
