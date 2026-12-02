using IPOOnly.Scheduler.Financials;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class ReviewedFinancialAcceptanceTests
{
    private const string Slug = "integris-medtech-limited-ipo";
    private const string Other = "tmc-transformers-india-limited-ipo";

    [Theory]
    [InlineData(Slug, Other)]
    [InlineData("unrelated-ipo", Other)]
    [InlineData(Slug, "unrelated-ipo")]
    [InlineData(Slug, null)]
    public async Task Batch_rejects_misassigned_target_before_provider_or_store_access(string slug, string? sourceId)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => FinancialBatch.RefreshAsync(
            new(Guid.NewGuid(), slug, sourceId), null!, null!, null!, default));
    }

    [PostgreSqlFact]
    public async Task Single_command_rejects_misassigned_stored_identity_before_provider_or_store_access()
    {
        var connection = Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")!;
        var schema = "reviewed_target_" + Guid.NewGuid().ToString("N");
        await using var admin = NpgsqlDataSource.Create(connection);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema }.ConnectionString);
            await using (var seed = db.CreateCommand("""
                CREATE TABLE ipos ("Id" uuid PRIMARY KEY, "Slug" text);
                CREATE TABLE "IpoSourceSnapshots" ("IpoId" uuid, "SourceName" text, "SourceRecordId" text, "SourceEndpoint" text, "CapturedAtUtc" timestamptz);
                INSERT INTO ipos VALUES ('00000000-0000-0000-0000-000000000001', 'integris-medtech-limited-ipo');
                INSERT INTO "IpoSourceSnapshots" VALUES ('00000000-0000-0000-0000-000000000001', 'Upstox',
                    'tmc-transformers-india-limited-ipo', 'ipos/tmc-transformers-india-limited-ipo', now());
                """)) await seed.ExecuteNonQueryAsync();
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Financials:Slug"] = Slug, ["Financials:Enabled"] = "true" }).Build();
            // Null provider/service/store would fail differently if the selected-target guard were absent.
            await Assert.ThrowsAsync<InvalidDataException>(() => FinancialCommand.RunAsync(db, null!, null!, null!, configuration, false, default));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Theory]
    [InlineData(FinancialCoverageStatus.Unavailable)]
    [InlineData(FinancialCoverageStatus.UnsupportedTables)]
    public async Task Strict_acceptance_rejects_empty_coverage_before_store_access(FinancialCoverageStatus status)
    {
        var result = new FinancialFetchResult([], status);
        await Assert.ThrowsAsync<InvalidDataException>(() => FinancialCommand.CompleteAsync(
            Guid.NewGuid(), Slug, result, true, false, null!, default));
        // The opt-in does not change ordinary empty/unsupported coverage retention.
        await FinancialCommand.CompleteAsync(Guid.NewGuid(), Slug, result, false, false, new FinancialStore(null!), default);
    }

    [Fact]
    public async Task Strict_acceptance_rejects_incomplete_duplicate_or_wrong_provenance_before_save()
    {
        var rows = Rows();
        var invalid = new List<IReadOnlyList<FinancialObservation>> { Array.Empty<FinancialObservation>(), rows.Take(5).ToArray(), rows.Skip(1).Append(rows[1]).ToArray() };
        foreach (var changed in new[] {
            rows[0] with { Source = "Upstox" }, rows[0] with { SourceUrl = "https://example.invalid/other.pdf" },
            rows[0] with { Basis = "standalone" }, rows[0] with { PageNumber = 340 },
            rows[0] with { PeriodEnd = new(2023, 3, 31) }, rows[0] with { Metric = "net_profit" },
            rows[0] with { Unit = "million" }, rows[0] with { Currency = "USD" }, rows[0] with { Frequency = "quarterly" }
        }) invalid.Add(rows.Skip(1).Prepend(changed).ToArray());
        foreach (var candidate in invalid)
            await Assert.ThrowsAsync<InvalidDataException>(() => FinancialCommand.CompleteAsync(Guid.NewGuid(), Slug,
                new(candidate, FinancialCoverageStatus.Populated), true, false, null!, default));
        await FinancialCommand.CompleteAsync(Guid.NewGuid(), Slug,
            new(rows, FinancialCoverageStatus.Populated), true, true, null!, default);
    }

    [Fact]
    public void Strict_acceptance_requires_the_reviewed_filing_and_target_identity()
    {
        var source = ReviewedRhpSources.FindIssuer(Slug)!;
        ReviewedRhpSources.RequireSource(Slug, Slug, source.SourceUrl);
        Assert.Throws<InvalidDataException>(() => ReviewedRhpSources.RequireSource(Slug, Other, source.SourceUrl));
        Assert.Throws<InvalidDataException>(() => ReviewedRhpSources.RequireSource(Other, Other, source.SourceUrl));
        Assert.Throws<InvalidDataException>(() => ReviewedRhpSources.RequireSource(Slug, Slug, source.Url));
        Assert.Throws<InvalidDataException>(() => ReviewedRhpSources.RequireSource(Slug, Slug, source.SourceUrl + "?other"));
    }

    private static FinancialObservation[] Rows() => Enumerable.Range(2024, 3).SelectMany(year =>
        new[] { "revenue_from_operations", "profit_after_tax" }.Select(metric => new FinancialObservation(metric,
            new(year, 3, 31), "consolidated", "yearly", metric == "profit_after_tax" ? -1 : 100,
            "INR", "crore", "RHP", "https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf",
            419, new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)))).ToArray();
}
