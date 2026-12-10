using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using IPOOnly.Scheduler.Persistence;

namespace IPOOnly.Scheduler.DataQuality;

// Reviewed fields are applied on every ingestion, not patched once in the database.
// The embedded, versioned ledger is changed only through source review and CI.
internal static class ReviewedIpoData
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static readonly Ledger Data = Load();
    private static Ledger Load()
    {
        using var stream = typeof(ReviewedIpoData).Assembly.GetManifestResourceStream("IPOOnly.Scheduler.DataQuality.reviewed-ipo-data.json")
            ?? throw new InvalidDataException("Reviewed IPO ledger missing.");
        var data = JsonSerializer.Deserialize<Ledger>(stream, Json) ?? throw new InvalidDataException("Reviewed IPO ledger invalid.");
        if (string.IsNullOrWhiteSpace(data.Version) || data.Corrections is null || data.Supplements is null
            || data.Corrections.Select(x => x.Slug).Distinct().Count() != data.Corrections.Length
            || data.Supplements.Select(x => x.Slug).Distinct().Count() != data.Supplements.Length)
            throw new InvalidDataException("Duplicate or unversioned IPO corrections.");
        foreach (var entry in data.Corrections)
        {
            if (string.IsNullOrWhiteSpace(entry.Slug) || string.IsNullOrWhiteSpace(entry.CompanyName)
                || entry.ReviewedAtUtc == default || entry.Fields is null || entry.Sources is not { Length: > 0 }
                || entry.Sources.Any(x => !Uri.TryCreate(x, UriKind.Absolute, out var u) || u.Scheme != "https")
                || entry.Fields.IssueSize is <= 0 || entry.Fields.Exchanges is < 1 or > 3)
                throw new InvalidDataException("Invalid reviewed IPO correction.");
        }
        foreach (var item in data.Supplements)
        {
            if (!data.Corrections.Any(x => x.Slug == item.Slug && SameIssuer(x.CompanyName, item.CompanyName))
                || item.SourceName != "Reviewed public sources" || item.ReviewedAtUtc == default
                || item.Sources is not { Length: > 0 } || item.LotSize <= 0 || item.IssueSize <= 0
                || item.PriceBandMinimum <= 0 || item.PriceBandMinimum > item.PriceBandMaximum
                || item.MinimumInvestment != item.PriceBandMaximum * item.LotSize * 2
                || item.MarketType != "SME" || item.Exchanges is < 1 or > 3
                || item.OpenDate > item.CloseDate || item.CloseDate >= item.AllotmentDate
                || item.AllotmentDate > item.RefundDate || item.RefundDate > item.ListingDate
                || item.AllotmentDate > item.DematCreditDate || item.DematCreditDate > item.ListingDate
                || item.Sources.Append(item.SourceUrl).Any(x => !Uri.TryCreate(x, UriKind.Absolute, out var u) || u.Scheme != "https"))
                throw new InvalidDataException("Invalid reviewed IPO supplement.");
        }
        return data;
    }

    internal static Correction? Find(string slug) => Data.Corrections.SingleOrDefault(x => x.Slug == slug);

    internal static IpoRecord Apply(IpoRecord input)
    {
        var entry = Find(input.Slug);
        if (entry is null || input.UpdatedAt < entry.ReviewedAtUtc) return input;
        // A reused slug must not attach another issuer's correction.
        if (!SameIssuer(input.CompanyName, entry.CompanyName)) throw new InvalidDataException("Reviewed IPO issuer identity mismatch.");
        var f = entry.Fields;
        var date = f.AllotmentDate is { } d ? AtUtc(d) : input.AllotmentDate;
        if ((date.HasValue && input.CloseDate.HasValue && date <= input.CloseDate)
            || (date.HasValue && input.ListingDate.HasValue && date > input.ListingDate))
            throw new InvalidDataException("Reviewed allotment date conflicts with the current offer window; review required.");
        return input with {
            AllotmentDate = date, IssueSize = f.IssueSize ?? input.IssueSize,
            Exchanges = f.Exchanges ?? input.Exchanges,
            Status = f.ConfirmedListingDate is { } listed && AtUtc(listed) <= input.UpdatedAt && input.Status != "Withdrawn"
                ? "Listed" : input.Status,
            SourceName = "Upstox + reviewed public sources"
        };
    }

    internal static bool SameIssuer(string a, string b) => Normalize(a) == Normalize(b);
    private static string Normalize(string value) => string.Concat(value.ToLowerInvariant()
        .Split([' ', '.', ',', '(', ')', '&', '-'], StringSplitOptions.RemoveEmptyEntries)
        .Where(x => x is not ("ipo" or "limited" or "ltd")));

    internal static IpoSourceSnapshotRecord? Snapshot(Guid id, IpoRecord record)
    {
        var entry = Find(record.Slug);
        if (entry is null || record.UpdatedAt < entry.ReviewedAtUtc) return null;
        var payload = JsonSerializer.Serialize(new { version = Data.Version, correction = entry }, Json);
        return new(id, "ReviewedPublicSources", record.Slug, $"reviewed-ipo-data/{Data.Version}", "Reviewed",
            payload, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))), record.UpdatedAt, entry.ReviewedAtUtc);
    }

    internal static DateTimeOffset AtUtc(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    internal static string ScheduledStatus(DateTimeOffset? open, DateTimeOffset? close, DateTimeOffset now, string sourceStatus)
    {
        if (sourceStatus is "Listed" or "Withdrawn" or "Draft" || open is null || close is null || open > close) return sourceStatus;
        var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(5.5)).DateTime);
        return today > DateOnly.FromDateTime(close.Value.UtcDateTime) ? "Closed"
            : today >= DateOnly.FromDateTime(open.Value.UtcDateTime) ? "Open" : "Upcoming";
    }

    internal sealed record Ledger(string Version, Correction[] Corrections, Supplement[] Supplements);
    internal sealed record Correction(string Slug, string CompanyName, DateTimeOffset ReviewedAtUtc, string[] Sources, Fields Fields);
    internal sealed record Fields(DateOnly? AllotmentDate, decimal? IssueSize, int? Exchanges, DateOnly? ConfirmedListingDate);
    internal sealed record Supplement(string Slug, string CompanyName, string MarketType, int Exchanges,
        decimal PriceBandMinimum, decimal PriceBandMaximum, int LotSize, decimal MinimumInvestment, decimal IssueSize,
        DateOnly OpenDate, DateOnly CloseDate, DateOnly AllotmentDate, DateOnly RefundDate, DateOnly DematCreditDate,
        DateOnly ListingDate, string Registrar, string SourceName, string SourceUrl, DateTimeOffset ReviewedAtUtc, string[] Sources)
    {
        internal IpoRecord ToRecord(DateTimeOffset now) => new(Slug, CompanyName, null,
            ScheduledStatus(AtUtc(OpenDate), AtUtc(CloseDate), now, "Upcoming"), MarketType, Exchanges, IssueSize,
            PriceBandMinimum, PriceBandMaximum, LotSize, MinimumInvestment, null, AtUtc(OpenDate), AtUtc(CloseDate),
            AtUtc(AllotmentDate), AtUtc(RefundDate), AtUtc(DematCreditDate), AtUtc(ListingDate), Registrar, null,
            null, SourceUrl, SourceName, SourceUrl, ReviewedAtUtc, now, now);
    }
}
