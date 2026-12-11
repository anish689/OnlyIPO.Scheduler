using System.Net;
using System.Security.Authentication;
using System.Text;
using IPOOnly.Scheduler.Financials;

namespace IPOOnly.Scheduler.Tests;

public sealed class FinancialRangeResumeTests
{
    [Theory]
    [InlineData("unreviewed")]
    [InlineData("no-range")]
    [InlineData("no-length")]
    [InlineData("no-validator")]
    [InlineData("weak-tag-only")]
    [InlineData("html")]
    [InlineData("encoded")]
    [InlineData("not-pdf")]
    [InlineData("empty")]
    [InlineData("complete")]
    [InlineData("tls")]
    [InlineData("timeout")]
    [InlineData("protocol")]
    [InlineData("wrapped-unknown")]
    [InlineData("cancelled")]
    public void Resume_requires_reviewed_partial_PDF_and_safe_response_metadata(string missing)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        response.Headers.AcceptRanges.Add("bytes");
        response.Content.Headers.ContentType = new("application/pdf");
        response.Content.Headers.ContentLength = 100;
        response.Content.Headers.LastModified = DateTimeOffset.UnixEpoch;
        using var buffer = new MemoryStream();
        buffer.Write(Encoding.ASCII.GetBytes(missing == "not-pdf" ? "<html>" : "%PDF-1.7"));
        Exception error = new IOException("never log this");
        using var stop = new CancellationTokenSource();
        switch (missing)
        {
            case "no-range": response.Headers.AcceptRanges.Clear(); break;
            case "no-length": response.Content.Headers.ContentLength = null; break;
            case "no-validator": response.Content.Headers.LastModified = null; break;
            case "weak-tag-only": response.Content.Headers.LastModified = null; response.Headers.ETag = new("\"v1\"", true); break;
            case "html": response.Content.Headers.ContentType = new("text/html"); break;
            case "encoded": response.Content.Headers.ContentEncoding.Add("gzip"); break;
            case "empty": buffer.SetLength(0); break;
            case "complete": response.Content.Headers.ContentLength = buffer.Length; break;
            case "tls": error = new IOException("private", new AuthenticationException()); break;
            case "timeout": error = new IOException("private", new TimeoutException()); break;
            case "protocol": error = new HttpIOException(HttpRequestError.HttpProtocolError); break;
            case "wrapped-unknown": error = new IOException("private", new IOException()); break;
            case "cancelled": stop.Cancel(); break;
        }
        Assert.Null(FinancialRangeResume.TryCreate(response, buffer, error, missing != "unreviewed", stop.Token));
    }
}
