using IPOOnly.Scheduler.Documents;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using System.Net;
using System.Security.Cryptography;
using System.Diagnostics;

namespace IPOOnly.Scheduler.Financials;

public sealed class FinancialEnrichmentService(UpstoxFinancialClient upstox, HttpClient documents,
    RhpFinancialParser parser, FinancialStore store, IConfiguration configuration, ILogger<FinancialEnrichmentService> logger)
{
    public async Task EnrichAsync(Guid ipoId, UpstoxIpoSummary summary, UpstoxIpoDetail? detail, CancellationToken token)
    {
        if (!configuration.GetValue<bool>("Financials:Enabled")) return;
        try
        {
            if (await store.IsFreshAsync(ipoId, token)) return;
            var isin = detail?.Isin ?? summary.Isin;
            if (!string.IsNullOrWhiteSpace(detail?.Isin) && !string.IsNullOrWhiteSpace(summary.Isin) && detail.Isin != summary.Isin)
                throw new InvalidDataException("IPO identity mismatch.");
            if (detail is not null && detail.Id != summary.Id) throw new InvalidDataException("IPO identity mismatch.");
            var result = await FetchAsync(isin, detail?.RhpUrl, token, summary.Id);
            await store.SaveAsync(ipoId, result.Rows, token);
            logger.LogInformation("Financial enrichment: {Count} observations; coverage={Coverage} for {IpoId}.", result.Rows.Count, result.Status, ipoId);
        }
        catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // Do not log request headers, tokens or document contents.
            logger.LogWarning("Financial enrichment failed ({ErrorType}) for {IpoId}; last-known-good data retained.", error.GetType().Name, ipoId);
        }
    }

    public async Task<FinancialFetchResult> FetchAsync(string? isin, string? rhpUrl, CancellationToken token, string? sourceId = null)
    {
        if (ReviewedRhpSources.FindIssuer(sourceId) is { } issuer)
            ReviewedRhpSources.RequireSource(issuer.Slug, sourceId, rhpUrl);
        var reviewed = ReviewedRhpSources.Find(rhpUrl);
        if (reviewed is not null && !string.Equals(sourceId, reviewed.Slug, StringComparison.Ordinal))
            throw new InvalidDataException("Reviewed RHP issuer identity mismatch.");
        // Authentication/network/schema failures throw; only confirmed empty coverage invokes fallback.
        // Reviewed annual facts cannot be replaced by a newly available, unreviewed provider table.
        var rows = reviewed is not null || string.IsNullOrWhiteSpace(isin) ? [] : await upstox.FetchAsync(isin, token);
        if (FinancialValidation.Usable(rows)) return new(rows, FinancialCoverageStatus.Populated);
        if (!AllowedRhp(rhpUrl)) return new([], FinancialCoverageStatus.Unavailable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(reviewed is null ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(3));
        token = deadline.Token;
        var cacheDirectory = configuration["Financials:ReviewedPdfCacheDirectory"];
        var cache = reviewed is not null && ReviewedPdfCache.Eligible(reviewed.Slug) && !string.IsNullOrWhiteSpace(cacheDirectory)
            ? new ReviewedPdfCache(cacheDirectory, reviewed.Sha256) : null;
        if (cache is not null)
        {
            using var cached = await cache.ReadAsync(token);
            if (cached is not null)
            {
                var accepted = ParseDocument(cached, reviewed, reviewed!.Sha256, reviewed.Url, "application/pdf", token);
                ReviewedRhpSources.RequireCoverage(reviewed.Slug, accepted);
                logger.LogInformation("Reviewed PDF cache hit; complete checksum and financial coverage verified; no document request.");
                return accepted;
            }
        }
        // Known filing pages are never fetched; only the exact reviewed target is requested.
        using var primary = await documents.GetAsync(reviewed?.Url ?? rhpUrl, HttpCompletionOption.ResponseHeadersRead, token);
        var replacement = reviewed is null && primary.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            ? configuration.GetSection("Financials:RhpReplacements").GetChildren()
                .SingleOrDefault(x => string.Equals(x["SourceUrl"], rhpUrl, StringComparison.Ordinal))
            : null;
        var replacementUrl = replacement?["Url"];
        var expectedHash = reviewed?.Sha256 ?? replacement?["Sha256"];
        if (replacement is not null && (!AllowedRhp(replacementUrl) || expectedHash?.Length != 64
            || !expectedHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Invalid reviewed RHP replacement configuration.");
        // Official PDFs can be large and slower from hosted runners. Keep this
        // longer bounded window exclusive to checksum-reviewed replacements.
        if (replacement is not null) deadline.CancelAfter(TimeSpan.FromMinutes(3));
        using var alternate = replacement is null ? null
            : await documents.GetAsync(replacementUrl, HttpCompletionOption.ResponseHeadersRead, token);
        var response = alternate ?? primary;
        if (!response.IsSuccessStatusCode) throw new FinancialSourceException("RHP", response.StatusCode);
        var sourceUrl = reviewed?.Url ?? (alternate is null ? rhpUrl! : replacementUrl!);
        using var buffer = await DownloadAsync(response, sourceUrl, expectedHash is not null, token);
        string? actualHash = null;
        if (expectedHash is not null)
        {
            actualHash = Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Reviewed RHP replacement checksum mismatch.");
            if (reviewed is not null) logger.LogInformation("Using checksum-verified official PDF for an exactly reviewed filing page.");
            else logger.LogInformation("Using checksum-verified official RHP replacement after provider HTTP {Status}.", (int)primary.StatusCode);
        }
        var parsedDocument = ParseDocument(buffer, reviewed, actualHash, sourceUrl, response.Content.Headers.ContentType?.MediaType, token);
        if (cache is not null)
        {
            ReviewedRhpSources.RequireCoverage(reviewed!.Slug, parsedDocument);
            await cache.WriteAsync(buffer.ToArray(), token);
            logger.LogInformation("Reviewed PDF cache prepared after complete checksum and financial coverage verification.");
        }
        return parsedDocument;
    }

    private FinancialFetchResult ParseDocument(MemoryStream buffer, ReviewedRhpSource? reviewed,
        string? actualHash, string sourceUrl, string? mediaType, CancellationToken token)
    {
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (bytes[..Math.Min(1024, bytes.Length)].IndexOf("%PDF-"u8) < 0)
            throw new FinancialDocumentException(FinancialDocumentFailure.MissingPdfHeader, bytes,
                mediaType);
        buffer.Position = 0;
        var pages = new List<PdfPageText>();
        try
        {
            using var pdf = PdfDocument.Open(buffer);
            if (reviewed is not null)
            {
                var precise = ReviewedRhpFinancialParser.TryParse(pdf, actualHash!, sourceUrl, DateTimeOffset.UtcNow, token);
                if (precise is not null)
                {
                    if (!FinancialValidation.Usable(precise)) throw new InvalidDataException("Reviewed financial observations failed validation.");
                    return new(precise, FinancialCoverageStatus.Populated);
                }
            }
            foreach (var page in pdf.GetPages())
            {
                token.ThrowIfCancellationRequested();
                // Reconstruct line positions; flattening page.Text destroys financial column alignment.
                var lines = page.GetWords().GroupBy(x => Math.Round(x.BoundingBox.Bottom / 3) * 3)
                    .OrderByDescending(x => x.Key).Select(g => string.Join(" ", g.OrderBy(x => x.BoundingBox.Left).Select(x => x.Text)));
                pages.Add(new(page.Number, string.Join("\n", lines)));
            }
        }
        catch (PdfDocumentFormatException)
        {
            throw new FinancialDocumentException(FinancialDocumentFailure.InvalidPdf, bytes,
                mediaType);
        }
        var parsed = parser.Parse(pages, sourceUrl, DateTimeOffset.UtcNow);
        return FinancialValidation.Usable(parsed)
            ? new(parsed, FinancialCoverageStatus.Populated)
            : new([], FinancialCoverageStatus.UnsupportedTables);
    }

    private async Task<MemoryStream> DownloadAsync(HttpResponseMessage initial, string url, bool checksumReviewed, CancellationToken token)
    {
        const int maxBytes = 30 * 1024 * 1024;
        var elapsed = Stopwatch.StartNew();
        long transferredBytes = 0;
        var buffer = new MemoryStream();
        FinancialRangeResume? resume = null;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                using var request = attempt == 0 ? null : new HttpRequestMessage(HttpMethod.Get, url);
                if (resume is not null) resume.Apply(request!);
                using var retry = request is null ? null
                    : await documents.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                var response = retry ?? initial;
                if (!response.IsSuccessStatusCode) throw new FinancialSourceException("RHP", response.StatusCode);
                if (resume is not null) resume.Validate(response);
                else if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException("Unexpected RHP response status.");
                if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("RHP exceeds size limit.");
                var startingBytes = buffer.Length;
                Exception? readFailure = null;
                var stage = "OpenBody";
                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(token);
                    var chunk = new byte[16384];
                    while (true)
                    {
                        int count;
                        try { count = await stream.ReadAsync(chunk, token); }
                        catch (Exception error) when (error is IOException or OperationCanceledException)
                        {
                            // Preserve the original failure if disposing the stream also fails.
                            readFailure = error;
                            LogTransferFailure(error, "ReadBody", attempt + 1, buffer.Length,
                                response.Content.Headers.ContentLength, elapsed.ElapsedMilliseconds, token);
                            throw;
                        }
                        if (count == 0) break;
                        stage = "CopyBody";
                        if (buffer.Length + count > maxBytes || transferredBytes + count > maxBytes)
                            throw new InvalidDataException("RHP exceeds transfer size limit.");
                        buffer.Write(chunk, 0, count);
                        transferredBytes += count;
                    }
                    stage = "DisposeBody";
                    if (response.Content.Headers.ContentLength is { } expectedLength && expectedLength != buffer.Length - startingBytes)
                        throw new FinancialDocumentException(FinancialDocumentFailure.IncompleteDownload,
                            buffer.GetBuffer().AsSpan(0, (int)buffer.Length), response.Content.Headers.ContentType?.MediaType);
                    return buffer;
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                {
                    var failedDuringRead = ReferenceEquals(readFailure, error);
                    if (!failedDuringRead)
                        LogTransferFailure(error, readFailure is null ? stage : "DisposeBody", attempt + 1, buffer.Length,
                            response.Content.Headers.ContentLength, elapsed.ElapsedMilliseconds, token);
                    token.ThrowIfCancellationRequested();
                    if (!failedDuringRead || attempt != 0) throw;
                    resume = FinancialRangeResume.TryCreate(response, buffer, error, checksumReviewed, token);
                    if (resume is null)
                    {
                        if (!FinancialTransferPolicy.CanRetry(FinancialTransferPolicy.Classify(error, token))) throw;
                        buffer.SetLength(0);
                        buffer.Position = 0;
                    }
                    response.Dispose();
                    if (resume is null)
                        logger.LogWarning("RHP body read interrupted; retrying once within the original download deadline and byte budget.");
                    else
                        logger.LogWarning("RHP body read interrupted; resuming once from byte {Offset} within the original deadline and byte budget; full checksum required.", buffer.Length);
                    await Task.Delay(TimeSpan.FromSeconds(2), token);
                }
            }
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private void LogTransferFailure(Exception error, string stage, int attempt, long bufferedBytes,
        long? declaredLength, long elapsedMs, CancellationToken token)
    {
        var category = FinancialTransferPolicy.Classify(error, token);
        var retryEligible = stage == "ReadBody" && attempt == 1 && FinancialTransferPolicy.CanRetry(category);
        // Fixed enums/scalars only. Never pass the exception, URL, body or provider text to logging.
        logger.Log(retryEligible || category == FinancialTransferCategory.Cancelled ? LogLevel.Warning : LogLevel.Error,
            new EventId(2004, "SourceDiagnostic"),
            "RHP transfer interruption Stage={Stage} Attempt={Attempt} BufferedBytes={BufferedBytes} DeclaredLength={DeclaredLength} ElapsedMs={ElapsedMs} Category={Category} RetryEligible={RetryEligible} ExceptionChain={ExceptionChain}",
            stage, attempt, bufferedBytes, declaredLength, elapsedMs, category.ToString(), retryEligible, FinancialTransferPolicy.DiagnosticChain(error));
    }

    public static bool AllowedRhp(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && new[] { "assets.upstox.com", "www.sebi.gov.in", "www.nseindia.com", "nsearchives.nseindia.com", "www.bseindia.com", "www.bsesme.com" }.Contains(uri.Host);
}
