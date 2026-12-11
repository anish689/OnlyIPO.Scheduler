using IPOOnly.Scheduler.DataQuality;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class ReviewedDataReadbackTests
{
    [Theory]
    [InlineData("schedule", "refs/heads/main")]
    [InlineData("workflow_dispatch", "refs/heads/test")]
    [InlineData(null, null)]
    public void Only_manual_main_acceptance_can_run(string? trigger, string? branch) =>
        Assert.Throws<InvalidOperationException>(() => ReviewedDataReadback.ValidateInvocation([ReviewedDataReadback.Mode], trigger, branch));

    [Fact]
    public void No_caller_selected_issuer_or_other_command_is_allowed()
    {
        ReviewedDataReadback.ValidateInvocation([ReviewedDataReadback.Mode], "workflow_dispatch", "refs/heads/main");
        Assert.Throws<InvalidOperationException>(() => ReviewedDataReadback.ValidateInvocation([ReviewedDataReadback.Mode, "--run-once"], "workflow_dispatch", "refs/heads/main"));
    }

    [PostgreSqlFact]
    public async Task Real_database_readback_detects_missing_changed_or_duplicate_rows_and_preserves_data()
    {
        var schema = "review_read_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            await using (var setup = db.CreateCommand("""
                CREATE TABLE ipos ("Id" uuid PRIMARY KEY, "Slug" text, "CompanyName" text, "IssueSize" numeric,
                    "AllotmentDate" timestamptz, "Exchanges" int, "Status" text, "SourceName" text);
                CREATE TABLE "IpoTimelineEvents" ("IpoId" uuid, "EventType" text, "EventDate" timestamptz,
                    "SourceName" text, "SourceUpdatedAt" timestamptz);
                """)) await setup.ExecuteNonQueryAsync();
            foreach (var entry in ReviewedIpoData.Data.Corrections)
            {
                await using var insert = db.CreateCommand("""
                    INSERT INTO ipos VALUES (@id,@slug,@name,@size,@date,@exchange,'Listed','Upstox + reviewed public sources');
                    INSERT INTO "IpoTimelineEvents" VALUES (@id,'AllotmentDate',@date,'Upstox + reviewed public sources',@reviewed);
                    """);
                insert.Parameters.AddWithValue("id", Guid.NewGuid()); insert.Parameters.AddWithValue("slug", entry.Slug);
                insert.Parameters.AddWithValue("name", entry.CompanyName); insert.Parameters.AddWithValue("size", entry.Fields.IssueSize!.Value);
                insert.Parameters.AddWithValue("date", entry.Fields.AllotmentDate!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                insert.Parameters.AddWithValue("exchange", entry.Fields.Exchanges ?? 3); insert.Parameters.AddWithValue("reviewed", entry.ReviewedAtUtc);
                await insert.ExecuteNonQueryAsync();
            }
            var output = new List<string>(); await ReviewedDataReadback.VerifyAsync(db, output.Add, default);
            Assert.Contains("33 issuers", Assert.Single(output));
            foreach (var fault in new[] {
                "UPDATE ipos SET \"IssueSize\"=0",
                "UPDATE ipos SET \"AllotmentDate\"=\"AllotmentDate\" + interval '1 day'",
                "UPDATE \"IpoTimelineEvents\" SET \"EventDate\"=\"EventDate\" + interval '1 day'",
                "UPDATE \"IpoTimelineEvents\" SET \"SourceName\"='unreviewed'",
                "UPDATE ipos SET \"Exchanges\"=0",
                "INSERT INTO \"IpoTimelineEvents\" SELECT * FROM \"IpoTimelineEvents\" LIMIT 1",
                "DELETE FROM ipos WHERE \"Slug\"=(SELECT min(\"Slug\") FROM ipos)"
            })
            {
                await using (var copy = db.CreateCommand("CREATE TABLE saved_ipos AS TABLE ipos; CREATE TABLE saved_timeline AS TABLE \"IpoTimelineEvents\";")) await copy.ExecuteNonQueryAsync();
                await using (var corrupt = db.CreateCommand(fault)) await corrupt.ExecuteNonQueryAsync();
                var failedOutput = new List<string>();
                await Assert.ThrowsAsync<InvalidDataException>(() => ReviewedDataReadback.VerifyAsync(db, failedOutput.Add, default));
                Assert.Empty(failedOutput);
                await using var restore = db.CreateCommand("TRUNCATE ipos, \"IpoTimelineEvents\"; INSERT INTO ipos TABLE saved_ipos; INSERT INTO \"IpoTimelineEvents\" TABLE saved_timeline; DROP TABLE saved_ipos, saved_timeline;");
                await restore.ExecuteNonQueryAsync();
            }
            output.Clear(); await ReviewedDataReadback.VerifyAsync(db, output.Add, default);
            Assert.Contains("33 issuers", Assert.Single(output));
        }
        finally { await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE"); await drop.ExecuteNonQueryAsync(); }
    }
}
