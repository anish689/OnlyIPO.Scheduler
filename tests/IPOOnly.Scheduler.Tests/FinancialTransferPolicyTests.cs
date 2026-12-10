using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using IPOOnly.Scheduler.Financials;

namespace IPOOnly.Scheduler.Tests;

public sealed class FinancialTransferPolicyTests
{
    [Fact]
    public void Transfer_diagnostics_expose_only_bounded_framework_categories()
    {
        var error = new IOException("private-url?token=secret", new EndOfStreamException("private-body"));
        var result = FinancialTransferPolicy.DiagnosticChain(error);
        Assert.Equal("Io:0x80131620>EndOfStream", result);
        Assert.DoesNotContain("private", result);
        Assert.DoesNotContain("secret", result);
        Exception deep = error;
        for (var i = 0; i < 12; i++) deep = new Exception("secret", deep);
        Assert.Equal(8, FinancialTransferPolicy.DiagnosticChain(deep).Split('>').Length);
        Assert.False(FinancialTransferPolicy.CanRetry(FinancialTransferPolicy.Classify(error, default)));
    }

    [Fact]
    public void Confirmed_body_end_or_wrapped_connection_reset_is_eligible()
    {
        Assert.Equal(FinancialTransferCategory.ResponseEnded, FinancialTransferPolicy.Classify(
            new HttpIOException(HttpRequestError.ResponseEnded, "body ended"), default));
        Assert.Equal(FinancialTransferCategory.ConnectionReset, FinancialTransferPolicy.Classify(
            new IOException("read failed", Reset()), default));
        Assert.True(FinancialTransferPolicy.CanRetry(FinancialTransferCategory.ResponseEnded));
        Assert.True(FinancialTransferPolicy.CanRetry(FinancialTransferCategory.ConnectionReset));
    }

    [Theory]
    [MemberData(nameof(NonRetryableErrors))]
    public void Denial_timeout_tls_protocol_and_unknown_errors_are_not_retryable(Exception error)
    {
        Assert.False(FinancialTransferPolicy.CanRetry(FinancialTransferPolicy.Classify(error, default)));
    }

    public static IEnumerable<object[]> NonRetryableErrors()
    {
        yield return [new IOException("connection reset by peer; ResponseEnded")];
        yield return [new IOException("read", new SocketException((int)SocketError.ConnectionAborted))];
        yield return [new IOException("read", new SocketException((int)SocketError.TimedOut))];
        yield return [new IOException("read", new TimeoutException("timeout", Reset()))];
        yield return [new IOException("read", new OperationCanceledException("cancelled", Reset()))];
        yield return [new IOException("read", new AuthenticationException("tls", Reset()))];
        yield return [new IOException("read", new HttpRequestException(HttpRequestError.SecureConnectionError, "tls", Reset()))];
        yield return [new IOException("read", new HttpRequestException(HttpRequestError.HttpProtocolError, "protocol", Reset()))];
        yield return [new HttpIOException(HttpRequestError.InvalidResponse, "invalid", Reset())];
        yield return [new HttpIOException(HttpRequestError.ResponseEnded, "end", new TimeoutException())];
        yield return [new HttpIOException(HttpRequestError.ResponseEnded, "end", new AuthenticationException())];
        yield return [new HttpIOException(HttpRequestError.ResponseEnded, "end", new OperationCanceledException())];
        yield return [new IOException("read", new HttpRequestException("denied", Reset(), HttpStatusCode.Forbidden))];
        yield return [new IOException("read", new HttpRequestException("limited", Reset(), HttpStatusCode.TooManyRequests))];
        yield return [new IOException("read", new HttpRequestException("failed", Reset(), HttpStatusCode.ServiceUnavailable))];
        yield return [new HttpRequestException(HttpRequestError.ConnectionError, "request phase", Reset())];
        yield return [new AggregateException(new HttpIOException(HttpRequestError.ResponseEnded, "ended"))];
        Exception deep = Reset();
        for (var i = 0; i < 9; i++) deep = new IOException("wrapper", deep);
        yield return [deep];
    }

    [Fact]
    public void Cancelled_budget_overrides_an_otherwise_retryable_interruption()
    {
        var result = FinancialTransferPolicy.Classify(
            new HttpIOException(HttpRequestError.ResponseEnded, "body ended"), new CancellationToken(true));
        Assert.Equal(FinancialTransferCategory.Cancelled, result);
        Assert.False(FinancialTransferPolicy.CanRetry(result));
        Assert.Equal(FinancialTransferCategory.Cancelled, FinancialTransferPolicy.Classify(
            new AggregateException(new IOException("unknown")), new CancellationToken(true)));
    }

    private static SocketException Reset() => new((int)SocketError.ConnectionReset);
}
