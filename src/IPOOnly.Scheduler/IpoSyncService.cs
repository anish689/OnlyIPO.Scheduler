using IPOOnly.Scheduler.Persistence;
using IPOOnly.Scheduler.DataQuality;
using IPOOnly.Scheduler.Documents;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace IPOOnly.Scheduler;

public sealed class IpoSyncService(
    IUpstoxIpoClient client,
    UpstoxIpoMapper mapper,
    IpoRepository repository,
    IpoDocumentEnrichmentService documentEnrichmentService,
    Financials.FinancialEnrichmentService financialEnrichmentService,
    IOptions<SchedulerOptions> options,
    ILogger<IpoSyncService> logger)
{
    public async Task<IpoSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var fetched = 0;
        var upserted = 0;

        foreach (var status in options.Value.Statuses.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pageNumber = 1;
            var hasNextPage = true;

            while (hasNextPage)
            {
                var page = await client.GetIpoPageAsync(status, pageNumber, options.Value.PageSize, cancellationToken);
                await repository.UpsertSourceSnapshotAsync(
                    SourceSnapshot(
                        ipoId: null,
                        sourceRecordId: $"{status}:page:{pageNumber}",
                        sourceEndpoint: page.SourceEndpoint,
                        rawJson: page.RawJson,
                        fetchedAtUtc: fetchedAt),
                    cancellationToken);

                var summaries = page.Payload.Data ?? [];

                foreach (var summary in summaries.Where(x => !string.IsNullOrWhiteSpace(x.Id)))
                {
                    var detail = await client.GetIpoDetailAsync(summary.Id, cancellationToken);
                    var record = mapper.Map(summary, detail.Payload.Data, fetchedAt);

                    var ipoId = await repository.UpsertAsync(record, cancellationToken);
                    await repository.UpsertSourceSnapshotAsync(
                        SourceSnapshot(
                            ipoId,
                            summary.Id,
                            detail.SourceEndpoint,
                            detail.RawJson,
                            fetchedAt),
                        cancellationToken);
                    var reviewed = ReviewedIpoData.Snapshot(ipoId, record);
                    if (reviewed is not null)
                    {
                        await repository.UpsertSourceSnapshotAsync(reviewed, cancellationToken);
                        logger.LogInformation("Reviewed IPO fields applied for {Slug}; ledger {Version}.", record.Slug, ReviewedIpoData.Data.Version);
                    }
                    await repository.ReplaceTimelineEventsAsync(ipoId, mapper.MapTimeline(record, fetchedAt), cancellationToken);
                    var documents = mapper.MapDocuments(record, fetchedAt);
                    await repository.ReplaceDocumentsAsync(ipoId, documents, cancellationToken);
                    await documentEnrichmentService.EnrichAsync(ipoId, documents, fetchedAt, cancellationToken);
                    await financialEnrichmentService.EnrichAsync(ipoId, summary, detail.Payload.Data, cancellationToken);
                    await repository.InsertSubscriptionSnapshotsAsync(
                        ipoId,
                        mapper.MapSubscriptionSnapshots(record, fetchedAt),
                        cancellationToken);
                    fetched++;
                    upserted++;
                }

                hasNextPage = page.Payload.MetaData?.Page is { } metadata
                    && pageNumber < metadata.TotalPages
                    && summaries.Count > 0;
                pageNumber++;
            }
        }

        // Fill reviewed catalogue omissions without manufacturing an Upstox identity or replacing a provider record.
        foreach (var supplement in ReviewedIpoData.Data.Supplements.Where(x => x.ReviewedAtUtc <= fetchedAt))
        {
            var record = supplement.ToRecord(fetchedAt);
            if (!options.Value.Statuses.Contains(record.Status, StringComparer.OrdinalIgnoreCase)) continue;
            var id = await repository.UpsertSupplementAsync(record, cancellationToken);
            if (id is null) continue;
            await repository.ReplaceTimelineEventsAsync(id.Value, mapper.MapTimeline(record, fetchedAt)
                .Select(x => x with { SourceName = record.SourceName, SourceUpdatedAt = supplement.ReviewedAtUtc }).ToArray(), cancellationToken);
            await repository.ReplaceDocumentsAsync(id.Value, mapper.MapDocuments(record, fetchedAt)
                .Select(x => x with { SourceName = record.SourceName, SourceUpdatedAt = supplement.ReviewedAtUtc }).ToArray(), cancellationToken);
            var payload = System.Text.Json.JsonSerializer.Serialize(supplement, ReviewedIpoData.Json);
            await repository.UpsertSourceSnapshotAsync(new(id.Value, "ReviewedPublicSources", record.Slug,
                $"reviewed-supplement/{ReviewedIpoData.Data.Version}", "Reviewed", payload,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))), fetchedAt, supplement.ReviewedAtUtc), cancellationToken);
            upserted++;
            logger.LogInformation("Reviewed catalogue supplement applied for {Slug}; ledger {Version}.", record.Slug, ReviewedIpoData.Data.Version);
        }

        logger.LogInformation("IPO sync complete. Fetched {FetchedCount}, upserted {UpsertedCount}.", fetched, upserted);
        return new IpoSyncResult(fetched, upserted);
    }

    private static IpoSourceSnapshotRecord SourceSnapshot(
        Guid? ipoId,
        string sourceRecordId,
        string sourceEndpoint,
        string rawJson,
        DateTimeOffset fetchedAtUtc)
    {
        return new IpoSourceSnapshotRecord(
            ipoId,
            "Upstox",
            sourceRecordId,
            sourceEndpoint,
            "Fetched",
            rawJson,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawJson))),
            fetchedAtUtc,
            fetchedAtUtc);
    }
}

public sealed record IpoSyncResult(int FetchedCount, int UpsertedCount);
