using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using IPOOnly.Scheduler.Financials;
using IPOOnly.Scheduler.Observability;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace IPOOnly.Scheduler.Tests;

public sealed class FinancialTransferTests
{
    private const string Source = "https://assets.upstox.com/fixture-rhp.pdf";
    private const string Target = "https://www.sebi.gov.in/sebi_data/fixture.pdf";
    private const string Private = "private-token https://private.invalid/?secret=private-token";
    private static readonly byte[] Partial = Encoding.UTF8.GetBytes("private-token-body");

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Eligible_read_failure_retries_exact_target_with_fresh_buffer_and_safe_first_evidence(bool reset, bool knownLength)
    {
        var bytes = Pdf(); var log = new Capture();
        var first = Content(new FaultingStream(() => Failure(reset)), knownLength ? bytes.Length : null);
        var handler = new Handler(attempt =>
        {
            if (attempt == 1) return new(HttpStatusCode.OK) { Content = first };
            Assert.True(first.Disposed);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        var result = await Service(handler, log, bytes).FetchAsync(null, Source, default);
        Assert.Equal(FinancialCoverageStatus.Populated, result.Status); Assert.Equal(4, result.Rows.Count);
        Assert.All(result.Rows, row => Assert.Equal(Target, row.SourceUrl));
        Assert.Equal(2, handler.DocumentRequests); // Checksum success also proves partial bytes were discarded.
        var diagnostic = Assert.Single(log.Diagnostics);
        Assert.Equal("ReadBody", diagnostic.Fields["Stage"]); Assert.Equal(1, diagnostic.Fields["Attempt"]);
        Assert.Equal((long)Partial.Length, diagnostic.Fields["BufferedBytes"]);
        Assert.Equal(knownLength ? (long?)bytes.Length : null, diagnostic.Fields["DeclaredLength"]);
        Assert.Equal(reset ? "ConnectionReset" : "ResponseEnded", diagnostic.Fields["Category"]);
        Assert.Equal(true, diagnostic.Fields["RetryEligible"]);
        Assert.True((long)diagnostic.Fields["ElapsedMs"]! >= 0);
        AssertSafe(log);
    }

    [Fact]
    public async Task Repeated_read_failure_stops_at_two_and_remains_failed_coverage()
    {
        var log = new Capture();
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = Content(new FaultingStream(() => Failure(true)), 100) });
        var error = await Assert.ThrowsAsync<IOException>(() => Service(handler, log, Pdf()).FetchAsync(null, Source, default));
        Assert.Equal(2, handler.DocumentRequests); Assert.Equal(2, log.Diagnostics.Count);
        Assert.Equal(new[] { 1, 2 }, log.Diagnostics.Select(item => (int)item.Fields["Attempt"]!));
        Assert.All(log.Diagnostics, item => Assert.Equal((long)Partial.Length, item.Fields["BufferedBytes"]));
        Assert.Equal(false, log.Diagnostics[1].Fields["RetryEligible"]);
        var batch = await FinancialBatch.RunAsync([new(Guid.NewGuid(), "fixture", "fixture")],
            (_, _) => Task.FromException<FinancialRefreshResult>(error), _ => { }, TimeSpan.Zero, default);
        Assert.Equal(new FinancialBatchResult(1, 0, 0, 1, 0), batch);
        Assert.Equal(1, await JobDiagnostics.RunAsync("--financials-once", () => Task.FromException<int>(error), log));
        Assert.Contains(log.Entries, item => item.Message.Contains("Outcome=failed"));
        AssertSafe(log);
    }

    [Fact]
    public async Task Unknown_IO_is_diagnostic_only_even_when_message_mentions_connection_reset()
    {
        var log = new Capture();
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = Content(new FaultingStream(() => new IOException(Private + " connection reset")), null) });
        await Assert.ThrowsAsync<IOException>(() => Service(handler, log, Pdf()).FetchAsync(null, Source, default));
        Assert.Equal(1, handler.DocumentRequests);
        var diagnostic = Assert.Single(log.Diagnostics);
        Assert.Equal("OtherIo", diagnostic.Fields["Category"]); Assert.Equal(false, diagnostic.Fields["RetryEligible"]);
        Assert.Null(diagnostic.Fields["DeclaredLength"]); AssertSafe(log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_is_not_retried_or_reported_as_transport_failure(bool wrappedAsIO)
    {
        using var stop = new CancellationTokenSource(); var log = new Capture();
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = Content(new FaultingStream(() =>
        { stop.Cancel(); return wrappedAsIO ? Failure(true) : new OperationCanceledException(Private, stop.Token); }), 100) });
        var code = await JobDiagnostics.RunAsync("--financials-once", async () =>
        { await Service(handler, log, Pdf()).FetchAsync(null, Source, stop.Token); return 0; }, log);
        Assert.Equal(1, code); Assert.Equal(1, handler.DocumentRequests);
        Assert.Equal("Cancelled", Assert.Single(log.Diagnostics).Fields["Category"]);
        Assert.Contains(log.Entries, item => item.Message.Contains("Outcome=cancelled")); AssertSafe(log);
    }

    [Fact]
    public async Task Cancellation_during_existing_delay_cannot_start_a_second_request()
    {
        using var stop = new CancellationTokenSource();
        var log = new Capture { OnMessage = message => { if (message.StartsWith("RHP body read interrupted")) stop.Cancel(); } };
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = Content(new FaultingStream(() => Failure(true)), 100) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler, log, Pdf()).FetchAsync(null, Source, stop.Token));
        Assert.Equal(1, handler.DocumentRequests); Assert.Single(log.Diagnostics); AssertSafe(log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_cancel_wins_over_aggregate_or_deep_chain_classification(bool deep)
    {
        using var stop = new CancellationTokenSource(); stop.Cancel();
        Exception error = Failure(true);
        if (deep) for (var i = 0; i < 10; i++) error = new IOException(Private, error);
        else error = new AggregateException(error);
        var category = FinancialTransferPolicy.Classify(error, stop.Token);
        Assert.Equal(FinancialTransferCategory.Cancelled, category);
        Assert.False(FinancialTransferPolicy.CanRetry(category));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Open_or_dispose_failure_cannot_retry_even_with_connection_reset(bool disposing)
    {
        var bytes = Pdf(); var log = new Capture();
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = disposing
            ? new StreamContent(new DisposeFailureStream(bytes)) : new OpenFailureContent() });
        await Assert.ThrowsAsync<IOException>(() => Service(handler, log, bytes).FetchAsync(null, Source, default));
        Assert.Equal(1, handler.DocumentRequests);
        var diagnostic = Assert.Single(log.Diagnostics);
        Assert.Equal(disposing ? "DisposeBody" : "OpenBody", diagnostic.Fields["Stage"]);
        Assert.Equal(false, diagnostic.Fields["RetryEligible"]); AssertSafe(log);
    }

    [Fact]
    public async Task Second_response_checksum_failure_cannot_trigger_another_request()
    {
        var bytes = Pdf(); var log = new Capture();
        var handler = new Handler(attempt => new(HttpStatusCode.OK) { Content = attempt == 1
            ? Content(new FaultingStream(() => Failure(false)), bytes.Length)
            : new ByteArrayContent(bytes.Concat(new byte[] { 32 }).ToArray()) });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler, log, bytes).FetchAsync(null, Source, default));
        Assert.Contains("checksum mismatch", error.Message); Assert.Equal(2, handler.DocumentRequests);
        Assert.Single(log.Diagnostics); AssertSafe(log);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task HTTP_status_is_not_a_body_retry(HttpStatusCode status)
    {
        var log = new Capture(); var handler = new Handler(_ => new(status));
        var error = await Assert.ThrowsAsync<FinancialSourceException>(() => Service(handler, log, Pdf()).FetchAsync(null, Source, default));
        Assert.Equal(status, error.StatusCode); Assert.Equal(1, handler.DocumentRequests); Assert.Empty(log.Diagnostics);
    }

    [Fact]
    public async Task Discarded_partial_body_still_counts_toward_total_transfer_budget()
    {
        var log = new Capture();
        var handler = new Handler(attempt => new(HttpStatusCode.OK) { Content = attempt == 1
            ? Content(new PrefixFailureStream(16 * 1024 * 1024), null)
            : new ByteArrayContent(new byte[15 * 1024 * 1024]) });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler, log, Pdf()).FetchAsync(null, Source, default));
        Assert.Contains("transfer size limit", error.Message);
        Assert.Equal(2, handler.DocumentRequests);
        Assert.Equal(16L * 1024 * 1024, Assert.Single(log.Diagnostics).Fields["BufferedBytes"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reviewed_partial_PDF_resumes_once_and_verifies_complete_checksum(bool strongTag)
    {
        var bytes = Pdf(); var log = new Capture();
        var handler = new Handler(attempt => attempt == 1 ? PartialPdf(bytes, strongTag)
            : RemainingPdf(bytes, strongTag), request =>
        {
            if (request.Headers.Range is null) return;
            Assert.Equal("bytes=37-" + (bytes.Length - 1), request.Headers.Range.ToString());
            Assert.Equal(strongTag ? "\"fixture-v1\"" : "Thu, 10 Dec 2026 00:00:00 GMT", request.Headers.IfRange!.ToString());
        });
        var result = await Service(handler, log, bytes).FetchAsync(null, Source, default);
        Assert.Equal(FinancialCoverageStatus.Populated, result.Status);
        Assert.Equal(4, result.Rows.Count); Assert.Equal(2, handler.DocumentRequests);
        Assert.Contains(log.Entries, entry => entry.Message.Contains("resuming once from byte 37"));
        AssertSafe(log);
    }

    [Theory]
    [InlineData("ignored")]
    [InlineData("wrong-start")]
    [InlineData("wrong-total")]
    [InlineData("wrong-length")]
    [InlineData("changed-date")]
    [InlineData("changed-etag")]
    [InlineData("encoded")]
    [InlineData("wrong-type")]
    [InlineData("bad-checksum")]
    public async Task Resume_rejects_changed_or_malformed_content_without_third_request(string fault)
    {
        var bytes = Pdf(); var log = new Capture(); var strong = fault == "changed-etag";
        var handler = new Handler(attempt =>
        {
            if (attempt == 1) return PartialPdf(bytes, strong);
            var response = RemainingPdf(bytes, strong);
            switch (fault)
            {
                case "ignored": response.StatusCode = HttpStatusCode.OK; break;
                case "wrong-start": response.Content.Headers.ContentRange = new(38, bytes.Length - 1, bytes.Length); break;
                case "wrong-total": response.Content.Headers.ContentRange = new(37, bytes.Length - 1, bytes.Length + 1); break;
                case "wrong-length": response.Content.Headers.ContentLength--; break;
                case "changed-date": response.Content.Headers.LastModified = DateTimeOffset.UnixEpoch; break;
                case "changed-etag": response.Headers.ETag = new("\"fixture-v2\""); break;
                case "encoded": response.Content.Headers.ContentEncoding.Add("gzip"); break;
                case "wrong-type": response.Content.Headers.ContentType = new("text/html"); break;
                case "bad-checksum":
                    var changed = bytes.ToArray(); changed[^1] ^= 1;
                    response = RemainingPdf(changed, false); break;
            }
            return response;
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler, log, bytes).FetchAsync(null, Source, default));
        Assert.Contains(fault == "bad-checksum" ? "checksum mismatch" : "range response", error.Message);
        Assert.Equal(2, handler.DocumentRequests); AssertSafe(log);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Resume_denial_stops_immediately(HttpStatusCode status)
    {
        var bytes = Pdf(); var log = new Capture();
        var handler = new Handler(attempt => attempt == 1 ? PartialPdf(bytes, false) : new(status));
        var error = await Assert.ThrowsAsync<FinancialSourceException>(() => Service(handler, log, bytes).FetchAsync(null, Source, default));
        Assert.Equal(status, error.StatusCode); Assert.Equal(2, handler.DocumentRequests); AssertSafe(log);
    }

    [Fact]
    public async Task A_second_interruption_does_not_resume_again()
    {
        var bytes = Pdf(); var log = new Capture();
        var handler = new Handler(attempt =>
        {
            if (attempt == 1) return PartialPdf(bytes, false);
            var response = RemainingPdf(bytes, false);
            var headers = response.Content.Headers.ToArray();
            response.Content = new StreamContent(new PlainInterruptedPdf(bytes[37..74]));
            foreach (var header in headers) response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content.Headers.ContentLength = bytes.Length - 37;
            return response;
        });
        await Assert.ThrowsAsync<IOException>(() => Service(handler, log, bytes).FetchAsync(null, Source, default));
        Assert.Equal(2, handler.DocumentRequests); Assert.Equal(2, log.Diagnostics.Count); AssertSafe(log);
    }

    [Fact]
    public async Task Cancellation_during_resume_delay_prevents_second_request()
    {
        using var stop = new CancellationTokenSource(); var bytes = Pdf();
        var log = new Capture { OnMessage = message => { if (message.Contains("resuming once")) stop.Cancel(); } };
        var handler = new Handler(_ => PartialPdf(bytes, false));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler, log, bytes).FetchAsync(null, Source, stop.Token));
        Assert.Equal(1, handler.DocumentRequests); AssertSafe(log);
    }

    private static HttpResponseMessage PartialPdf(byte[] bytes, bool strongTag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = Content(new PlainInterruptedPdf(bytes[..37]), bytes.Length) };
        response.Headers.AcceptRanges.Add("bytes");
        PdfHeaders(response, strongTag); return response;
    }
    private static HttpResponseMessage RemainingPdf(byte[] bytes, bool strongTag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[37..]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(37, bytes.Length - 1, bytes.Length);
        PdfHeaders(response, strongTag); return response;
    }
    private static void PdfHeaders(HttpResponseMessage response, bool strongTag)
    {
        response.Content.Headers.ContentType = new("application/pdf");
        response.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        if (strongTag) response.Headers.ETag = new("\"fixture-v1\"");
    }
    private sealed class PlainInterruptedPdf(byte[] prefix) : MemoryStream(prefix)
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == Length) throw new IOException(Private);
            return base.ReadAsync(buffer, token);
        }
    }

    private static IOException Failure(bool reset) => reset
        ? new IOException(Private, new SocketException((int)SocketError.ConnectionReset))
        : new HttpIOException(HttpRequestError.ResponseEnded, Private);
    private static TrackingContent Content(Stream stream, long? declared) { var content = new TrackingContent(stream); content.Headers.ContentLength = declared; return content; }
    private static FinancialEnrichmentService Service(Handler handler, Capture log, byte[] expected) => new(
        new UpstoxFinancialClient(new HttpClient(new RejectProvider()), Options.Create(new UpstoxOptions { AnalyticsToken = "unused-test-only" })),
        new HttpClient(handler), new RhpFinancialParser(), new FinancialStore(null!),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Financials:RhpReplacements:0:SourceUrl"] = Source, ["Financials:RhpReplacements:0:Url"] = Target,
            ["Financials:RhpReplacements:0:Sha256"] = Convert.ToHexString(SHA256.HashData(expected)) }).Build(), log);
    private static byte[] Pdf()
    {
        var pdf = new PdfDocumentBuilder(); var font = pdf.AddStandard14Font(Standard14Font.Helvetica); var page = pdf.AddPage(PageSize.A4);
        var lines = new[] { "Restated standalone statement of profit and loss", "INR in crore", "Years ended March 31, 2025 March 31, 2024", "Revenue from operations 100.00 80.00", "Profit after tax -2.00 0.00" };
        for (var i = 0; i < lines.Length; i++) page.AddText(lines[i], 10, new PdfPoint(30, 750 - i * 24), font);
        return pdf.Build();
    }
    private static void AssertSafe(Capture log) => Assert.All(log.Entries, item =>
    { Assert.Null(item.Exception); Assert.DoesNotContain("private-token", item.Message); Assert.DoesNotContain("private.invalid", item.Message); });
    private sealed class Handler(Func<int, HttpResponseMessage> respond, Action<HttpRequestMessage>? inspect = null) : HttpMessageHandler
    {
        public int DocumentRequests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsoluteUri == Source) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            Assert.Equal(Target, request.RequestUri.AbsoluteUri);
            inspect?.Invoke(request);
            return Task.FromResult(respond(++DocumentRequests));
        }
    }
    private sealed class RejectProvider : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new Exception("No provider requests allowed"); }
    private sealed class TrackingContent(Stream stream) : StreamContent(stream)
    { public bool Disposed { get; private set; } protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); } }
    private sealed class FaultingStream(Func<Exception> fail) : MemoryStream
    {
        private bool started;
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        { if (started) throw fail(); started = true; Partial.CopyTo(buffer); return ValueTask.FromResult(Partial.Length); }
    }
    private sealed class DisposeFailureStream(byte[] bytes) : MemoryStream(bytes)
    { public override ValueTask DisposeAsync() => ValueTask.FromException(Failure(true)); }
    private sealed class PrefixFailureStream(int size) : MemoryStream(new byte[size])
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == Length) throw Failure(false);
            return base.ReadAsync(buffer, token);
        }
    }
    private sealed class OpenFailureContent : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromException<Stream>(Failure(true));
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken token) => Task.FromException<Stream>(Failure(true));
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.FromException(Failure(true));
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
    private sealed record Entry(EventId Id, string Message, Dictionary<string, object?> Fields, Exception? Exception);
    private sealed class Capture : ILogger<FinancialEnrichmentService>
    {
        public List<Entry> Entries { get; } = [];
        public List<Entry> Diagnostics => Entries.Where(item => item.Id.Name == "SourceDiagnostic").ToList();
        public Action<string>? OnMessage { get; init; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            var message = format(state, exception);
            Entries.Add(new(id, message, ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(item => item.Key, item => item.Value), exception));
            OnMessage?.Invoke(message);
        }
    }
}
