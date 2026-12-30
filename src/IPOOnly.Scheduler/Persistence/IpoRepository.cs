using Npgsql;
using IPOOnly.Scheduler.DataQuality;

namespace IPOOnly.Scheduler.Persistence;

public sealed partial class IpoRepository(NpgsqlDataSource dataSource)
{
    internal async Task<string?> MatchingBoardAsync(string slug, string name, CancellationToken token)
    {
        await using var command = dataSource.CreateCommand("""SELECT "CompanyName", "MarketType" FROM ipos WHERE "Slug" = @slug""");
        command.Parameters.AddWithValue("slug", slug);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token) || !ReviewedIpoData.SameIssuer(name, reader.GetString(0))) return null;
        var board = reader.GetString(1);
        return board is "SME" or "Mainboard" ? board : null;
    }

    public async Task<Guid> UpsertAsync(IpoRecord ipo, CancellationToken cancellationToken)
    {
        // A newly supplied provider slug must be reconciled before it can duplicate a reviewed issuer.
        if (ReviewedIpoData.Data.Supplements.Any(x => x.Slug != ipo.Slug && ReviewedIpoData.SameIssuer(x.CompanyName, ipo.CompanyName)))
            throw new InvalidDataException("Provider identity conflicts with a reviewed IPO supplement; review required.");
        return await ReconcileAsync(ReviewedIpoData.Apply(ipo), false, cancellationToken)
            ?? throw new InvalidOperationException("IPO upsert did not return an id.");
    }

    internal async Task<Guid?> UpsertSupplementAsync(IpoRecord ipo, CancellationToken cancellationToken)
    {
        // Reject a different slug for the same issuer rather than publishing duplicate IPOs.
        await using var identity = dataSource.CreateCommand("SELECT \"Slug\" FROM ipos WHERE lower(\"CompanyName\") LIKE @Name AND \"Slug\" <> @Slug LIMIT 1");
        Add(identity, "Name", ipo.CompanyName.ToLowerInvariant() + "%");
        Add(identity, "Slug", ipo.Slug);
        if (await identity.ExecuteScalarAsync(cancellationToken) is not null)
            throw new InvalidDataException("Reviewed catalogue supplement has a conflicting provider identity; review required.");
        return await ReconcileAsync(ipo, true, cancellationToken);
    }

    private async Task<Guid?> UpsertCoreAsync(NpgsqlConnection connection, IpoRecord ipo, bool supplemental, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO ipos (
                "Id", "Slug", "CompanyName", "LogoUrl", "Description", "Status", "MarketType", "Exchanges",
                "OfferType", "IssueSize", "FreshIssueAmount", "OfferForSaleAmount", "PriceBandMinimum",
                "PriceBandMaximum", "LotSize", "MinimumInvestment", "FaceValue", "OpenDate", "CloseDate",
                "AllotmentDate", "RefundDate", "DematCreditDate", "ListingDate", "Registrar", "LeadManagers",
                "RetailQuotaPercentage", "QibQuotaPercentage", "NiiQuotaPercentage", "EmployeeQuotaPercentage",
                "RetailSubscription", "QibSubscription", "NiiSubscription", "EmployeeSubscription",
                "OverallSubscription", "DrhpDocumentUrl", "RhpDocumentUrl", "ExchangeAnnouncementUrl",
                "CompanyWebsiteUrl", "SourceName", "SourceUrl", "SourceUpdatedAt", "CreatedAt", "UpdatedAt")
            VALUES (
                @Id, @Slug, @CompanyName, NULL, @Description, @Status, @MarketType, @Exchanges,
                NULL, @IssueSize, NULL, NULL, @PriceBandMinimum,
                @PriceBandMaximum, @LotSize, @MinimumInvestment, @FaceValue, @OpenDate, @CloseDate,
                @AllotmentDate, @RefundDate, @DematCreditDate, @ListingDate, @Registrar, NULL,
                NULL, NULL, NULL, NULL,
                NULL, NULL, NULL, NULL,
                @OverallSubscription, @DrhpDocumentUrl, @RhpDocumentUrl, NULL,
                NULL, @SourceName, @SourceUrl, @SourceUpdatedAt, @CreatedAt, @UpdatedAt)
            ON CONFLICT ("Slug") DO UPDATE SET
                "CompanyName" = EXCLUDED."CompanyName",
                "Description" = EXCLUDED."Description",
                "Status" = CASE WHEN ipos."Status" = 'Listed' AND EXCLUDED."Status" IN ('Upcoming', 'Open', 'Closed')
                    THEN 'Listed' ELSE EXCLUDED."Status" END,
                "MarketType" = EXCLUDED."MarketType",
                "Exchanges" = EXCLUDED."Exchanges",
                "IssueSize" = EXCLUDED."IssueSize",
                "PriceBandMinimum" = EXCLUDED."PriceBandMinimum",
                "PriceBandMaximum" = EXCLUDED."PriceBandMaximum",
                "LotSize" = EXCLUDED."LotSize",
                "MinimumInvestment" = EXCLUDED."MinimumInvestment",
                "FaceValue" = EXCLUDED."FaceValue",
                "OpenDate" = EXCLUDED."OpenDate",
                "CloseDate" = EXCLUDED."CloseDate",
                "AllotmentDate" = EXCLUDED."AllotmentDate",
                "RefundDate" = EXCLUDED."RefundDate",
                "DematCreditDate" = EXCLUDED."DematCreditDate",
                "ListingDate" = EXCLUDED."ListingDate",
                "Registrar" = EXCLUDED."Registrar",
                "OverallSubscription" = EXCLUDED."OverallSubscription",
                "DrhpDocumentUrl" = EXCLUDED."DrhpDocumentUrl",
                "RhpDocumentUrl" = EXCLUDED."RhpDocumentUrl",
                "SourceName" = EXCLUDED."SourceName",
                "SourceUrl" = EXCLUDED."SourceUrl",
                "SourceUpdatedAt" = EXCLUDED."SourceUpdatedAt",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE NOT @Supplemental OR ipos."SourceName" = 'Reviewed public sources'
            RETURNING "Id";
            """;

        await using var command = new NpgsqlCommand(sql, connection);
        var id = Guid.NewGuid();
        Add(command, "Supplemental", supplemental);
        Add(command, "Id", id);
        Add(command, "Slug", ipo.Slug);
        Add(command, "CompanyName", ipo.CompanyName);
        Add(command, "Description", ipo.Description);
        Add(command, "Status", ipo.Status);
        Add(command, "MarketType", ipo.MarketType);
        Add(command, "Exchanges", ipo.Exchanges);
        Add(command, "IssueSize", ipo.IssueSize);
        Add(command, "PriceBandMinimum", ipo.PriceBandMinimum);
        Add(command, "PriceBandMaximum", ipo.PriceBandMaximum);
        Add(command, "LotSize", ipo.LotSize);
        Add(command, "MinimumInvestment", ipo.MinimumInvestment);
        Add(command, "FaceValue", ipo.FaceValue);
        Add(command, "OpenDate", ipo.OpenDate);
        Add(command, "CloseDate", ipo.CloseDate);
        Add(command, "AllotmentDate", ipo.AllotmentDate);
        Add(command, "RefundDate", ipo.RefundDate);
        Add(command, "DematCreditDate", ipo.DematCreditDate);
        Add(command, "ListingDate", ipo.ListingDate);
        Add(command, "Registrar", ipo.Registrar);
        Add(command, "OverallSubscription", ipo.OverallSubscription);
        Add(command, "DrhpDocumentUrl", ipo.DrhpDocumentUrl);
        Add(command, "RhpDocumentUrl", ipo.RhpDocumentUrl);
        Add(command, "SourceName", ipo.SourceName);
        Add(command, "SourceUrl", ipo.SourceUrl);
        Add(command, "SourceUpdatedAt", ipo.SourceUpdatedAt);
        Add(command, "CreatedAt", ipo.CreatedAt);
        Add(command, "UpdatedAt", ipo.UpdatedAt);

        return await command.ExecuteScalarAsync(cancellationToken) is Guid saved ? saved : null;
    }

    private static async Task ReplaceTimelineEventsAsync(NpgsqlConnection connection,
        Guid ipoId,
        IReadOnlyList<IpoTimelineEventRecord> events,
        CancellationToken cancellationToken)
    {
        const string deleteSql = """DELETE FROM "IpoTimelineEvents" WHERE "IpoId" = @IpoId;""";
        await using (var deleteCommand = new NpgsqlCommand(deleteSql, connection))
        {
            Add(deleteCommand, "IpoId", ipoId);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertSql = """
            INSERT INTO "IpoTimelineEvents" (
                "Id", "IpoId", "EventType", "Label", "EventDate", "AvailabilityStatus",
                "SourceName", "SourceUpdatedAt", "CreatedAtUtc", "UpdatedAtUtc")
            VALUES (
                @Id, @IpoId, @EventType, @Label, @EventDate, @AvailabilityStatus,
                @SourceName, @SourceUpdatedAt, @CreatedAtUtc, @UpdatedAtUtc);
            """;

        foreach (var item in events)
        {
            await using var command = new NpgsqlCommand(insertSql, connection);
            Add(command, "Id", Guid.NewGuid());
            Add(command, "IpoId", ipoId);
            Add(command, "EventType", item.EventType);
            Add(command, "Label", item.Label);
            Add(command, "EventDate", item.EventDate);
            Add(command, "AvailabilityStatus", item.AvailabilityStatus);
            Add(command, "SourceName", item.SourceName);
            Add(command, "SourceUpdatedAt", item.SourceUpdatedAt);
            Add(command, "CreatedAtUtc", item.CreatedAtUtc);
            Add(command, "UpdatedAtUtc", item.UpdatedAtUtc);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task ReplaceDocumentsAsync(
        Guid ipoId,
        IReadOnlyList<IpoDocumentRecord> documents,
        CancellationToken cancellationToken)
    {
        const string deleteSql = """DELETE FROM "IpoDocuments" WHERE "IpoId" = @IpoId;""";
        await using (var deleteCommand = dataSource.CreateCommand(deleteSql))
        {
            Add(deleteCommand, "IpoId", ipoId);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertSql = """
            INSERT INTO "IpoDocuments" (
                "Id", "IpoId", "DocumentType", "Label", "Url", "SourceName",
                "SourceUpdatedAt", "CreatedAtUtc", "UpdatedAtUtc")
            VALUES (
                @Id, @IpoId, @DocumentType, @Label, @Url, @SourceName,
                @SourceUpdatedAt, @CreatedAtUtc, @UpdatedAtUtc);
            """;

        foreach (var item in documents)
        {
            await using var command = dataSource.CreateCommand(insertSql);
            Add(command, "Id", Guid.NewGuid());
            Add(command, "IpoId", ipoId);
            Add(command, "DocumentType", item.DocumentType);
            Add(command, "Label", item.Label);
            Add(command, "Url", item.Url);
            Add(command, "SourceName", item.SourceName);
            Add(command, "SourceUpdatedAt", item.SourceUpdatedAt);
            Add(command, "CreatedAtUtc", item.CreatedAtUtc);
            Add(command, "UpdatedAtUtc", item.UpdatedAtUtc);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task ReplaceDocumentFactsAsync(
        Guid ipoId,
        string sourceDocumentType,
        IReadOnlyList<IpoDocumentFactRecord> facts,
        CancellationToken cancellationToken)
    {
        const string deleteSql = """
            DELETE FROM "IpoDocumentFacts"
            WHERE "IpoId" = @IpoId AND "SourceDocumentType" = @SourceDocumentType;
            """;
        await using (var deleteCommand = dataSource.CreateCommand(deleteSql))
        {
            Add(deleteCommand, "IpoId", ipoId);
            Add(deleteCommand, "SourceDocumentType", sourceDocumentType);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertSql = """
            INSERT INTO "IpoDocumentFacts" (
                "Id", "IpoId", "FactGroup", "FactKey", "Label", "Value", "Unit",
                "SourceDocumentType", "SourceDocumentUrl", "PageNumber", "ConfidenceScore",
                "ValidationStatus", "ExtractionMethod", "ExtractedAtUtc", "CreatedAtUtc", "UpdatedAtUtc")
            VALUES (
                @Id, @IpoId, @FactGroup, @FactKey, @Label, @Value, @Unit,
                @SourceDocumentType, @SourceDocumentUrl, @PageNumber, @ConfidenceScore,
                @ValidationStatus, @ExtractionMethod, @ExtractedAtUtc, @CreatedAtUtc, @UpdatedAtUtc)
            ON CONFLICT ("IpoId", "FactGroup", "FactKey", "SourceDocumentType") DO UPDATE SET
                "Label" = EXCLUDED."Label",
                "Value" = EXCLUDED."Value",
                "Unit" = EXCLUDED."Unit",
                "SourceDocumentUrl" = EXCLUDED."SourceDocumentUrl",
                "PageNumber" = EXCLUDED."PageNumber",
                "ConfidenceScore" = EXCLUDED."ConfidenceScore",
                "ValidationStatus" = EXCLUDED."ValidationStatus",
                "ExtractionMethod" = EXCLUDED."ExtractionMethod",
                "ExtractedAtUtc" = EXCLUDED."ExtractedAtUtc",
                "UpdatedAtUtc" = EXCLUDED."UpdatedAtUtc";
            """;

        foreach (var item in facts)
        {
            await using var command = dataSource.CreateCommand(insertSql);
            Add(command, "Id", Guid.NewGuid());
            Add(command, "IpoId", ipoId);
            Add(command, "FactGroup", item.FactGroup);
            Add(command, "FactKey", item.FactKey);
            Add(command, "Label", item.Label);
            Add(command, "Value", item.Value);
            Add(command, "Unit", item.Unit);
            Add(command, "SourceDocumentType", item.SourceDocumentType);
            Add(command, "SourceDocumentUrl", item.SourceDocumentUrl);
            Add(command, "PageNumber", item.PageNumber);
            Add(command, "ConfidenceScore", item.ConfidenceScore);
            Add(command, "ValidationStatus", item.ValidationStatus);
            Add(command, "ExtractionMethod", item.ExtractionMethod);
            Add(command, "ExtractedAtUtc", item.ExtractedAtUtc);
            Add(command, "CreatedAtUtc", item.CreatedAtUtc);
            Add(command, "UpdatedAtUtc", item.UpdatedAtUtc);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task InsertSubscriptionSnapshotsAsync(
        Guid ipoId,
        IReadOnlyList<IpoSubscriptionSnapshotRecord> snapshots,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO "IpoSubscriptionSnapshots" (
                "Id", "IpoId", "InvestorCategory", "SubscriptionTimes", "AvailabilityStatus",
                "SourceName", "SourceUpdatedAt", "CapturedAtUtc")
            VALUES (
                @Id, @IpoId, @InvestorCategory, @SubscriptionTimes, @AvailabilityStatus,
                @SourceName, @SourceUpdatedAt, @CapturedAtUtc)
            ON CONFLICT ("IpoId", "InvestorCategory", "CapturedAtUtc") DO UPDATE SET
                "SubscriptionTimes" = EXCLUDED."SubscriptionTimes",
                "AvailabilityStatus" = EXCLUDED."AvailabilityStatus",
                "SourceName" = EXCLUDED."SourceName",
                "SourceUpdatedAt" = EXCLUDED."SourceUpdatedAt";
            """;

        foreach (var item in snapshots)
        {
            await using var command = dataSource.CreateCommand(sql);
            Add(command, "Id", Guid.NewGuid());
            Add(command, "IpoId", ipoId);
            Add(command, "InvestorCategory", item.InvestorCategory);
            Add(command, "SubscriptionTimes", item.SubscriptionTimes);
            Add(command, "AvailabilityStatus", item.AvailabilityStatus);
            Add(command, "SourceName", item.SourceName);
            Add(command, "SourceUpdatedAt", item.SourceUpdatedAt);
            Add(command, "CapturedAtUtc", item.CapturedAtUtc);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task UpsertSourceSnapshotAsync(IpoSourceSnapshotRecord snapshot, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO "IpoSourceSnapshots" (
                "Id", "IpoId", "SourceName", "SourceRecordId", "SourceEndpoint", "SourceStatus",
                "PayloadJson", "PayloadHash", "CapturedAtUtc", "SourceUpdatedAt")
            VALUES (
                @Id, @IpoId, @SourceName, @SourceRecordId, @SourceEndpoint, @SourceStatus,
                CAST(@PayloadJson AS jsonb), @PayloadHash, @CapturedAtUtc, @SourceUpdatedAt)
            ON CONFLICT ("SourceName", "SourceRecordId", "SourceEndpoint", "PayloadHash") DO NOTHING;
            """;

        await using var command = dataSource.CreateCommand(sql);
        Add(command, "Id", Guid.NewGuid());
        Add(command, "IpoId", snapshot.IpoId);
        Add(command, "SourceName", snapshot.SourceName);
        Add(command, "SourceRecordId", snapshot.SourceRecordId);
        Add(command, "SourceEndpoint", snapshot.SourceEndpoint);
        Add(command, "SourceStatus", snapshot.SourceStatus);
        Add(command, "PayloadJson", snapshot.PayloadJson);
        Add(command, "PayloadHash", snapshot.PayloadHash);
        Add(command, "CapturedAtUtc", snapshot.CapturedAtUtc);
        Add(command, "SourceUpdatedAt", snapshot.SourceUpdatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void Add(NpgsqlCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }
}
