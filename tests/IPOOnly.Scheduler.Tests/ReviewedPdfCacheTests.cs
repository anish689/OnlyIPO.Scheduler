using System.Security.Cryptography;
using IPOOnly.Scheduler.Financials;

namespace IPOOnly.Scheduler.Tests;

public sealed class ReviewedPdfCacheTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "reviewed-pdf-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Pdf = "%PDF-1.7\npublic test fixture\n%%EOF"u8.ToArray();
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Fact]
    public async Task Complete_verified_content_round_trips_without_temporary_files()
    {
        var cache = new ReviewedPdfCache(directory, Hash(Pdf));
        Assert.Null(await cache.ReadAsync(default));
        await cache.WriteAsync(Pdf, default);
        using var read = await cache.ReadAsync(default);
        Assert.Equal(Pdf, read!.ToArray());
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task Corrupted_or_wrong_content_fails_and_is_not_replaced()
    {
        var cache = new ReviewedPdfCache(directory, Hash(Pdf));
        await cache.WriteAsync(Pdf, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.WriteAsync("not a PDF"u8.ToArray(), default));
        var path = Path.Combine(directory, Hash(Pdf) + ".pdf");
        Assert.Equal(Pdf, await File.ReadAllBytesAsync(path));
        await File.WriteAllTextAsync(path, "%PDF-tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.ReadAsync(default));
    }

    [Fact]
    public async Task Empty_oversized_or_non_pdf_files_are_rejected_before_use()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Hash(Pdf) + ".pdf");
        var cache = new ReviewedPdfCache(directory, Hash(Pdf));
        await File.WriteAllBytesAsync(path, []);
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.ReadAsync(default));
        await using (var file = File.OpenWrite(path)) file.SetLength(ReviewedPdfCache.MaxBytes + 1L);
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.ReadAsync(default));
        var html = "<html>error</html>"u8.ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(() => new ReviewedPdfCache(directory, Hash(html)).WriteAsync(html, default));
    }

    [Fact]
    public async Task Cancellation_does_not_write_or_read()
    {
        var cache = new ReviewedPdfCache(directory, Hash(Pdf));
        var token = new CancellationToken(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => cache.WriteAsync(Pdf, token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => cache.ReadAsync(token));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task Linked_files_cannot_be_read_or_overwritten()
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "unrelated"); await File.WriteAllBytesAsync(target, Pdf);
        var path = Path.Combine(directory, Hash(Pdf) + ".pdf"); File.CreateSymbolicLink(path, target);
        var cache = new ReviewedPdfCache(directory, Hash(Pdf));
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.ReadAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.WriteAsync(Pdf, default));
        Assert.Equal(Pdf, await File.ReadAllBytesAsync(target));
    }

    [Theory]
    [InlineData("../source.pdf")]
    [InlineData("")]
    [InlineData("https://example.com/doc.pdf")]
    public void Untrusted_names_cannot_be_cache_paths(string value) =>
        Assert.Throws<InvalidDataException>(() => new ReviewedPdfCache(directory, value));

    [Fact]
    public void Only_six_reviewed_issuers_are_eligible()
    {
        Assert.True(ReviewedPdfCache.Eligible("atomberg-technologies-limited-ipo"));
        Assert.True(ReviewedPdfCache.Eligible("social-worth-technologies-limited-ipo"));
        Assert.True(ReviewedPdfCache.Eligible("oyo-ipo"));
        Assert.True(ReviewedPdfCache.Eligible("govindah-nutrition-limited-ipo"));
        Assert.True(ReviewedPdfCache.Eligible("appl-containers-limited-ipo"));
        Assert.True(ReviewedPdfCache.Eligible("tmc-transformers-india-limited-ipo"));
        Assert.False(ReviewedPdfCache.Eligible("tmc-transformers-india-limited-ipo-copy"));
        Assert.False(ReviewedPdfCache.Eligible("integris-medtech-limited-ipo"));
        Assert.False(ReviewedPdfCache.Eligible("arbitrary"));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
