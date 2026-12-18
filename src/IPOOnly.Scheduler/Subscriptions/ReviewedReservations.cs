using System.Text.Json;

namespace IPOOnly.Scheduler.Subscriptions;

internal static class ReviewedReservations
{
    // Verified public reservations excluding anchors and market makers. These are share counts,
    // not percentages. Do not use a different offer window, guessed ratio or overall multiple.
    private sealed record Terms(string Symbol, DateOnly Open, DateOnly Close, int Lot, int Qib, int Nii, int Individual);
    private static readonly Dictionary<string, Terms> Offers = new()
    {
        ["alps-digital-devices-limited-ipo"] = new("ADD",new(2026,12,15),new(2026,12,17),1200,914800,687600,1598400),
        ["dasra-healthcare-limited-ipo"] = new("DASRA",new(2026,12,15),new(2026,12,17),600,37800,943200,2580000),
        ["harit-industries-limited-ipo"] = new("HARITIND",new(2026,12,17),new(2026,12,21),1200,54000,1386000,4101600)
    };

    internal static Reading? Calculate(Offer issue, JsonElement row, DateTimeOffset at, decimal total)
    {
        if (!Offers.TryGetValue(issue.Slug, out var terms) || row.Text("symbol") != terms.Symbol ||
            terms.Open != issue.Open || terms.Close != issue.Close || issue.Lot != terms.Lot) return null;
        var cats = row.Field("categories");
        if (cats.Field("QIB").Number("bid") is not { } q || cats.Field("NII").Number("bid") is not { } n ||
            cats.Field("RII").Number("bid") is not { } r || q+n+r != row.Number("total_bid") ||
            new[]{ q,n,r }.Any(v => v < 0 || v % terms.Lot != 0)) return null;
        return new Reading(SubscriptionFeed.Markets, at, total, q / terms.Qib, n / terms.Nii, r / terms.Individual);
    }

    // Dated source extracts for a missed staging close. Always use the same validators
    // as the network path, including identity, board, lot and QIB applicability.
    private static readonly Lazy<JsonElement> Archive = new(() =>
    {
        using var stream = typeof(ReviewedReservations).Assembly.GetManifestResourceStream(
            "IPOOnly.Scheduler.Subscriptions.reviewed-close-20261217.json")
            ?? throw new InvalidDataException("Reviewed subscription file missing.");
        return JsonSerializer.Deserialize<JsonElement>(stream);
    });

    internal static Reading? LastDatedBook(Offer issue, DateOnly day)
    {
        if (day != new DateOnly(2026,12,17) || issue.Board != "SME" ||
            !Archive.Value.TryGetProperty(issue.Slug, out var row)) return null;

        var data = row.Field("observation");
        var sample = Offers.ContainsKey(issue.Slug)
            ? SubscriptionFeed.FromMarkets(issue, data)
            : SubscriptionFeed.FromList(issue, data, issue.Slug[..^"-limited-ipo".Length], day);
        return sample is { AfterClose: true } && sample.Valid(issue, day, DateTimeOffset.UtcNow) ? sample : null;
    }
}
