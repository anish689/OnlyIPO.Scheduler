using IPOOnly.Scheduler.Persistence;
using System.Text.Json;
using IPOOnly.Scheduler.DataQuality;

namespace IPOOnly.Scheduler.Upstox;

public sealed class UpstoxIpoMapper
{
    private const string SourceName = "Upstox";
    private const string Available = "Available";
    private const string NotAnnounced = "NotAnnounced";
    private const string NotProvidedBySource = "NotProvidedBySource";

    public IpoRecord Map(UpstoxIpoSummary summary, UpstoxIpoDetail? detail, DateTimeOffset fetchedAtUtc, string? existingBoard = null)
    {
        var name = FirstNonBlank(detail?.Name, summary.Name, summary.Symbol, summary.Id);
        var maxPrice = KnownMoney(detail?.MaximumPrice ?? summary.MaximumPrice);
        var lotSize = detail?.LotSize;
        var marketType = MapMarketType(FirstNonBlank(detail?.IssueType, summary.IssueType, existingBoard));
        var openDate = ParseIndianDate(detail?.Timeline?.ApplicationStartDate ?? detail?.BiddingStartDate ?? summary.BiddingStartDate);

        var record = new IpoRecord(
            Slug: summary.Id,
            CompanyName: name,
            Description: BuildDescription(detail?.Industry),
            Status: ReconcileStatus(summary.Status, detail?.Status),
            MarketType: marketType,
            Exchanges: MapExchanges(detail?.ListingExchange),
            IssueSize: KnownMoney(detail?.IssueSize ?? summary.IssueSize),
            PriceBandMinimum: KnownMoney(detail?.MinimumPrice ?? summary.MinimumPrice),
            PriceBandMaximum: maxPrice,
            LotSize: lotSize,
            MinimumInvestment: MinimumApplication(maxPrice, lotSize, detail?.MinimumQuantity, marketType, openDate),
            FaceValue: KnownMoney(detail?.FaceValue),
            OpenDate: openDate,
            CloseDate: ParseIndianDate(detail?.Timeline?.ApplicationEndDate ?? detail?.BiddingEndDate ?? summary.BiddingEndDate),
            AllotmentDate: ParseIndianDate(detail?.Timeline?.AllotmentStartDate ?? detail?.AllotmentStartDate ?? detail?.Timeline?.AllotmentDate ?? detail?.AllotmentDate),
            RefundDate: ParseIndianDate(detail?.Timeline?.RefundInitiationDate ?? detail?.RefundInitiationDate),
            DematCreditDate: ParseIndianDate(detail?.Timeline?.DematTransferDate ?? detail?.DematTransferDate),
            ListingDate: ParseIndianDate(detail?.Timeline?.ListingDate ?? detail?.ListingDate),
            Registrar: ExtractRegistrar(detail?.RegistrarInfo),
            OverallSubscription: detail?.TotalSubscription ?? summary.TotalSubscription,
            DrhpDocumentUrl: BlankToNull(detail?.DrhpUrl),
            RhpDocumentUrl: BlankToNull(detail?.RhpUrl),
            SourceName: SourceName,
            SourceUrl: $"https://api.upstox.com/v2/ipos/{Uri.EscapeDataString(summary.Id)}",
            SourceUpdatedAt: fetchedAtUtc,
            CreatedAt: fetchedAtUtc,
            UpdatedAt: fetchedAtUtc);
        record = record with { Status = ReviewedIpoData.ScheduledStatus(record.OpenDate, record.CloseDate, fetchedAtUtc, record.Status) };
        return ReviewedIpoData.Apply(record with
        {
            InstrumentIsin = OfferIdentity.Validate(summary.Isin, detail?.Isin)
        });
    }

    internal static decimal? MinimumApplication(decimal? price, int? lot, int? minimumQuantity, string market, DateTimeOffset? open)
    {
        if (price is not > 0 || lot is <= 0 || minimumQuantity is <= 0) return null;
        if (minimumQuantity.HasValue && lot.HasValue && (minimumQuantity < lot || minimumQuantity % lot != 0))
            throw new InvalidDataException("Provider minimum quantity is inconsistent with the lot size.");
        var quantity = minimumQuantity ?? lot;
        // NSE/IPO/68604: all SME issues opening from 1 July 2025 require at least two lots, above Rs2 lakh.
        // Older or undated SME issues require explicit provider minimum quantity; never guess their lot count.
        if (market == "SME")
        {
            if (open >= new DateTimeOffset(2025, 7, 1, 0, 0, 0, TimeSpan.Zero) && lot.HasValue)
            {
                quantity = Math.Max(quantity ?? 0, checked(lot.Value * 2));
                if (price * quantity <= 200000m) return null;
            }
            else if (!minimumQuantity.HasValue) return null;
        }
        return quantity is > 0 ? price * quantity : null;
    }

    public IReadOnlyList<IpoTimelineEventRecord> MapTimeline(IpoRecord ipo, DateTimeOffset fetchedAtUtc)
    {
        return
        [
            Timeline("OpenDate", "Open date", ipo.OpenDate, fetchedAtUtc),
            Timeline("CloseDate", "Close date", ipo.CloseDate, fetchedAtUtc),
            Timeline("AllotmentDate", "Allotment", ipo.AllotmentDate, fetchedAtUtc) with
                { SourceName = ipo.SourceName, SourceUpdatedAt = ReviewedIpoData.Find(ipo.Slug)?.ReviewedAtUtc ?? fetchedAtUtc },
            Timeline("RefundDate", "Refund initiation", ipo.RefundDate, fetchedAtUtc),
            Timeline("DematCreditDate", "Demat credit", ipo.DematCreditDate, fetchedAtUtc),
            Timeline("ListingDate", "Listing", ipo.ListingDate, fetchedAtUtc)
        ];
    }

    public IReadOnlyList<IpoDocumentRecord> MapDocuments(IpoRecord ipo, DateTimeOffset fetchedAtUtc)
    {
        var documents = new List<IpoDocumentRecord>();

        AddDocument(documents, "DRHP", "Draft red herring prospectus", ipo.DrhpDocumentUrl, fetchedAtUtc);
        AddDocument(documents, "RHP", "Red herring prospectus", ipo.RhpDocumentUrl, fetchedAtUtc);

        return documents;
    }

    public IReadOnlyList<IpoSubscriptionSnapshotRecord> MapSubscriptionSnapshots(IpoRecord ipo, DateTimeOffset fetchedAtUtc)
    {
        return
        [
            Subscription("Retail", null, NotProvidedBySource, fetchedAtUtc),
            Subscription("QIB", null, NotProvidedBySource, fetchedAtUtc),
            Subscription("NII", null, NotProvidedBySource, fetchedAtUtc),
            Subscription("Employee", null, NotProvidedBySource, fetchedAtUtc),
            Subscription(
                "Overall",
                ipo.OverallSubscription,
                ipo.OverallSubscription.HasValue ? Available : NotAnnounced,
                fetchedAtUtc)
        ];
    }

    private static IpoTimelineEventRecord Timeline(
        string eventType,
        string label,
        DateTimeOffset? eventDate,
        DateTimeOffset fetchedAtUtc)
    {
        return new IpoTimelineEventRecord(
            eventType,
            label,
            eventDate,
            eventDate.HasValue ? Available : NotAnnounced,
            SourceName,
            fetchedAtUtc,
            fetchedAtUtc,
            fetchedAtUtc);
    }

    private static void AddDocument(
        List<IpoDocumentRecord> documents,
        string documentType,
        string label,
        string? url,
        DateTimeOffset fetchedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        documents.Add(new IpoDocumentRecord(
            documentType,
            label,
            url.Trim(),
            SourceName,
            fetchedAtUtc,
            fetchedAtUtc,
            fetchedAtUtc));
    }

    private static IpoSubscriptionSnapshotRecord Subscription(
        string investorCategory,
        decimal? subscriptionTimes,
        string availabilityStatus,
        DateTimeOffset fetchedAtUtc)
    {
        return new IpoSubscriptionSnapshotRecord(
            investorCategory,
            subscriptionTimes,
            availabilityStatus,
            SourceName,
            fetchedAtUtc,
            fetchedAtUtc);
    }

    private static string ReconcileStatus(string summary, string? detail)
    {
        var a = MapStatus(summary); var b = MapStatus(detail);
        if (a == "Withdrawn" || b == "Withdrawn") return "Withdrawn";
        if (a == "Listed" || b == "Listed") return "Listed";
        return b == "Draft" ? a : b;
    }

    private static string MapStatus(string? status)
    {
        return status?.Trim().ToLowerInvariant() switch
        {
            "upcoming" => "Upcoming",
            "open" => "Open",
            "closed" => "Closed",
            "listed" => "Listed",
            "withdrawn" => "Withdrawn",
            _ => "Draft"
        };
    }

    private static string MapMarketType(string? issueType)
    {
        return issueType?.Trim().ToLowerInvariant() switch
        {
            "sme" => "SME",
            _ => "Mainboard"
        };
    }

    private static int MapExchanges(string? exchange)
    {
        if (string.IsNullOrWhiteSpace(exchange))
        {
            return 0;
        }

        var normalized = exchange.ToUpperInvariant();
        var value = 0;

        if (normalized.Contains("NSE", StringComparison.Ordinal))
        {
            value |= 1;
        }

        if (normalized.Contains("BSE", StringComparison.Ordinal))
        {
            value |= 2;
        }

        return value;
    }

    private static decimal? KnownMoney(decimal? value)
    {
        return value is > 0 ? value : null;
    }

    private static string FirstNonBlank(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
            ?? throw new InvalidOperationException("IPO name/id payload is incomplete.");
    }

    private static string? BlankToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? BuildDescription(string? industry)
    {
        var value = BlankToNull(industry);
        return value is null ? null : $"Industry: {value}";
    }

    private static string? ExtractRegistrar(JsonElement? value)
    {
        if (value is null)
        {
            return null;
        }

        var element = value.Value;

        if (element.ValueKind == JsonValueKind.String)
        {
            return BlankToNull(element.GetString());
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var propertyName in new[] { "name", "registrar_name", "company_name" })
        {
            if (element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String)
            {
                var registrar = BlankToNull(property.GetString());
                if (registrar is not null)
                {
                    return registrar;
                }
            }
        }

        return element.GetRawText();
    }

    private static DateTimeOffset? ParseIndianDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateOnly.TryParse(value, out var date))
        {
            return new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }

        return DateTimeOffset.TryParse(value, out var parsed) ? parsed.ToUniversalTime() : null;
    }
}
