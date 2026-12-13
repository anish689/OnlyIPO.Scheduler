using System.Net;
using System.Security.Cryptography;
using IPOOnly.Scheduler.Documents;
using IPOOnly.Scheduler.Financials;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

namespace IPOOnly.Scheduler.Tests;

public sealed class FinancialTests
{
    private static readonly DateTimeOffset At = new(2026, 9, 14, 0, 0, 0, TimeSpan.Zero);
    private const string Url = "https://api.upstox.com/v2/fundamentals/INE002A01018/income-statement";
    private const string Json = """
        {"status":"success","data":{"type":"consolidated","time_period":"yearly","units_in":"crore","income_statement":[
          {"category":"revenue","history":[{"period":"Mar 2025","value":100},{"period":"Mar 2024","value":80}]},
          {"category":"net_profit","history":[{"period":"Mar 2025","value":-2},{"period":"Mar 2024","value":0}]}
        ]}}
        """;
    private const string Table = """
        Restated standalone statement of profit and loss
        INR in lakhs
        Years ended March 31, 2025 March 31, 2024
        Revenue from operations 10,000.00 8,000.00
        Profit after tax (200.00) 0.00
        """;

    [Fact]
    public void Annual_api_preserves_negative_and_zero_values()
    {
        var rows = UpstoxFinancialClient.Parse(Json, Url, At);
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows, x => x.Metric == "net_profit" && x.Value == -2);
        Assert.Contains(rows, x => x.Metric == "net_profit" && x.Value == 0);
        Assert.All(rows, x => Assert.Equal("crore", x.Unit));
    }

    [Theory]
    [InlineData("yearly", "quarterly")]
    [InlineData("crore", "lakh")]
    [InlineData("Mar 2025", "TTM")]
    [InlineData("Mar 2025", "Mar 2099")]
    public void Incompatible_schema_is_not_empty_coverage(string from, string to) =>
        Assert.Throws<InvalidDataException>(() => UpstoxFinancialClient.Parse(Json.Replace(from, to), Url, At));

    [Fact]
    public void Conflicting_api_periods_fail_closed() => Assert.Throws<InvalidDataException>(() =>
        UpstoxFinancialClient.Parse(Json.Replace("Mar 2024", "Mar 2025"), Url, At));

    [Fact]
    public void Rhp_requires_aligned_periods_units_basis_and_preserves_citations()
    {
        var rows = ParseTable(Table);
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows, x => x.Metric == "revenue_from_operations" && x.Value == 100m);
        Assert.Contains(rows, x => x.Metric == "profit_after_tax" && x.Value == -2m);
        Assert.All(rows, x => Assert.Equal(12, x.PageNumber));
    }

    [Theory]
    [InlineData("INR in lakhs", "unknown units")]
    [InlineData("10,000.00 8,000.00", "7 10,000.00 8,000.00")]
    [InlineData("10,000.00", "10,000.00*")]
    [InlineData("Years ended", "Six months ended")]
    [InlineData("standalone", "standalone consolidated")]
    [InlineData("March 31, 2024", "March 31, 2025")]
    public void Ambiguous_rhp_is_withheld(string from, string to) => Assert.Empty(ParseTable(Table.Replace(from, to)));

    [Fact]
    public void Conflict_across_pages_is_not_published() => Assert.Empty(new RhpFinancialParser().Parse(
        [new(12, Table), new(13, Table.Replace("10,000.00", "11,000.00"))], "https://assets.upstox.com/rhp.pdf", At));

    [Fact]
    public async Task Upstox_wins_without_requesting_document()
    {
        var api = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(Json) });
        var pdf = new Handler(_ => throw new InvalidOperationException("Must not download RHP"));
        Assert.Equal(4, (await Service(api, pdf).FetchAsync("INE002A01018", "https://assets.upstox.com/rhp.pdf", default)).Rows.Count);
        Assert.Equal(0, pdf.Calls);
    }

    [Fact]
    public async Task Empty_consolidated_tries_standalone_before_rhp()
    {
        var api = new Handler(request => new(HttpStatusCode.OK) { Content = new StringContent(
            request.RequestUri!.Query.Contains("standalone") ? Json.Replace("consolidated", "standalone") : Empty) });
        var pdf = new Handler(_ => throw new InvalidOperationException());
        var result = await Service(api, pdf).FetchAsync("INE002A01018", "https://assets.upstox.com/rhp.pdf", default);
        Assert.All(result.Rows, x => Assert.Equal("standalone", x.Basis));
        Assert.Equal(2, api.Calls);
        Assert.Equal(0, pdf.Calls);
    }

    [Fact]
    public async Task Failed_request_does_not_fallback()
    {
        var api = new Handler(_ => new(HttpStatusCode.Unauthorized));
        var pdf = new Handler(_ => throw new InvalidOperationException());
        var error = await Assert.ThrowsAsync<FinancialSourceException>(() => Service(api, pdf).FetchAsync("INE002A01018", "https://assets.upstox.com/rhp.pdf", default));
        Assert.Equal("Upstox income statement", error.SourceKind);
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Equal(0, pdf.Calls);
    }

    [Fact]
    public async Task Confirmed_empty_coverage_reaches_bounded_document_download()
    {
        var api = new Handler(request => new(HttpStatusCode.OK) { Content = new StringContent(
            request.RequestUri!.Query.Contains("standalone") ? Empty.Replace("consolidated", "standalone") : Empty) });
        var pdf = new Handler(_ => { var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") }; response.Content.Headers.ContentLength = 40_000_000; return response; });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(api, pdf).FetchAsync("INE002A01018", "https://assets.upstox.com/rhp.pdf", default));
        Assert.Equal(1, pdf.Calls);
    }

    [Theory]
    [InlineData("http://assets.upstox.com/rhp.pdf")]
    [InlineData("https://assets.upstox.com.evil.test/rhp.pdf")]
    [InlineData("https://127.0.0.1/rhp.pdf")]
    [InlineData("https://user@assets.upstox.com/rhp.pdf")]
    public void Unsafe_document_urls_are_rejected(string url) => Assert.False(FinancialEnrichmentService.AllowedRhp(url));

    [Fact]
    public async Task Empty_api_falls_back_through_real_pdf_text_extraction()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) });
        var api = new Handler(request => new(HttpStatusCode.OK) { Content = new StringContent(
            request.RequestUri!.Query.Contains("standalone") ? Empty.Replace("consolidated", "standalone") : Empty) });
        var result = await Service(api, pdf).FetchAsync("INE002A01018", "https://assets.upstox.com/rhp.pdf", default);
        Assert.Equal(4, result.Rows.Count);
        Assert.All(result.Rows, x => { Assert.Equal("RHP", x.Source); Assert.Equal(1, x.PageNumber); });
    }

    private static byte[] TestPdf(string text = Table)
    {
        var document = new PdfDocumentBuilder();
        var font = document.AddStandard14Font(Standard14Font.Helvetica);
        var page = document.AddPage(PageSize.A4);
        var y = 750;
        foreach (var line in text.Split('\n')) { page.AddText(line, 10, new PdfPoint(30, y), font); y -= 24; }
        return document.Build();
    }

    [Theory]
    [InlineData("<html>private-token challenge</html>", "text/html", FinancialDocumentFailure.MissingPdfHeader, "html")]
    [InlineData("", "application/pdf", FinancialDocumentFailure.MissingPdfHeader, "pdf")]
    [InlineData("%PDF-1.7\nprivate-token invalid document", "application/pdf", FinancialDocumentFailure.InvalidPdf, "pdf")]
    [InlineData("private-token", "application/x-private-token", FinancialDocumentFailure.MissingPdfHeader, "other")]
    public async Task Bad_documents_fail_once_with_safe_correlatable_diagnostics(
        string body, string mediaType, FinancialDocumentFailure reason, string mediaKind)
    {
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType) });
        var error = await Assert.ThrowsAsync<FinancialDocumentException>(() =>
            Service(new Handler(_ => throw new Exception()), pdf).FetchAsync(null, "https://assets.upstox.com/rhp.pdf", default));
        Assert.Equal(reason, error.Reason);
        Assert.Equal(mediaKind, error.MediaKind);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(body), error.ByteCount);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))), error.Sha256);
        Assert.DoesNotContain("private-token", FinancialBatch.FailureCode(error));
        Assert.DoesNotContain("private-token", error.ToString());
        Assert.Equal(1, pdf.Calls);
        var result = await FinancialBatch.RunAsync([new(Guid.NewGuid(), "fixture", "fixture")],
            (_, _) => Task.FromException<FinancialRefreshResult>(error), _ => { }, TimeSpan.Zero, default);
        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Unavailable);
        Assert.Equal(0, result.UnsupportedTables);
    }

    [Fact]
    public async Task Silent_truncation_is_failure_without_retries()
    {
        var pdf = new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) };
            response.Content.Headers.ContentLength = response.Content.Headers.ContentLength + 20;
            return response;
        });
        var error = await Assert.ThrowsAsync<FinancialDocumentException>(() =>
            Service(new Handler(_ => throw new Exception()), pdf).FetchAsync(null, "https://assets.upstox.com/rhp.pdf", default));
        Assert.Equal(FinancialDocumentFailure.IncompleteDownload, error.Reason);
        Assert.Equal(1, pdf.Calls);
    }

    [Theory]
    [InlineData("application/octet-stream")]
    [InlineData("text/html")]
    public async Task Valid_pdf_is_not_rejected_for_provider_media_label(string mediaType)
    {
        var pdf = new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            return response;
        });
        Assert.Equal(4, (await Service(new Handler(_ => throw new Exception()), pdf)
            .FetchAsync(null, "https://assets.upstox.com/rhp.pdf", default)).Rows.Count);
    }

    private const string Broken = "https://assets.upstox.com/broken.pdf";
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_replacement_download_retries_once_and_discards_partial_bytes(bool alwaysFails)
    {
        var bytes = TestPdf();
        var downloads = 0;
        var pdf = new Handler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == Broken) return new(HttpStatusCode.Forbidden);
            downloads++;
            return new(HttpStatusCode.OK) { Content = downloads == 1 || alwaysFails
                ? new StreamContent(new InterruptedStream()) : new ByteArrayContent(bytes) };
        });
        var service = Service(new Handler(_ => throw new Exception()), pdf, Replacement(bytes));
        if (alwaysFails)
            await Assert.ThrowsAsync<HttpIOException>(() => service.FetchAsync(null, Broken, default));
        else
            Assert.Equal(4, (await service.FetchAsync(null, Broken, default)).Rows.Count);
        Assert.Equal(2, downloads);
        Assert.Equal(3, pdf.Calls);
    }

    private sealed class InterruptedStream : MemoryStream
    {
        private bool started;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (started) throw new HttpIOException(HttpRequestError.ResponseEnded, "Test truncated response");
            started = true;
            buffer.Span[0] = 1;
            return ValueTask.FromResult(1);
        }
    }

    private const string Official = "https://www.sebi.gov.in/sebi_data/official.pdf";
    private static IConfiguration Replacement(byte[] bytes, string url = Official, string source = Broken) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Financials:RhpReplacements:0:SourceUrl"] = source,
            ["Financials:RhpReplacements:0:Url"] = url,
            ["Financials:RhpReplacements:0:Sha256"] = Convert.ToHexString(SHA256.HashData(bytes))
        }).Build();

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Reviewed_replacement_preserves_official_citation(HttpStatusCode status)
    {
        var bytes = TestPdf();
        var pdf = new Handler(request => request.RequestUri!.AbsoluteUri == Broken
            ? new(status) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        var result = await Service(new Handler(_ => throw new Exception()), pdf, Replacement(bytes)).FetchAsync(null, Broken, default);
        Assert.Equal(4, result.Rows.Count);
        Assert.Equal(2, pdf.Calls);
        Assert.All(result.Rows, x => Assert.Equal(Official, x.SourceUrl));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Replacement_does_not_bypass_auth_rate_limits_or_transient_failures(HttpStatusCode status)
    {
        var pdf = new Handler(_ => new(status));
        await Assert.ThrowsAsync<FinancialSourceException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement(TestPdf())).FetchAsync(null, Broken, default));
        Assert.Equal(1, pdf.Calls);
    }

    [Fact]
    public async Task Changed_replacement_bytes_fail_closed()
    {
        var pdf = new Handler(request => request.RequestUri!.AbsoluteUri == Broken
            ? new(HttpStatusCode.Forbidden) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement([1, 2, 3])).FetchAsync(null, Broken, default));
    }

    [Fact]
    public async Task Reviewed_replacement_still_obeys_parent_cancellation()
    {
        using var stop = new CancellationTokenSource();
        var bytes = TestPdf();
        var pdf = new Handler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == Broken) return new(HttpStatusCode.Forbidden);
            stop.Cancel();
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement(bytes)).FetchAsync(null, Broken, stop.Token));
        Assert.Equal(2, pdf.Calls);
    }

    [Fact]
    public async Task Unsafe_replacement_is_never_requested()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.Forbidden));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement(TestPdf(), "http://127.0.0.1/private")).FetchAsync(null, Broken, default));
        Assert.Equal(1, pdf.Calls);
    }

    [Fact]
    public async Task Replacement_is_scoped_to_exact_source_url()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.Forbidden));
        await Assert.ThrowsAsync<FinancialSourceException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement(TestPdf(), source: Broken + "?other-issuer")).FetchAsync(null, Broken, default));
        Assert.Equal(1, pdf.Calls);
    }

    private const string Empty = """{"status":"success","data":{"type":"consolidated","time_period":"yearly","units_in":"crore","income_statement":[]}}""";
    [Theory]
    [InlineData("nov-2026/integris-medtech-limited-rhp_98912.html", "https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf", "b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d")]
    [InlineData("nov-2026/tmc-transformers-india-limited-rhp_103902.html", "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf", "42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1")]
    [InlineData("nov-2026/travelstack-tech-limited-rhp_103325.html", "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf", "450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57")]
    [InlineData("dec-2026/gujarat-victory-forgings-limited-rhp_80600.html", "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796200663505.pdf", "8983ff890880a8fd4cdbe73fda3fe497f60cbecaa189991d9a9a5005fefa3add")]
    [InlineData("dec-2026/appl-containers-limited-rhp_106220.html", "https://www.applcontainers.com/documents/investors-downloads/offer-documents/APPL_RHP_09.12.26_with_RFS.pdf", "5067b2f21451612b0aefb91e140ec3ab493dbb2c1ce2517f5d0bc3ced302c162")]
    public async Task Exact_reviewed_filing_skips_HTML_and_rejects_changed_PDF(string filing, string target, string hash)
    {
        var source = "https://www.sebi.gov.in/filings/public-issues/" + filing;
        var mapping = ReviewedRhpSources.Find(source)!;
        Assert.Equal(target, mapping.Url); Assert.Equal(hash, mapping.Sha256);
        var pdf = new Handler(request =>
        {
            Assert.Equal(target, request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) };
        });
        // Even configuration cannot replace the compiled reviewed tuple or its checksum.
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Service(new Handler(_ => throw new Exception()), pdf,
            Replacement(TestPdf(), "https://private.invalid/override.pdf", source)).FetchAsync(null, source, default, mapping.Slug));
        Assert.Contains("checksum mismatch", error.Message);
        Assert.Equal(1, pdf.Calls);
        foreach (var changed in new[] { source + "?other", source + "#other", source + "/", source.Replace("https:", "http:"),
            source.Replace("www.sebi.gov.in", "www.sebi.gov.in.evil.test"), source.Replace("https://", "https://user@"),
            source.Replace("-2026", "-2025"), source.Replace("/public-issues/", "/PUBLIC-ISSUES/"), target })
            Assert.Null(ReviewedRhpSources.Find(changed));
    }

    [Theory]
    [InlineData("https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf")]
    [InlineData("https://www.nuvama.com/wp-content/uploads/2026/11/TravelStack-RHP-27.11.2026.pdf")]
    [InlineData("https://www.applcontainers.com/documents/investors-downloads/offer-documents/APPL_RHP_09.12.26_with_RFS.pdf")]
    public async Task Reviewed_hosts_are_not_globally_allowed_even_for_direct_target_input(string target)
    {
        Assert.False(FinancialEnrichmentService.AllowedRhp(target));
        Assert.False(FinancialEnrichmentService.AllowedRhp(target + "?other"));
        var pdf = new Handler(_ => throw new Exception("Must not request unreviewed input"));
        var result = await Service(new Handler(_ => throw new Exception()), pdf).FetchAsync(null, target, default);
        Assert.Equal(FinancialCoverageStatus.Unavailable, result.Status);
        Assert.Empty(result.Rows); Assert.Equal(0, pdf.Calls);
    }

    [Fact]
    public async Task Unknown_filing_HTML_remains_failed_without_fallback_or_retry()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>unknown</html>") });
        var error = await Assert.ThrowsAsync<FinancialDocumentException>(() => Service(new Handler(_ => throw new Exception()), pdf)
            .FetchAsync(null, "https://www.sebi.gov.in/filings/public-issues/nov-2026/unknown_1.html", default));
        Assert.Equal(FinancialDocumentFailure.MissingPdfHeader, error.Reason);
        Assert.Equal(1, pdf.Calls);
    }

    [Fact]
    public async Task Reviewed_issuer_rejects_changed_source_and_never_prefers_unreviewed_provider_values()
    {
        var mapping = ReviewedRhpSources.FindIssuer("atomberg-technologies-limited-ipo")!;
        var api = new Handler(_ => throw new Exception("Reviewed facts must not use this provider table"));
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf()) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(api, pdf).FetchAsync("INE002A01018", mapping.SourceUrl + "?changed", default, mapping.Slug));
        Assert.Equal(0, api.Calls); Assert.Equal(0, pdf.Calls);
        // A changed PDF still fails checksum validation, even when provider financials are available.
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(api, pdf).FetchAsync("INE002A01018", mapping.SourceUrl, default, mapping.Slug));
        Assert.Equal(0, api.Calls); Assert.Equal(1, pdf.Calls);
    }

    [Fact]
    public async Task Reviewed_target_redirect_is_failure_without_following_location()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://private.invalid/redirect") } });
        var error = await Assert.ThrowsAsync<FinancialSourceException>(() => Service(new Handler(_ => throw new Exception()), pdf)
            .FetchAsync(null, "https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html", default, "integris-medtech-limited-ipo"));
        Assert.Equal(HttpStatusCode.Redirect, error.StatusCode); Assert.Equal(1, pdf.Calls);
    }

    [Fact]
    public async Task Reviewed_target_interruption_stops_after_one_retry()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new InterruptedStream()) });
        await Assert.ThrowsAsync<HttpIOException>(() => Service(new Handler(_ => throw new Exception()), pdf)
            .FetchAsync(null, "https://www.sebi.gov.in/filings/public-issues/nov-2026/travelstack-tech-limited-rhp_103325.html", default, "travelstack-tech-limited-ipo"));
        Assert.Equal(2, pdf.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tmc-transformers-india-limited-ipo")]
    [InlineData("integris-medtech-limited-ipo ")]
    public async Task Reviewed_mapping_requires_exact_issuer_identity_before_any_request(string? sourceId)
    {
        var api = new Handler(_ => throw new Exception("Must not request API"));
        var pdf = new Handler(_ => throw new Exception("Must not request PDF"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(api, pdf).FetchAsync("INE002A01018",
            "https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html", default, sourceId));
        Assert.Equal(0, api.Calls); Assert.Equal(0, pdf.Calls);
    }

    [Fact]
    public async Task Valid_unsupported_PDF_is_explicit_coverage_and_cannot_write_values()
    {
        var pdf = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf("Unsupported table layout; no inferred amounts")) });
        var result = await Service(new Handler(_ => throw new Exception()), pdf).FetchAsync(null, "https://assets.upstox.com/rhp.pdf", default);
        Assert.Equal(FinancialCoverageStatus.UnsupportedTables, result.Status);
        Assert.Empty(result.Rows);
        // Null data source proves empty coverage cannot even open a persistence connection.
        await new FinancialStore(null!).SaveAsync(Guid.NewGuid(), result.Rows, default);
        var reports = new List<string>();
        var batch = await FinancialBatch.RunAsync([new(Guid.NewGuid(), "unsupported", "unsupported")],
            (_, _) => Task.FromResult(new FinancialRefreshResult(result.Rows.Count, result.Status)), reports.Add, TimeSpan.Zero, default);
        Assert.Equal(new FinancialBatchResult(1, 0, 0, 0, 1), batch);
        Assert.Contains(reports, line => line.Contains("validated PDF; unsupported financial tables; existing values retained"));
        Assert.Contains(reports, line => line.Contains("1 unsupported tables; 0 failed"));
    }

    [Fact]
    public async Task Recognized_document_parser_rejection_remains_failure_not_unsupported_coverage()
    {
        var source = ReviewedRhpSources.Find("https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html")!;
        var error = Assert.Throws<InvalidDataException>(() => ReviewedRhpFinancialParser.TryParse(null!, source.Sha256, source.Url, At, default));
        var batch = await FinancialBatch.RunAsync([new(Guid.NewGuid(), source.Slug, source.Slug)],
            (_, _) => Task.FromException<FinancialRefreshResult>(error), _ => { }, TimeSpan.Zero, default);
        Assert.Equal(new FinancialBatchResult(1, 0, 0, 1, 0), batch);
    }

    private static IReadOnlyList<FinancialObservation> ParseTable(string text) => new RhpFinancialParser().Parse([new PdfPageText(12, text)], "https://assets.upstox.com/rhp.pdf", At);
    private static FinancialEnrichmentService Service(Handler api, Handler pdf, IConfiguration? configuration = null) => new(
        new UpstoxFinancialClient(new HttpClient(api), Options.Create(new UpstoxOptions { AnalyticsToken = "test-only" })),
        new HttpClient(pdf), new RhpFinancialParser(), new FinancialStore(null!), configuration ?? new ConfigurationBuilder().Build(), NullLogger<FinancialEnrichmentService>.Instance);
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; return Task.FromResult(response(request)); }
    }
}
