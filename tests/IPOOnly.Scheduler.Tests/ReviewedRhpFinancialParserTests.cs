using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using IPOOnly.Scheduler.Financials;
using static IPOOnly.Scheduler.Financials.ReviewedRhpFinancialParser;

namespace IPOOnly.Scheduler.Tests;

public sealed class ReviewedRhpFinancialParserTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record Fixture(string Sha256, string SourceUrl, int PageCount, PageGeometry[] Pages);
    private static string FixturePath(string name, [CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "Fixtures", "ReviewedRhp", name + ".json");
    private static Fixture Load(string name) => JsonSerializer.Deserialize<Fixture>(File.ReadAllText(FixturePath(name)), Json)!;
    private static IReadOnlyList<FinancialObservation>? Parse(Fixture f, string? hash = null, string? url = null,
        DateTimeOffset? at = null, CancellationToken token = default) => ParseGeometry(f.PageCount,
        n => f.Pages.SingleOrDefault(p => p.PageNumber == n) ?? new PageGeometry(n, 0, 0, []), hash ?? f.Sha256, url ?? f.SourceUrl, at ?? At, token);
    private static Fixture Change(Fixture f, int page, Func<WordGeometry, bool> match,
        Func<WordGeometry, WordGeometry> change) => f with
    { Pages = f.Pages.Select(p => p.PageNumber != page ? p : p with { Words = p.Words.Select(w => match(w) ? change(w) : w).ToArray() }).ToArray() };
    private static void Rejected(Fixture f, string? url = null, DateTimeOffset? at = null)
    {
        var error = Assert.Throws<InvalidDataException>(() => Parse(f, url: url, at: at));
        Assert.StartsWith("Reviewed RHP validation failed:", error.Message);
        Assert.DoesNotContain("https:", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData("tmc")]
    [InlineData("integris")]
    [InlineData("travelstack")]
    [InlineData("gujarat")]
    [InlineData("atomberg")]
    [InlineData("social-worth")]
    [InlineData("oravel")]
    [InlineData("govindah")]
    [InlineData("appl")]
    public void Actual_geometry_matches_all_independently_reviewed_annual_values(string name)
    {
        var f = Load(name);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<FinancialObservation>>(Parse(f, hash: f.Sha256.ToUpperInvariant()));
        using var expected = JsonDocument.Parse(File.ReadAllText(FixturePath("expected-financials")));
        var issuer = expected.RootElement.GetProperty("issuers").EnumerateArray().Single(x => x.GetProperty("sha256").GetString() == f.Sha256);
        Assert.Equal(6, rows.Count);
        Assert.True(FinancialValidation.Usable(rows));
        foreach (var year in issuer.GetProperty("rows").EnumerateArray())
        foreach (var metric in new[] { "revenue_from_operations", "profit_after_tax" })
        {
            var row = Assert.Single(rows, r => r.Metric == metric && r.PeriodEnd == DateOnly.Parse(year.GetProperty("periodEnd").GetString()!, CultureInfo.InvariantCulture));
            Assert.Equal(decimal.Parse(year.GetProperty(metric).GetString()!, CultureInfo.InvariantCulture), row.Value);
            Assert.Equal(issuer.GetProperty("basis").GetString(), row.Basis);
            Assert.Equal(issuer.GetProperty("pdfPage").GetInt32(), row.PageNumber);
            Assert.Equal("INR", row.Currency);
            Assert.Equal("crore", row.Unit);
            Assert.Equal("yearly", row.Frequency);
            Assert.Equal("RHP", row.Source);
            Assert.Equal(f.SourceUrl, row.SourceUrl);
            Assert.Equal(At, row.RetrievedAtUtc);
        }
    }

    [Fact]
    public void Unknown_hash_is_the_only_null_result_and_does_not_read_pdf()
    {
        Assert.Null(TryParse(null!, new string('0', 64), "https://invalid.example", At, default));
        Assert.Null(ParseGeometry(0, _ => throw new Exception("Must not read"), "unknown", "", At, default));
        Assert.Throws<InvalidDataException>(() => TryParse(null!, Load("tmc").Sha256, Load("tmc").SourceUrl, At, default));
    }

    [Theory]
    [InlineData("tmc")]
    [InlineData("integris")]
    [InlineData("travelstack")]
    [InlineData("gujarat")]
    [InlineData("atomberg")]
    [InlineData("social-worth")]
    [InlineData("oravel")]
    [InlineData("govindah")]
    [InlineData("appl")]
    public void Known_hash_rejects_every_nonexact_url_page_count_and_geometry(string name)
    {
        var f = Load(name);
        foreach (var url in new[] { f.SourceUrl + "?token=private-token", f.SourceUrl.Replace("https:", "http:"), f.SourceUrl.ToUpperInvariant(), "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796715017672_1434.pdf", "https://www.nuvama.com/wp-content/uploads/2026/11/TravelStack-RHP-27.11.2026.pdf", Load(name == "tmc" ? "integris" : "tmc").SourceUrl })
            Rejected(f, url);
        Rejected(f with { PageCount = f.PageCount - 1 });
        Rejected(f with { Pages = f.Pages.Select(p => p with { Width = p.Width + 1 }).ToArray() });
        Rejected(f with { Pages = f.Pages.Select(p => p with { PageNumber = p.PageNumber == f.Pages[0].PageNumber ? 0 : p.PageNumber }).ToArray() });
    }

    [Theory]
    [InlineData("gujarat", 1, "RED")]
    [InlineData("gujarat", 276, "GUJARAT")]
    [InlineData("gujarat", 276, "U27201GJ1990PLC014433)")]
    [InlineData("gujarat", 276, "CONSOLIDATED")]
    [InlineData("gujarat", 276, "Millions)")]
    [InlineData("atomberg", 363, "millions")]
    [InlineData("social-worth", 318, "Million,")]
    [InlineData("oravel", 652, "Millions")]
    [InlineData("govindah", 259, "Lakhs)")]
    [InlineData("govindah", 225, "subsidiary")]
    [InlineData("appl", 1, "RED")]
    [InlineData("appl", 368, "U28129GJ2021PLC126531)")]
    [InlineData("appl", 368, "CONSOLIDATED")]
    [InlineData("appl", 368, "Lakhs")]
    [InlineData("tmc", 1, "RED")]
    [InlineData("tmc", 340, "TMC")]
    [InlineData("tmc", 340, "U29299GJ2009PLC107122")]
    [InlineData("tmc", 340, "CONSOLIDATED")]
    [InlineData("tmc", 340, "millions")]
    [InlineData("integris", 419, "U85110DL2008PLC177230")]
    [InlineData("integris", 419, "Consolidated")]
    [InlineData("integris", 419, "Combined")]
    [InlineData("integris", 419, "millions")]
    [InlineData("travelstack", 296, "U74140DL2014PLC267404")]
    [InlineData("travelstack", 296, "Millions,")]
    [InlineData("travelstack", 266, "subsidiary.")]
    [InlineData("travelstack", 266, "associates.")]
    [InlineData("travelstack", 292, "“Company”")]
    [InlineData("travelstack", 292, "“Issuer”)")]
    [InlineData("travelstack", 292, "2024,")]
    public void Changed_identity_doctype_units_or_basis_anchor_fails_closed(string name, int page, string word)
    {
        var f = Load(name);
        Assert.Contains(f.Pages.Single(p => p.PageNumber == page).Words, w => w.Text == word);
        Rejected(Change(f, page, w => w.Text == word, w => w with { Text = "CHANGED" }));
    }

    [Theory]
    [InlineData("appl", 368, 758, 781)]
    [InlineData("gujarat", 276, 672, 688)]
    [InlineData("tmc", 340, 648, 684)]
    [InlineData("integris", 419, 1061, 1096)]
    [InlineData("travelstack", 296, 743, 762)]
    public void Annual_duplicate_year_and_interim_header_substitution_are_rejected(string name, int page, double bottom, double top)
    {
        var f = Load(name);
        Rejected(Change(f, page, w => w.Bottom >= bottom && w.Bottom < top && w.Text == "2024", w => w with { Text = "2025" }));
        Rejected(Change(f, page, w => w.Bottom >= bottom && w.Bottom < top && w.Text is "June" or "June,", w => w with { Text = "March" }));
    }

    [Theory]
    [InlineData("atomberg", 363, 562, 568, 400)]
    [InlineData("social-worth", 318, 491, 498, 394)]
    [InlineData("oravel", 652, 380, 389, 366)]
    [InlineData("govindah", 259, 349, 357, 368)]
    [InlineData("appl", 368, 549, 556, 334)]
    [InlineData("gujarat", 276, 434, 442, 345)]
    [InlineData("tmc", 340, 424, 433, 362)]
    [InlineData("integris", 419, 731, 739, 610)]
    [InlineData("travelstack", 296, 537, 545, 395)]
    public void Missing_total_profit_never_selects_pretax_owners_or_comprehensive_rows(string name, int page, double bottom, double top, double left)
    {
        var f = Load(name);
        var table = f.Pages.Single(p => p.PageNumber == page);
        // Rival rows remain in the fixture. Neither a missing label nor a missing annual cell may fall through.
        Rejected(Change(f, page, w => w.Bottom >= bottom && w.Bottom < top && w.Left < left, w => w with { Text = "Owners-only" }));
        Rejected(f with { Pages = f.Pages.Select(p => p.PageNumber != page ? p : p with
            { Words = table.Words.Where(w => !(w.Bottom >= bottom && w.Bottom < top && w.Left >= left)).ToArray() }).ToArray() });
    }

    [Theory]
    [InlineData("431.58*")]
    [InlineData("4,31.58")]
    [InlineData("(431.58")]
    [InlineData("431.58)")]
    [InlineData("--431.58")]
    [InlineData("-")]
    [InlineData("431.58%")]
    [InlineData("22 431.58")]
    [InlineData("10000000000000000000.00")]
    public void Malformed_or_ambiguous_numeric_cells_do_not_become_zero_or_partial_rows(string value) =>
        Rejected(Change(Load("travelstack"), 296, w => w.Text == "431.58", w => w with { Text = value }));

    [Fact]
    public void Duplicate_cross_column_or_detached_numeric_fragments_are_rejected()
    {
        var f = Load("travelstack");
        var table = f.Pages.Single(p => p.PageNumber == 296);
        var value = table.Words.Single(w => w.Text == "431.58");
        Rejected(f with { Pages = f.Pages.Select(p => p.PageNumber != 296 ? p : p with { Words = p.Words.Append(value).ToArray() }).ToArray() });
        Rejected(Change(f, 296, w => w == value, w => w with { Right = 470 }));
        Rejected(Change(Load("tmc"), 340, w => w.Text == "57.12", w => w with { Left = w.Left + 2 }));
    }

    [Fact]
    public void Future_observations_and_missing_basis_page_fail_instead_of_assuming_basis()
    {
        Rejected(Load("travelstack"), at: new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var f = Load("travelstack");
        foreach (var page in new[] { 266, 292 })
            Rejected(f with { Pages = f.Pages.Select(p => p.PageNumber == page ? p with { Words = [] } : p).ToArray() });
    }

    [Fact]
    public void Pdf_reader_errors_are_redacted_and_mid_parse_cancellation_propagates()
    {
        var f = Load("tmc");
        var error = Assert.Throws<InvalidDataException>(() => ParseGeometry(f.PageCount,
            _ => throw new InvalidDataException("private-token untrusted PDF text"), f.Sha256, f.SourceUrl, At, default));
        Assert.Equal("Reviewed RHP validation failed: document_read.", error.Message);
        Assert.Null(error.InnerException);
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => ParseGeometry(f.PageCount,
            n => { stop.Cancel(); return f.Pages.Single(p => p.PageNumber == n); }, f.Sha256, f.SourceUrl, At, stop.Token));
    }

    [Fact]
    public void Cancellation_is_not_unknown_coverage_or_validation_failure()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => TryParse(null!, "unknown", "", At, stop.Token));
        Assert.Throws<OperationCanceledException>(() => Parse(Load("tmc"), token: stop.Token));
    }
}
