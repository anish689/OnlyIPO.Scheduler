namespace IPOOnly.Scheduler.Financials;

// Exact public filing -> verified official PDF identities; see docs/reviewed-rhp-parser.md.
// Exact ordinal matches only: these do not extend the general document host allowlist.
internal sealed record ReviewedRhpSource(string Slug, string SourceUrl, string Url, string Sha256, string Basis, int Page);

internal static class ReviewedRhpSources
{
    private static readonly ReviewedRhpSource[] Sources =
    [
        new("appl-containers-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/appl-containers-limited-rhp_106220.html",
            "https://www.applcontainers.com/documents/investors-downloads/offer-documents/APPL_RHP_09.12.26_with_RFS.pdf",
            "5067b2f21451612b0aefb91e140ec3ab493dbb2c1ce2517f5d0bc3ced302c162", "consolidated", 368),
        new("govindah-nutrition-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/govindah-nutrition-limited_106135.html",
            "https://www.govindahnutrition.com/_files/ugd/6f66a5_7e05ef6e53a04864824de81e3ab6a755.pdf",
            "bb3ba8ffb64fd0e9232b48a6cca76267510e496482cf07714f8ba675e3f2caa5", "standalone", 259),
        new("atomberg-technologies-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/atomberg-technologies-limited-rhp_91873.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796617177892.pdf",
            "44cac0e37ba89e0c748e8bb20d9a768542d670cb401a8301a891b630a5c6117f", "consolidated", 363),
        new("social-worth-technologies-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/social-worth-technologies-limited-rhp_106126.html",
            "https://www.jmfl.com/Common/getFile/6234",
            "5948bb3a8bcc99a980f40fb7165b1d4cedc40886659e5e31c76679a49b5046fb", "consolidated", 318),
        new("oyo-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/oravel-stays-limited-rhp_106105.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796628228140.PDF",
            "1fd93de600c97b3e1431175939cd7f3e43b66bd7d87fc69c43002a640bda0131", "consolidated", 652),
        new("gujarat-victory-forging-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/dec-2026/gujarat-victory-forgings-limited-rhp_80600.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796200663505.pdf",
            "8983ff890880a8fd4cdbe73fda3fe497f60cbecaa189991d9a9a5005fefa3add", "consolidated", 276),
        new("integris-medtech-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html",
            "https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf",
            "b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d", "consolidated", 419),
        new("tmc-transformers-india-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/tmc-transformers-india-limited-rhp_103902.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf",
            "42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1", "consolidated", 340),
        new("travelstack-tech-limited-ipo", "https://www.sebi.gov.in/filings/public-issues/nov-2026/travelstack-tech-limited-rhp_103325.html",
            "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf",
            "450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57", "standalone", 296)
    ];

    internal static ReviewedRhpSource? Find(string? sourceUrl) =>
        Sources.SingleOrDefault(source => string.Equals(source.SourceUrl, sourceUrl, StringComparison.Ordinal));

    internal static ReviewedRhpSource? FindIssuer(string? slug) =>
        Sources.SingleOrDefault(source => string.Equals(source.Slug, slug, StringComparison.Ordinal));

    internal static void ValidateTargetIdentity(string targetSlug, string? sourceId)
    {
        // The selected database row and provider identity must identify the same reviewed issuer.
        if ((FindIssuer(targetSlug) is not null || FindIssuer(sourceId) is not null)
            && !string.Equals(targetSlug, sourceId, StringComparison.Ordinal))
            throw new InvalidDataException("Reviewed financial target identity mismatch.");
    }

    internal static void RequireSource(string targetSlug, string? sourceId, string? sourceUrl)
    {
        var expected = FindIssuer(targetSlug);
        if (expected is null || sourceId != expected.Slug || sourceUrl != expected.SourceUrl)
            throw new InvalidDataException("Reviewed financial acceptance source mismatch.");
    }

    internal static void RequireCoverage(string targetSlug, FinancialFetchResult result)
    {
        var expected = FindIssuer(targetSlug);
        if (expected is null || result.Status != FinancialCoverageStatus.Populated || result.Rows.Count != 6
            || !FinancialValidation.Usable(result.Rows)
            || result.Rows.Any(row => row.Source != "RHP" || row.SourceUrl != expected.Url
                || row.Basis != expected.Basis || row.PageNumber != expected.Page
                || row.PeriodEnd.Month != 3 || row.PeriodEnd.Day != 31 || row.PeriodEnd.Year is < 2024 or > 2026
                || row.Metric is not ("revenue_from_operations" or "profit_after_tax")
                || (row.Metric == "revenue_from_operations" && row.Value < 0))
            || result.Rows.Select(row => (row.PeriodEnd, row.Metric)).Distinct().Count() != 6)
            throw new InvalidDataException("Reviewed financial acceptance requires six validated annual observations.");
    }
}
