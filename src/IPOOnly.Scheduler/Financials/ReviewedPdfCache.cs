using System.Security.Cryptography;

namespace IPOOnly.Scheduler.Financials;

// Public, immutable reviewed documents only. Never store requests, credentials or database output.
internal sealed class ReviewedPdfCache
{
    internal const int MaxBytes = 30 * 1024 * 1024;
    private readonly string directory;
    private readonly string path;
    private readonly string expectedHash;

    internal static bool Eligible(string slug) => slug is "atomberg-technologies-limited-ipo"
        or "social-worth-technologies-limited-ipo" or "oyo-ipo" or "govindah-nutrition-limited-ipo" or "appl-containers-limited-ipo"
        or "tmc-transformers-india-limited-ipo";

    internal ReviewedPdfCache(string directory, string expectedHash)
    {
        if (!Path.IsPathFullyQualified(directory) || expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid reviewed PDF cache configuration.");
        this.directory = directory;
        this.expectedHash = expectedHash.ToLowerInvariant();
        path = Path.Combine(directory, this.expectedHash + ".pdf");
    }

    internal async Task<MemoryStream?> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RejectLink(directory);
        if (!File.Exists(path)) return null;
        RejectLink(path);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Reviewed PDF cache size mismatch.");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, token);
        if (file.ReadByte() != -1) throw new InvalidDataException("Reviewed PDF cache changed while reading.");
        Validate(bytes);
        return new MemoryStream(bytes, 0, bytes.Length, false, true);
    }

    internal async Task WriteAsync(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate(bytes);
        RejectLink(directory);
        Directory.CreateDirectory(directory);
        RejectLink(path);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void Validate(byte[] bytes)
    {
        if (bytes.Length is <= 0 or > MaxBytes
            || bytes.AsSpan(0, Math.Min(1024, bytes.Length)).IndexOf("%PDF-"u8) < 0
            || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Reviewed PDF cache checksum or format mismatch.");
    }

    private static void RejectLink(string target)
    {
        if ((File.Exists(target) || Directory.Exists(target)) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Reviewed PDF cache links are not allowed.");
    }
}
