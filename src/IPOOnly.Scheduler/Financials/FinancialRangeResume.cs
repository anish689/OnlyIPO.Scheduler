using System.Net;
using System.Net.Http.Headers;

namespace IPOOnly.Scheduler.Financials;

// A conditional byte-range continuation, never an alternative host or a denial retry.
internal sealed record FinancialRangeResume(long Offset, long Length, EntityTagHeaderValue? ETag, DateTimeOffset? Modified)
{
    internal static FinancialRangeResume? TryCreate(HttpResponseMessage response, MemoryStream buffer,
        Exception error, bool checksumReviewed, CancellationToken token)
    {
        var category = FinancialTransferPolicy.Classify(error, token);
        var plainReadIo = category == FinancialTransferCategory.OtherIo
            && error.GetType() == typeof(IOException) && error.InnerException is null;
        if (!checksumReviewed || token.IsCancellationRequested
            || !(plainReadIo || FinancialTransferPolicy.CanRetry(category))
            || response.StatusCode != HttpStatusCode.OK
            || !response.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase)
            || response.Content.Headers.ContentType?.MediaType != "application/pdf"
            || response.Content.Headers.ContentEncoding.Count != 0
            || response.Content.Headers.ContentLength is not { } length
            || buffer.Length < 5 || buffer.Length >= length
            || buffer.GetBuffer().AsSpan(0, (int)Math.Min(1024, buffer.Length)).IndexOf("%PDF-"u8) < 0)
            return null;
        var tag = response.Headers.ETag is { IsWeak: false } strong ? strong : null;
        var modified = response.Content.Headers.LastModified;
        return tag is null && modified is null ? null : new(buffer.Length, length, tag, modified);
    }

    internal void Apply(HttpRequestMessage request)
    {
        request.Headers.Range = new RangeHeaderValue(Offset, Length - 1);
        request.Headers.IfRange = ETag is not null ? new RangeConditionHeaderValue(ETag) : new RangeConditionHeaderValue(Modified!.Value);
    }

    internal void Validate(HttpResponseMessage response)
    {
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent
            || range?.Unit != "bytes" || range.From != Offset || range.To != Length - 1 || range.Length != Length
            || response.Content.Headers.ContentLength != Length - Offset
            || response.Content.Headers.ContentType?.MediaType != "application/pdf"
            || response.Content.Headers.ContentEncoding.Count != 0
            || (ETag is not null ? !ETag.Equals(response.Headers.ETag) : response.Content.Headers.LastModified != Modified))
            throw new InvalidDataException("RHP range response does not match the original document.");
    }
}
