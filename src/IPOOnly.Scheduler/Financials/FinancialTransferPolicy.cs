using System.Net.Sockets;
using System.Security.Authentication;

namespace IPOOnly.Scheduler.Financials;

internal enum FinancialTransferCategory { Cancelled, Timeout, TlsAuthentication, HttpStatus, Protocol, ResponseEnded, ConnectionReset, OtherIo }

internal static class FinancialTransferPolicy
{
    internal static FinancialTransferCategory Classify(Exception error, CancellationToken token)
    {
        if (token.IsCancellationRequested) return FinancialTransferCategory.Cancelled;
        var chain = new List<Exception>();
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            // Unknown/multi-error chains fail closed; never classify from message text.
            if (chain.Count == 8 || current is AggregateException) return FinancialTransferCategory.OtherIo;
            chain.Add(current);
        }
        if (chain.Any(item => item is OperationCanceledException)) return FinancialTransferCategory.Cancelled;
        if (chain.Any(item => item is TimeoutException or SocketException { SocketErrorCode: SocketError.TimedOut })) return FinancialTransferCategory.Timeout;
        if (chain.Any(item => item is AuthenticationException
            or HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
            or HttpIOException { HttpRequestError: HttpRequestError.SecureConnectionError })) return FinancialTransferCategory.TlsAuthentication;
        if (chain.Any(item => item is HttpRequestException { StatusCode: not null })) return FinancialTransferCategory.HttpStatus;
        if (chain.Any(item => item is HttpRequestException { HttpRequestError: not (HttpRequestError.ConnectionError or HttpRequestError.Unknown) }
            or HttpIOException { HttpRequestError: not HttpRequestError.ResponseEnded })) return FinancialTransferCategory.Protocol;
        if (chain.Any(item => item is HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded })) return FinancialTransferCategory.ResponseEnded;
        if (error is IOException && chain.Any(item => item is SocketException { SocketErrorCode: SocketError.ConnectionReset })) return FinancialTransferCategory.ConnectionReset;
        return FinancialTransferCategory.OtherIo;
    }

    internal static bool CanRetry(FinancialTransferCategory category) =>
        category is FinancialTransferCategory.ResponseEnded or FinancialTransferCategory.ConnectionReset;

    // Fixed framework categories/codes only; exception messages, filenames and URLs are never emitted.
    internal static string DiagnosticChain(Exception error)
    {
        var parts = new List<string>();
        for (Exception? current = error; current is not null && parts.Count < 8; current = current.InnerException)
            parts.Add(current switch {
                SocketException socket => $"Socket:{socket.SocketErrorCode}",
                HttpIOException http => $"HttpIo:{http.HttpRequestError}",
                HttpRequestException http => $"HttpRequest:{http.HttpRequestError}",
                AuthenticationException => "TlsAuthentication",
                OperationCanceledException => "Cancelled",
                TimeoutException => "Timeout",
                EndOfStreamException => "EndOfStream",
                IOException io => $"Io:0x{io.HResult:X8}",
                _ => "Other"
            });
        return string.Join(">", parts);
    }
}
