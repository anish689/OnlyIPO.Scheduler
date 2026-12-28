using IPOOnly.Scheduler.Persistence;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class EquityImportTests
{
    [PostgreSqlFact]
    public async Task Closed_import_excludes_only_the_known_trust_conversion_without_enabling_issuer_isolation()
    {
        // An unclassified equity issue after the trust must still fail the partition.
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE"))
            { MaxPoolSize = 1, NoResetOnClose = true };
        await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
        await using (var setup = db.CreateCommand("""
            CREATE TEMP TABLE "IpoSourceSnapshots" (
                "Id" uuid, "IpoId" uuid, "SourceName" text, "SourceRecordId" text,
                "SourceEndpoint" text, "SourceStatus" text, "PayloadJson" jsonb,
                "PayloadHash" text, "CapturedAtUtc" timestamptz, "SourceUpdatedAt" timestamptz,
                UNIQUE ("SourceName", "SourceRecordId", "SourceEndpoint", "PayloadHash"));
            """))
            await setup.ExecuteNonQueryAsync();

        var client = new ClosedOffers();
        var service = new IpoSyncService(client, new UpstoxIpoMapper(), new IpoRepository(db),
            null!, null!, Options.Create(new SchedulerOptions { Statuses = ["closed"], IsolateIssuerFailures = false }),
            NullLogger<IpoSyncService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncAsync(CancellationToken.None));
        Assert.Equal(["another-trust-ipo"], client.DetailRequests);
    }

    private sealed class ClosedOffers : IUpstoxIpoClient
    {
        public List<string> DetailRequests { get; } = [];

        public Task<UpstoxApiResponse<UpstoxListResponse>> GetIpoPageAsync(
            string status, int pageNumber, int pageSize, CancellationToken cancellationToken)
        {
            Assert.Equal("closed", status);
            var page = new UpstoxListResponse { Data = [new() { Id = "ndr-invit-trust-ipo" }, new() { Id = "another-trust-ipo" }] };
            return Task.FromResult(new UpstoxApiResponse<UpstoxListResponse>(page, "{}", "closed"));
        }

        public Task<UpstoxApiResponse<UpstoxDetailResponse>> GetIpoDetailAsync(string id, CancellationToken cancellationToken)
        {
            DetailRequests.Add(id);
            return Task.FromResult(new UpstoxApiResponse<UpstoxDetailResponse>(new() { Data = new() }, "{}", id));
        }
    }
}
