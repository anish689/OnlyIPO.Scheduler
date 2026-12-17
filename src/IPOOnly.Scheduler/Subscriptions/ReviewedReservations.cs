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

    // Independently obtained, attributed public files. The source had not refreshed after 17:00.
    // Never advance the timestamp on replay. A complete post-close feed always wins.
    internal static Reading? LastDatedBook(Offer issue, DateOnly day)
    {
        if (day != new DateOnly(2026,12,17) || issue.Open != new DateOnly(2026,12,15) || issue.Close != day ||
            issue.Board != "SME") return null;
        return issue switch
        {
            { Slug: "meta-tech-ventures-limited-ipo", Lot: 1600 } =>
                new(SubscriptionFeed.List, new(2026,12,17,11,13,5,TimeSpan.Zero), 63.77m, null, 58.52m, 69m),
            { Slug: "paptech-corp-limited-ipo", Lot: 1200 } =>
                new(SubscriptionFeed.List, new(2026,12,17,11,13,6,TimeSpan.Zero), 1.13m, 1.06m, 1.96m, .32m),
            _ => null
        };
    }
}
