using System.Text.Json;
using IPOOnly.Scheduler.Subscriptions;
using IPOOnly.Scheduler.Upstox;
using Npgsql;

namespace IPOOnly.Scheduler.Tests;

public sealed class SubscriptionCloseTests
{
    private static readonly DateOnly Day = new(2026,12,17);
    private static readonly Offer Sample = new(Guid.NewGuid(), "example-limited-ipo", "Example IPO", "Mainboard", Day, Day.AddDays(2), 35);
    private const string Data = """
        {"source":"nse","name":"Example Limited","board":"mainboard","as_of":"2026-12-17T11:30:00Z","basis":"exact",
        "total_times":0.8,"total_bid":80,"total_offered":100,"categories":{"QIB":{"times":0},"NII":{"times":1.46},"RII":{"times":0.85}}}
        """;
    private static Reading? Parse(string payload) => SubscriptionFeed.FromMarkets(Sample, JsonSerializer.Deserialize<JsonElement>(payload));

    [Fact]
    public void After_close_uses_source_time_and_preserves_zero()
    {
        var reading = Parse(Data)!;
        Assert.Equal(0m, reading.Qib);
        Assert.True(reading.AfterClose);
        Assert.False((reading with { AsOf = reading.AsOf.AddSeconds(-1) }).AfterClose);
        Assert.True(reading.Valid(Sample, Day, reading.AsOf));
        Assert.False(reading.Valid(Sample, Day.AddDays(1), reading.AsOf));
        Assert.False(reading.Valid(Sample, Day, reading.AsOf.AddSeconds(-1)));
        Assert.False((reading with { Qib = null }).Valid(Sample, Day, reading.AsOf));
        Assert.False((reading with { Nii = -1 }).Valid(Sample, Day, reading.AsOf));
    }

    [Theory]
    [InlineData("Example", "Other")]
    [InlineData("mainboard","sme")]
    [InlineData("exact","lower_bound")]
    [InlineData("exact","bids_only")]
    [InlineData("0.8","0.5")]
    [InlineData("RII","undefined")]
    [InlineData("11:30:00Z","11:30:00")]
    public void Reject_incomplete_or_ambiguous_books(string from, string to) => Assert.Null(Parse(Data.Replace(from,to)));

    [Fact]
    public void Fallback_requires_matching_dates_lot_and_issuer_and_exact_judgement_on_qib()
    {
        var payload = JsonSerializer.Deserialize<JsonElement>("""
        {"ipo":{"name":"Example","slug":"example","board":"mainboard","open_date":"2026-12-17","close_date":"2026-12-19","lot_size_shares":35},
         "subscription_last_updated":"2026-12-17T13:00:00Z",
         "subscription_by_day":[{"date":"2026-12-17","total_times":1.5,"qib_times":1.65,"nii_times":1.45,"retail_times":1.45}]}
        """);
        var result = SubscriptionFeed.FromList(Sample, payload, "example", Day);
        Assert.Equal(1.65m,result!.Qib);
        Assert.Null(SubscriptionFeed.FromList(Sample with { Lot = 100 }, payload, "example", Day));
        Assert.Null(SubscriptionFeed.FromList(Sample with { Company = "Other" }, payload, "example", Day));
        Assert.Null(SubscriptionFeed.FromList(Sample, payload, "example", Day.AddDays(1)));
        var meta = Sample with { Board="SME", Slug="meta-tech-ventures-limited-ipo", Open=Day.AddDays(-2), Close=Day };
        Assert.True((result with { Qib = null }).Valid(meta, Day, result.AsOf));
        Assert.False((result with { Qib = null }).Valid(meta with { Slug="other-ipo" },Day,result.AsOf));
    }

    [Fact]
    public void Isolate_bad_rows_only_and_do_not_log_arbitrary_input()
    {
        Assert.True(IpoSyncService.CanIsolate(new InvalidOperationException()));
        Assert.False(IpoSyncService.CanIsolate(new HttpRequestException("slow", null, System.Net.HttpStatusCode.TooManyRequests)));
        Assert.False(IpoSyncService.CanIsolate(new OperationCanceledException()));
        Assert.Equal("unavailable", IpoSyncService.PublicSlug("test-ipo?token=redacted"));
        var summary = new UpstoxIpoSummary { Id="example-ipo", Name="Example IPO" };
        Assert.Throws<InvalidOperationException>(() => new UpstoxIpoMapper().Map(summary,null,DateTimeOffset.UtcNow));
        Assert.Equal("SME",new UpstoxIpoMapper().Map(summary,null,DateTimeOffset.UtcNow,"SME").MarketType);
    }

    [Fact]
    public void Reconcile_exact_issuer_and_reject_invalid_category_sums_or_offers()
    {
        var issue = Sample with { Slug="harit-industries-limited-ipo", Board="SME", Company="Harit Industries IPO", Lot=1200, Close=Day.AddDays(4) };
        const string text = """
            {"symbol":"HARITIND","name":"Harit Industries Limited","board":"sme","source":"nse","basis":"exact",
            "as_of":"2026-12-17T12:19:26Z","total_times":1.19,"total_bid":7327200,"total_offered":6139200,
            "categories":{"QIB":{"bid":698400},"NII":{"bid":6278400},"RII":{"bid":350400}}}
            """;
        var row = JsonSerializer.Deserialize<JsonElement>(text);
        var snapshot = SubscriptionFeed.FromMarkets(issue,row)!;
        Assert.Equal(12.93m, Math.Round(snapshot.Qib!.Value,2));
        Assert.Equal(4.53m, Math.Round(snapshot.Nii,2));
        Assert.Equal(.09m, Math.Round(snapshot.Retail,2));
        Assert.Null(SubscriptionFeed.FromMarkets(issue with { Lot=500 },row));
        Assert.Null(SubscriptionFeed.FromMarkets(issue, JsonSerializer.Deserialize<JsonElement>(text.Replace("350400","350401"))));
        Assert.True(IpoSyncService.IsTrustUnit("ndr-invit-trust-ipo"));
        Assert.False(IpoSyncService.IsTrustUnit("another-trust-ipo"));
        Assert.Equal(snapshot, ReviewedReservations.LastDatedBook(issue, Day));
        Assert.Null(ReviewedReservations.LastDatedBook(issue with { Lot=500 }, Day));
    }

    [Fact]
    public void Conceptia_close_uses_exact_reservations_and_never_carries_counts_forward()
    {
        var day = new DateOnly(2026,12,28);
        var issue = Sample with { Slug="conceptia-technologies-limited-ipo", Board="SME",
            Company="Conceptia Technologies IPO", Lot=1600, Open=day, Close=day.AddDays(2) };
        var book = ReviewedReservations.LastDatedBook(issue, day)!;
        Assert.Equal(new DateTimeOffset(2026,12,28,12,18,55, TimeSpan.Zero),book.AsOf);
        Assert.Equal(.01m,Math.Round(book.Qib!.Value,2));
        Assert.Equal(56.93m,Math.Round(book.Nii,2));
        Assert.Equal(49.55m,Math.Round(book.Retail,2));
        Assert.Equal(34.46m,book.Total);
        Assert.Null(ReviewedReservations.LastDatedBook(issue, day.AddDays(1)));
        Assert.Null(ReviewedReservations.LastDatedBook(issue with { Lot=800 }, day));
        Assert.Null(ReviewedReservations.LastDatedBook(issue with { Close=day.AddDays(1) }, day));
        Assert.Null(ReviewedReservations.LastDatedBook(issue with { Board="Mainboard" }, day));
        Assert.Null(ReviewedReservations.LastDatedBook(issue with { Company="Other IPO" }, day));
        var otherSize=JsonSerializer.Deserialize<JsonElement>("""
            {"symbol":"CONCEPTIA","total_bid":1600,"total_offered":160000,
              "categories":{"QIB":{"bid":0},"NII":{"bid":0},"RII":{"bid":1600}}}
            """);
        Assert.Null(ReviewedReservations.Calculate(issue,otherSize,book.AsOf,.01m));
    }

    [Fact]
    public void Recovery_reads_only_the_last_close_and_keeps_schedule_guard()
    {
        var noon = new DateTimeOffset(2026,12,18,12,0,0, Reading.India);
        Assert.Equal(Day, StagingClose.TargetDay(noon.ToUniversalTime(), true));
        Assert.Equal(Day, StagingClose.TargetDay(noon.AddHours(-4), false));
        Assert.Throws<InvalidOperationException>(() => StagingClose.TargetDay(noon, false));
        Assert.Equal(Day, StagingClose.TargetDay(noon.AddHours(5).AddSeconds(-1), true));
        Assert.Equal(Day.AddDays(1), StagingClose.TargetDay(noon.AddHours(5), true));
    }

    [Fact]
    public void Recovery_keeps_the_exact_published_batch_for_only_the_matching_SME()
    {
        var pap = Sample with { Slug="paptech-corp-limited-ipo", Company="Paptech Corp IPO", Board="SME",
            Lot=1200, Open=Day.AddDays(-2), Close=Day };
        Assert.Equal(new Reading(SubscriptionFeed.List, new(2026,12,17,11,35,8,TimeSpan.Zero), 1.14m,1.06m,1.97m,.33m),
            ReviewedReservations.LastDatedBook(pap,Day));
        Assert.Null(ReviewedReservations.LastDatedBook(pap,Day.AddDays(1)));
        Assert.Null(ReviewedReservations.LastDatedBook(pap with { Company="Different IPO" },Day));
        Assert.Null(ReviewedReservations.LastDatedBook(pap with { Close=Day.AddDays(1) },Day));
        var meta = pap with { Slug="meta-tech-ventures-limited-ipo", Company="Meta Tech Ventures", Lot=1600 };
        Assert.Equal(new Reading(SubscriptionFeed.List, new(2026,12,17,15,28,7,TimeSpan.Zero),64.57m,null,58.70m,70.44m),
            ReviewedReservations.LastDatedBook(meta,Day));
    }

    [PostgreSqlFact]
    public async Task Closed_today_is_verified_when_another_issuer_fails_and_replays_are_idempotent()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ONLYIPO_TEST_DATABASE")) { MaxPoolSize = 1, NoResetOnClose = true };
        await using var db = NpgsqlDataSource.Create(settings.ConnectionString);
        var day = Reading.Day(DateTimeOffset.UtcNow).AddDays(-1);
        var utc = new DateTimeOffset(day.ToDateTime(new TimeOnly(12,0)),TimeSpan.Zero);
        await using var setup = db.CreateCommand("""
          CREATE TEMP TABLE ipos ("Id" uuid,"Slug" text,"CompanyName" text,"MarketType" text,"OpenDate" timestamptz,"CloseDate" timestamptz,"LotSize" int,"Status" text);
          INSERT INTO ipos VALUES
            (gen_random_uuid(),'bad-ipo','Bad','Mainboard',@utc,@utc,35,'Open'),
            (@id,'example-limited-ipo','Example IPO','Mainboard',@utc,@utc,35,'Closed'),
            (gen_random_uuid(),'ignored-ipo','Ignored','SME',@utc,@utc,35,'Withdrawn');
          CREATE TEMP TABLE "IpoSubscriptionSnapshots" ("Id" uuid,"IpoId" uuid,"InvestorCategory" text,"SubscriptionTimes" numeric(10,2),"AvailabilityStatus" text,"SourceName" text,"SourceUpdatedAt" timestamptz,"CapturedAtUtc" timestamptz);
          """);
        setup.Parameters.AddWithValue("utc",utc);
        setup.Parameters.AddWithValue("id",Sample.Id);
        await setup.ExecuteNonQueryAsync();
        using var http = new HttpClient(new FakeFeed(day));
        List<string> log = [];
        for (int i=0;i<2;i++)
            Assert.Equal(1,await StagingClose.Refresh(db,http,day,log.Add,default));
        Assert.Contains(log,x=>x.Contains("verified=1 eligible=2 gaps=1"));
        var issue = Sample with { Open=day, Close=day };
        await StagingClose.Store(db,issue,new Reading(SubscriptionFeed.List,utc.AddHours(-1),1,1,1,1),default);
        await using var read = db.CreateCommand("""SELECT COUNT(*) FROM "IpoSubscriptionSnapshots" """);
        Assert.Equal(4L, (long)(await read.ExecuteScalarAsync())!);
    }

    private sealed class FakeFeed(DateOnly day) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Null(request.Headers.Authorization);
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/subscription/index.json" => """{"issues":[{"name":"Example Limited","board":"mainboard","path":"/api/v1/subscription/EXAMPLE.json"}]}""",
                "/api/v1/subscription/EXAMPLE.json" => Data.Replace("2026-12-17",day.ToString("yyyy-MM-dd")),
                _ => "invalid"
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content=new StringContent(json) });
        }
    }
}
