using System.Security.Cryptography;

namespace IPOOnly.Scheduler.Financials;

public enum FinancialDocumentFailure { MissingPdfHeader, InvalidPdf, IncompleteDownload }

// Only fixed categories and a content fingerprint cross the logging boundary.
// Never include the URL, response body or PDF parser's untrusted exception message.
public sealed class FinancialDocumentException : Exception
{
    public FinancialDocumentFailure Reason { get; }
    public long ByteCount { get; }
    public string MediaKind { get; }
    public string Sha256 { get; }

    public FinancialDocumentException(FinancialDocumentFailure reason, ReadOnlySpan<byte> bytes, string? mediaType)
        : base("RHP document validation failed; existing values retained.")
    {
        Reason = reason;
        ByteCount = bytes.Length;
        MediaKind = mediaType?.ToLowerInvariant() switch
        {
            "application/pdf" => "pdf",
            "text/html" or "application/xhtml+xml" => "html",
            null => "unspecified",
            _ => "other"
        };
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
    }
}
