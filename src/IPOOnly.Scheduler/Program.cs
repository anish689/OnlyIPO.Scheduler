using IPOOnly.Scheduler;
using IPOOnly.Scheduler.Documents;
using IPOOnly.Scheduler.Persistence;
using IPOOnly.Scheduler.Upstox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using IPOOnly.Scheduler.Tracking;

using IPOOnly.Scheduler.Observability;

using var diagnosticLogs = LoggerFactory.Create(logging => logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true; options.UseUtcTimestamp = true; options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
}));
Environment.ExitCode = await JobDiagnostics.RunAsync(JobDiagnostics.JobName(args), async () =>
{
    await RunSchedulerAsync(args);
    return Environment.ExitCode;
}, diagnosticLogs.CreateLogger("YourIPO.Scheduler.Run"));

static async Task RunSchedulerAsync(string[] args)
{
if (args.Contains(IPOOnly.Scheduler.Subscriptions.StagingClose.Command))
{
    Environment.ExitCode = await IPOOnly.Scheduler.Subscriptions.StagingClose.RunAsync(args);
    return;
}
if (args.Contains(IPOOnly.Scheduler.DataQuality.ReviewedDataReadback.Mode))
{
    IPOOnly.Scheduler.DataQuality.ReviewedDataReadback.ValidateInvocation(args,
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME"), Environment.GetEnvironmentVariable("GITHUB_REF"));
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await IPOOnly.Scheduler.DataQuality.ReviewedDataReadback.RunAsync(
        Environment.GetEnvironmentVariable("ConnectionStrings__IPOOnlyDatabase"),
        Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), Console.WriteLine, deadline.Token);
    return;
}

// Isolated read-only diagnostic: no host, provider options/clients or workers.
if (args.Contains(IPOOnly.Scheduler.Financials.FinancialSourceMetadata.Mode))
{
    IPOOnly.Scheduler.Financials.FinancialSourceMetadata.ValidateInvocation(args, Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"));
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    Environment.ExitCode = await IPOOnly.Scheduler.Financials.FinancialSourceMetadata.RunAsync(
        Environment.GetEnvironmentVariable("ConnectionStrings__IPOOnlyDatabase"), Console.WriteLine, deadline.Token);
    return;
}

var builder = Host.CreateApplicationBuilder(args.Where(x => x is not ("--financials-once" or "--financials-preview" or "--financials-backfill")).ToArray());

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true; options.UseUtcTimestamp = true; options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});
// HttpClient default request logs include raw provider URLs; job outcomes retain safe evidence.
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);

if (builder.Configuration["DeploymentTarget"] == "production")
    ProductionConnectionGuard.Validate(builder.Configuration.GetConnectionString("IPOOnlyDatabase"));

// RSS and review remain independent; only the Upstox news adapter requires its token.
if (args.Any(x => new[] { "--news-once", "--news-worker", "--news-review", "--news-publish", "--news-withdraw", "--news-upstox-check" }.Contains(x)))
{
    builder.Services.AddSingleton(_ => new NpgsqlDataSourceBuilder(
        builder.Configuration.GetConnectionString("IPOOnlyDatabase") ?? throw new InvalidOperationException("Database connection required.")).Build());
    builder.Services.AddSingleton<IPOOnly.Scheduler.News.INewsStore, IPOOnly.Scheduler.News.NewsStore>();
    builder.Services.AddSingleton<IPOOnly.Scheduler.News.NewsFeed>();
    builder.Services.AddSingleton<IPOOnly.Scheduler.News.INewsInstruments, IPOOnly.Scheduler.News.NewsInstruments>();
    builder.Services.AddHttpClient<IPOOnly.Scheduler.News.UpstoxNewsFeed>(client => client.Timeout = Timeout.InfiniteTimeSpan)
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    builder.Services.AddSingleton<IPOOnly.Scheduler.News.INewsFeed, IPOOnly.Scheduler.News.NewsFeedRouter>();
    builder.Services.AddSingleton<IPOOnly.Scheduler.News.NewsWorker>();
    if (args.Contains("--news-worker"))
    {
        builder.Services.AddHostedService(provider => provider.GetRequiredService<IPOOnly.Scheduler.News.NewsWorker>());
        await builder.Build().RunAsync();
    }
    else
    {
        using var host = builder.Build();
        await host.StartAsync();
        if (args.Contains("--news-upstox-check"))
        {
            try
            {
                var source = new IPOOnly.Scheduler.News.NewsSource(Guid.Empty,
                    IPOOnly.Scheduler.News.UpstoxNewsFeed.Endpoint, "upstox.com", false, null, null, 7);
                var batch = await host.Services.GetRequiredService<IPOOnly.Scheduler.News.UpstoxNewsFeed>().ReadAsync(source, CancellationToken.None);
                Console.WriteLine($"Upstox news check: {batch.Entries.Count} unique eligible articles; {batch.Rejected} rejected. Nothing stored or published.");
            }
            catch (Exception error) when (error is HttpRequestException or InvalidDataException or OperationCanceledException)
            {
                Console.WriteLine("Upstox news check failed. Verify token access, response contract and request budget; nothing published.");
                Environment.ExitCode = 1;
            }
        }
        else if (args.Contains("--news-once"))
            Environment.ExitCode = await host.Services.GetRequiredService<IPOOnly.Scheduler.News.NewsWorker>().RunOnceAsync(CancellationToken.None) > 0 ? 1 : 0;
        else
            await IPOOnly.Scheduler.News.NewsAdmin.RunAsync(host.Services.GetRequiredService<NpgsqlDataSource>(), args, CancellationToken.None);
        await host.StopAsync();
    }
    return;
}

builder.Services
    .AddOptions<UpstoxOptions>()
    .Bind(builder.Configuration.GetSection(UpstoxOptions.SectionName))
    .Validate(options => !string.IsNullOrWhiteSpace(options.AnalyticsToken), "Upstox token is required.")
    .ValidateOnStart();

builder.Services
    .AddOptions<SchedulerOptions>()
    .Bind(builder.Configuration.GetSection(SchedulerOptions.SectionName))
    .Validate(options => options.Statuses.Length > 0 && options.Statuses.All(status =>
        new[] { "open", "upcoming", "closed", "listed" }.Contains(status, StringComparer.OrdinalIgnoreCase)),
        "At least one supported IPO status is required.")
    .Validate(options => options.PageSize is > 0 and <= 30, "Page size must be between 1 and 30.")
    .Validate(options => options.SyncIntervalMinutes > 0, "Sync interval must be positive.")
    .ValidateOnStart();

builder.Services
    .AddOptions<DocumentEnrichmentOptions>()
    .Bind(builder.Configuration.GetSection(DocumentEnrichmentOptions.SectionName))
    .Validate(options => options.MaxDocumentBytes > 0, "Document enrichment byte limit must be positive.")
    .Validate(options => options.DownloadTimeoutSeconds is >= 1 and <= 300, "Document download timeout must be between 1 and 300 seconds.")
    .ValidateOnStart();

builder.Services.AddSingleton(_ =>
{
    var connectionString = builder.Configuration.GetConnectionString("IPOOnlyDatabase");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:IPOOnlyDatabase is required.");
    }

    return new NpgsqlDataSourceBuilder(connectionString).Build();
});

builder.Services.AddHttpClient<IUpstoxIpoClient, UpstoxIpoClient>((serviceProvider, client) =>
{
    var options = serviceProvider.GetRequiredService<IOptions<UpstoxOptions>>().Value;
    client.BaseAddress = options.BaseUrl;
});

builder.Services.AddHttpClient<IpoDocumentEnrichmentService>();
builder.Services.AddHttpClient<IPOOnly.Scheduler.Financials.UpstoxFinancialClient>(client => { client.Timeout = TimeSpan.FromSeconds(30); client.MaxResponseContentBufferSize = 2_000_000; })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<IPOOnly.Scheduler.Financials.FinancialEnrichmentService>(client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IPOOnly.Scheduler.Financials.FinancialStore>();
builder.Services.AddSingleton<IPOOnly.Scheduler.Financials.RhpFinancialParser>();
builder.Services.AddSingleton<IpoOfferDocumentSelector>();
builder.Services.AddSingleton<IPdfTextExtractor, PdfPigTextExtractor>();
builder.Services.AddSingleton<IpoOfferDocumentParser>();
builder.Services.AddSingleton<UpstoxIpoMapper>();
builder.Services.AddSingleton<IpoRepository>();
builder.Services.AddSingleton<IpoSyncService>();
builder.Services.AddOptions<TrackingOptions>().Bind(builder.Configuration.GetSection("Tracking"))
    .Validate(x => x.RecentDays is >= 1 and <= 365 && x.RefreshHours is >= 1 and <= 168, "Tracking date window or interval is invalid.")
    .ValidateOnStart();
builder.Services.AddHttpClient<IMarketDataClient, UpstoxMarketClient>(client => client.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<ITrackingStore, TrackingRepository>();
builder.Services.AddSingleton<TrackingSyncService>();
builder.Services.AddSingleton<TrackingWorker>();

if (args.Contains("--financials-once") || args.Contains("--financials-preview") || args.Contains("--financials-backfill"))
{
    using var host = builder.Build();
    await host.StartAsync();
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--financials-backfill") ? 45 : 3));
    try
    {
        if (args.Contains("--financials-backfill"))
        {
            if (!builder.Configuration.GetValue<bool>("Financials:Enabled")) throw new InvalidOperationException("Enable Financials after applying migrations.");
            var db = host.Services.GetRequiredService<NpgsqlDataSource>();
            var targets = await IPOOnly.Scheduler.Financials.FinancialBatch.TargetsAsync(db, deadline.Token);
            if (builder.Configuration.GetValue<bool>("Financials:SkipFresh"))
                targets = await IPOOnly.Scheduler.Financials.FinancialBatch.DueAsync(targets,
                    host.Services.GetRequiredService<IPOOnly.Scheduler.Financials.FinancialStore>().IsFreshAsync, deadline.Token);
            Console.WriteLine($"Financial companies due: {targets.Count}.");
            var result = await IPOOnly.Scheduler.Financials.FinancialBatch.RunAsync(targets,
                (target, token) => IPOOnly.Scheduler.Financials.FinancialBatch.RefreshAsync(target,
                    host.Services.GetRequiredService<IUpstoxIpoClient>(),
                    host.Services.GetRequiredService<IPOOnly.Scheduler.Financials.FinancialEnrichmentService>(),
                    host.Services.GetRequiredService<IPOOnly.Scheduler.Financials.FinancialStore>(), token),
                Console.WriteLine, TimeSpan.FromMilliseconds(750), deadline.Token);
            if (result.Failed > 0) Environment.ExitCode = 1;
        }
        else
        await IPOOnly.Scheduler.Financials.FinancialCommand.RunAsync(
            host.Services.GetRequiredService<NpgsqlDataSource>(), host.Services.GetRequiredService<IUpstoxIpoClient>(),
            host.Services.GetRequiredService<IPOOnly.Scheduler.Financials.FinancialEnrichmentService>(),
            host.Services.GetRequiredService<IPOOnly.Scheduler.Financials.FinancialStore>(), builder.Configuration,
            args.Contains("--financials-preview"), deadline.Token);
    }
    catch (Exception error)
    {
        Console.WriteLine($"Financial refresh failed ({IPOOnly.Scheduler.Financials.FinancialBatch.FailureCode(error)}); stored data retained. Check configuration and source access.");
        Environment.ExitCode = 1;
    }
    await host.StopAsync();
    return;
}

if (args.Any(arg => arg == "--tracking-once"))
{
    using var host = builder.Build();
    await host.StartAsync();
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(25));
    try
    {
        var result = await host.Services.GetRequiredService<TrackingWorker>().RunOnceAsync(deadline.Token);
        if (result is null || result.Failed > 0) Environment.ExitCode = 1;
    }
    catch (OperationCanceledException) when (deadline.IsCancellationRequested)
    {
        Console.WriteLine("Tracking exceeded its 25-minute deadline. Completed writes are retained; refresh is incomplete.");
        Environment.ExitCode = 1;
    }
    await host.StopAsync();
    return;
}

if (args.Any(arg => string.Equals(arg, "--run-once", StringComparison.OrdinalIgnoreCase)))
{
    using var host = builder.Build();
    await host.StartAsync();
    await host.Services.GetRequiredService<IpoSyncService>().SyncAsync(CancellationToken.None);
    await host.StopAsync();
    return;
}

builder.Services.AddHostedService<IpoSyncWorker>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<TrackingWorker>());

await builder.Build().RunAsync();

}

public sealed class IpoSyncWorker(
    IpoSyncService syncService,
    IOptions<SchedulerOptions> options,
    ILogger<IpoSyncWorker> logger) : BackgroundService
{
    private readonly Random _jitter = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.RunOnStartup)
        {
            await RunSafelyAsync(stoppingToken);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMinutes(options.Value.SyncIntervalMinutes)
                .Add(TimeSpan.FromSeconds(_jitter.Next(0, options.Value.JitterMaxSeconds + 1)));

            await Task.Delay(delay, stoppingToken);
            await RunSafelyAsync(stoppingToken);
        }
    }

    private async Task RunSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await syncService.SyncAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(new EventId(2003, "JobFailure"), "IPO sync failed ({ExceptionType}). Last-known-good database data remains available.", exception.GetType().Name);
        }
    }
}
