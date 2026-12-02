namespace IPOOnly.Scheduler.Financials;

// Reviewed public filing -> official PDF identities from diagnostic 46820839673.
// Exact ordinal matches only: these do not extend the general document host allowlist.
internal sealed record ReviewedRhpSource(string Slug, string SourceUrl, string Url, string Sha256);

internal static class ReviewedRhpSources
{
    private static readonly ReviewedRhpSource[] Sources =
    [
        new("integris-medtech-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html",
            "https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf",
            "b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d"),
        new("tmc-transformers-india-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/tmc-transformers-india-limited-rhp_103902.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf",
            "42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1"),
        new("travelstack-tech-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/travelstack-tech-limited-rhp_103325.html",
            "https://www.nuvama.com/wp-content/uploads/2026/11/TravelStack-RHP-27.11.2026.pdf",
            "450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57")
    ];

    internal static ReviewedRhpSource? Find(string? sourceUrl) =>
        Sources.SingleOrDefault(source => string.Equals(source.SourceUrl, sourceUrl, StringComparison.Ordinal));
}
