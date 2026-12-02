using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using IPOOnly.Scheduler.Financials;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class FinancialSourceMetadataTests
{
    private const string Slug = "integris-medtech-limited-ipo";
    private const string Issuer = "Integris Medtech IPO";
    private const string Filing = "https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html";
    private const string Staging = "Host=aws-0-ap-southeast-1.pooler.supabase.com;Port=5432;Database=postgres;Username=onlyipo_scheduler.khkmdkyepgktwuqhvqwt;Password=private-test-only;SSL Mode=VerifyFull;Root Certificate=/tmp/onlyipo-supabase-ca.crt";
    private static readonly DateTimeOffset Captured = DateTimeOffset.Parse("2026-12-02T04:20:29Z");

    [Theory]
    [InlineData(Filing, "sebi_filing_page")]
    [InlineData("https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf", "pdf_candidate")]
    [InlineData("https://www.sebi.gov.in/sebi_data/commondocs/dec-2026/Integris%20Medtech%20Limited-p_p.PDF", "pdf_candidate")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/Issuer-RHP.pdf", "pdf_candidate")]
    public void Public_document_paths_are_classified_without_fetching(string url, string kind)
    {
        var row = Describe(url);
        Assert.Equal("review_required", row.EvidenceState);
        Assert.Equal(kind, row.PathKind);
        Assert.Equal(new Uri(url).Host, row.PublicHost);
        Assert.Equal(new Uri(url).AbsolutePath, row.PublicPath);
        Assert.Equal(Hash(url), row.SourceUrlSha256);
    }

    [Theory]
    [InlineData(Filing + "?token=private-token")]
    [InlineData(Filing + "#private-token")]
    [InlineData(Filing + "?")]
    [InlineData("https://private-token@www.sebi.gov.in/sebi_data/attachdocs/nov-2026/123.pdf")]
    [InlineData("http://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/private-token.pdf")]
    [InlineData("https://www.sebi.gov.in.evil.invalid/sebi_data/attachdocs/nov-2026/private-token.pdf")]
    [InlineData("https://www.sebi.gov.in:444/sebi_data/attachdocs/nov-2026/private-token.pdf")]
    [InlineData("https://www.sebi.gov.in/private/private-token.pdf")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/../private-token.pdf")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/%2e%2e/private-token.pdf")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/private-token%3Fsecret.pdf")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/private-token%252fsecret.pdf")]
    [InlineData("https://assets.upstox.com/ipo/documents/rhp/private-token\n.pdf")]
    [InlineData("https://127.0.0.1/private-token.pdf")]
    [InlineData("private-token")]
    public void Unsafe_or_unrecognized_urls_are_hash_only(string url)
    {
        var row = Describe(url);
        Assert.Equal("url_withheld", row.EvidenceState);
        Assert.Null(row.PublicHost); Assert.Null(row.PublicPath); Assert.Null(row.PathKind);
        Assert.Equal(Hash(url), row.SourceUrlSha256);
        Assert.DoesNotContain("private-token", JsonSerializer.Serialize(row));
    }

    [Fact]
    public void Identity_fields_are_never_echoed_and_unknown_issuers_fail_closed()
    {
        var row = FinancialSourceMetadata.Describe(Slug, true, Captured, "private-token", "private-token", "private-token", Filing);
        Assert.Equal("identity_mismatch", row.EvidenceState);
        Assert.Null(row.PublicPath);
        Assert.DoesNotContain("private-token", JsonSerializer.Serialize(row));
        Assert.Throws<InvalidDataException>(() => FinancialSourceMetadata.Describe("private-token", true, Captured, Slug, Slug, Issuer, Filing));
        Assert.Equal("identity_mismatch", FinancialSourceMetadata.Describe(Slug, true, Captured, Slug, Slug, "Other issuer", Filing).EvidenceState);
    }

    [Fact]
    public void Missing_and_oversized_metadata_is_explicit_without_raw_output()
    {
        Assert.Equal("missing_ipo", FinancialSourceMetadata.Describe(Slug, false, null, null, null, null, null).EvidenceState);
        Assert.Equal("missing_detail_snapshot", FinancialSourceMetadata.Describe(Slug, true, null, null, null, null, null).EvidenceState);
        Assert.Equal("missing_rhp_url", Describe(null).EvidenceState);
        var oversized = Describe("private-token" + new string('x', 8192));
        Assert.Equal("url_oversized", oversized.EvidenceState);
        Assert.Null(oversized.SourceUrlSha256); Assert.Null(oversized.PublicPath);
    }

    [Fact]
    public void Diagnostic_invocation_cannot_mix_with_writes_or_select_another_environment()
    {
        FinancialSourceMetadata.ValidateInvocation([FinancialSourceMetadata.Mode], "Staging");
        foreach (var environment in new string?[] { null, "Production", "Development", "private-token" })
            Assert.Throws<InvalidOperationException>(() => FinancialSourceMetadata.ValidateInvocation([FinancialSourceMetadata.Mode], environment));
        foreach (var mode in new[] { "--run-once", "--financials-backfill", "--tracking-once", "--news-publish", "private-token" })
            Assert.Throws<InvalidOperationException>(() => FinancialSourceMetadata.ValidateInvocation([FinancialSourceMetadata.Mode, mode], "Staging"));
    }

    [Fact]
    public void Documented_staging_identity_and_verified_CA_configuration_is_accepted() =>
        FinancialSourceMetadata.ValidateStagingConnection(Staging);

    [Theory]
    [InlineData("Host", "localhost")]
    [InlineData("Host", "aws-0-ap-south-1.pooler.supabase.com")]
    [InlineData("Port", "6543")]
    [InlineData("Database", "other")]
    [InlineData("Username", "postgres.khkmdkyepgktwuqhvqwt")]
    [InlineData("Username", "onlyipo_api.khkmdkyepgktwuqhvqwt")]
    [InlineData("Username", "youripo_scheduler.vzbrqhpqawyenwxauztq")]
    [InlineData("Password", "")]
    [InlineData("SSL Mode", "Disable")]
    [InlineData("SSL Mode", "Prefer")]
    [InlineData("SSL Mode", "Require")]
    [InlineData("SSL Mode", "VerifyCA")]
    [InlineData("Root Certificate", "")]
    [InlineData("Root Certificate", "/tmp/private-test-only.crt")]
    public async Task Cli_entry_rejects_wrong_identity_or_TLS_before_any_connection(string key, string value)
    {
        var settings = new NpgsqlConnectionStringBuilder(Staging) { [key] = value };
        var reports = new List<string>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FinancialSourceMetadata.RunAsync(settings.ConnectionString, reports.Add, default));
        Assert.Empty(reports);
        Assert.DoesNotContain("private-", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a connection string")]
    public void Missing_or_malformed_staging_configuration_is_rejected(string? value) =>
        Assert.Throws<InvalidOperationException>(() => FinancialSourceMetadata.ValidateStagingConnection(value));

    [Theory]
    [InlineData("")]
    [InlineData(" --financials-backfill")]
    public async Task Direct_cli_errors_do_not_expose_configuration_or_exception_messages(string extra)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.ArgumentList.Add(typeof(FinancialSourceMetadata).Assembly.Location);
        start.ArgumentList.Add(FinancialSourceMetadata.Mode);
        if (extra.Length > 0) start.ArgumentList.Add(extra.Trim());
        start.Environment["DOTNET_ENVIRONMENT"] = "Staging";
        start.Environment["ConnectionStrings__IPOOnlyDatabase"] = "InvalidPrivateToken=private-connection-secret";
        start.Environment["Upstox__AnalyticsToken"] = "private-provider-secret";
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await child.WaitForExitAsync(deadline.Token); }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        var text = await output + await error;
        Assert.Equal(1, child.ExitCode);
        Assert.Contains("Job failed", text);
        Assert.DoesNotContain("private-", text);
        Assert.DoesNotContain("InvalidPrivateToken", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at IPOOnly", text);
    }

    [PostgreSqlFact]
    public async Task Database_diagnostic_is_read_only_and_reads_only_latest_three_details()
    {
        var testConnection = Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(testConnection);
        var database = "source_metadata_" + Guid.NewGuid().ToString("N");
        await using (var create = admin.CreateCommand($"CREATE DATABASE {database}")) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(testConnection) { Database = database, Pooling = false };
            await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
            await using (var setup = db.CreateCommand("""
                CREATE TABLE public.ipos ("Id" uuid PRIMARY KEY, "Slug" text UNIQUE);
                CREATE TABLE public.snapshot_rows (
                    "Id" uuid PRIMARY KEY, "IpoId" uuid, "SourceName" text, "SourceRecordId" text,
                    "SourceEndpoint" text, "CapturedAtUtc" timestamptz, "PayloadJson" jsonb);
                CREATE TABLE public.must_not_write (value text);
                CREATE FUNCTION public.assert_read_only() RETURNS boolean LANGUAGE plpgsql AS $$
                BEGIN
                    IF current_setting('transaction_read_only') <> 'on' OR current_setting('default_transaction_read_only') <> 'on' THEN
                        RAISE EXCEPTION 'Read-only settings missing';
                    END IF;
                    BEGIN
                        INSERT INTO public.must_not_write VALUES ('forbidden');
                        RAISE EXCEPTION 'Write was unexpectedly permitted';
                    EXCEPTION WHEN read_only_sql_transaction THEN NULL;
                    END;
                    RETURN true;
                END $$;
                CREATE VIEW public."IpoSourceSnapshots" AS SELECT * FROM public.snapshot_rows WHERE public.assert_read_only();
                """)) await setup.ExecuteNonQueryAsync();
            var targets = new[] { (Slug, Issuer), ("tmc-transformers-india-limited-ipo", "TMC Transformers (India) IPO"), ("travelstack-tech-limited-ipo", "Travelstack Tech IPO") };
            foreach (var (slug, name) in targets.Append(("unrelated-private-token", "private-token")))
            {
                var id = Guid.NewGuid();
                await using (var ipo = db.CreateCommand("INSERT INTO public.ipos VALUES (@id, @slug)"))
                { ipo.Parameters.AddWithValue("id", id); ipo.Parameters.AddWithValue("slug", slug); await ipo.ExecuteNonQueryAsync(); }
                foreach (var (suffix, offset, url) in new[] { ("", 0, Filing), ("", -1, "private-token-old"), ("?list", 1, "private-token-list"), ("market", 2, "private-token-market") })
                {
                    await using var seed = db.CreateCommand("INSERT INTO public.snapshot_rows VALUES (@id,@ipo,'Upstox',@source,@endpoint,@at,@payload::jsonb)");
                    seed.Parameters.AddWithValue("id", Guid.NewGuid()); seed.Parameters.AddWithValue("ipo", id);
                    seed.Parameters.AddWithValue("source", suffix == "market" ? "market:" + slug : slug);
                    seed.Parameters.AddWithValue("endpoint", suffix == "market" ? "market:quote" : suffix == "?list" ? "ipos?status=open" : "ipos/" + slug);
                    seed.Parameters.AddWithValue("at", Captured.AddDays(offset));
                    seed.Parameters.AddWithValue("payload", JsonSerializer.Serialize(new { data = new { id = slug, name, rhp_url = url }, secret = "private-token-body" }));
                    await seed.ExecuteNonQueryAsync();
                }
            }
            var reports = new List<string>();
            Assert.Equal(0, await FinancialSourceMetadata.ReadAndReportAsync(settings.ConnectionString, reports.Add, default));
            Assert.Equal(3, reports.Count);
            Assert.All(reports, line => { Assert.DoesNotContain("private-token", line); Assert.Contains(Hash(Filing), line); });
            await using (var canary = db.CreateCommand("SELECT count(*) FROM public.must_not_write"))
                Assert.Equal(0L, await canary.ExecuteScalarAsync());
            await using (var mutateFixture = db.CreateCommand("UPDATE public.snapshot_rows SET \"PayloadJson\" = jsonb_set(\"PayloadJson\", '{data,rhp_url}', to_jsonb(@url::text)) WHERE \"SourceRecordId\" = @slug"))
            { mutateFixture.Parameters.AddWithValue("url", Filing + "?token=private-token-signed"); mutateFixture.Parameters.AddWithValue("slug", Slug); await mutateFixture.ExecuteNonQueryAsync(); }
            reports.Clear();
            Assert.Equal(1, await FinancialSourceMetadata.ReadAndReportAsync(settings.ConnectionString, reports.Add, default));
            Assert.Equal(3, reports.Count);
            Assert.All(reports, line => Assert.DoesNotContain("private-token", line));
            Assert.Contains(reports, line => line.Contains("url_withheld", StringComparison.Ordinal));

            // A truncated prefix would pass issuerName.Trim(); reject the whole oversized field instead.
            await using (var oversizedIdentity = db.CreateCommand("UPDATE public.snapshot_rows SET \"PayloadJson\" = jsonb_set(jsonb_set(\"PayloadJson\", '{data,name}', to_jsonb(@name::text)), '{data,rhp_url}', to_jsonb(@url::text)) WHERE \"SourceRecordId\" = @slug"))
            {
                oversizedIdentity.Parameters.AddWithValue("name", Issuer.PadRight(256) + "Different issuer");
                oversizedIdentity.Parameters.AddWithValue("url", Filing);
                oversizedIdentity.Parameters.AddWithValue("slug", Slug);
                await oversizedIdentity.ExecuteNonQueryAsync();
            }
            reports.Clear();
            Assert.Equal(1, await FinancialSourceMetadata.ReadAndReportAsync(settings.ConnectionString, reports.Add, default));
            Assert.Equal(3, reports.Count);
            using var rejected = JsonDocument.Parse(reports.Single(line => line.Contains(Slug, StringComparison.Ordinal)));
            Assert.Equal("identity_mismatch", rejected.RootElement.GetProperty("evidenceState").GetString());
            Assert.Equal(JsonValueKind.Null, rejected.RootElement.GetProperty("publicPath").ValueKind);
            Assert.DoesNotContain("Different issuer", string.Join('\n', reports));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP DATABASE {database} WITH (FORCE)");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static SourceMetadataEvidence Describe(string? url) => FinancialSourceMetadata.Describe(Slug, true, Captured, Slug, Slug, Issuer, url);
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
