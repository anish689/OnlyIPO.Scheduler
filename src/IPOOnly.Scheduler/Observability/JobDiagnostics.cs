using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace IPOOnly.Scheduler.Observability;

public static class JobDiagnostics
{
    public static async Task<int> RunAsync(string job, Func<Task<int>> run, ILogger logger)
    {
        var runId = Guid.NewGuid().ToString("N");
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["JobRunId"] = runId });
        var timer = Stopwatch.StartNew();
        var outcome = "failed";
        logger.LogInformation(new EventId(2001, "JobStarted"), "Job started Job={Job} JobRunId={JobRunId}", job, runId);
        try
        {
            var exitCode = await run(); outcome = exitCode == 0 ? "completed" : "failed"; return exitCode;
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled"; return 1;
        }
        catch (Exception error)
        {
            // Exception messages and raw stacks can contain source URLs or credentials.
            logger.LogError(new EventId(2003, "JobFailure"), "Job failed Job={Job} JobRunId={JobRunId} ExceptionType={ExceptionType}", job, runId, error.GetType().Name);
            return 1;
        }
        finally
        {
            logger.Log(outcome == "completed" ? LogLevel.Information : LogLevel.Error, new EventId(2002, "JobCompleted"),
                "Job finished Job={Job} JobRunId={JobRunId} Outcome={Outcome} DurationMs={DurationMs}", job, runId, outcome, Math.Round(timer.Elapsed.TotalMilliseconds, 2));
        }
    }

    public static string JobName(string[] args) => args.FirstOrDefault(x => new[] { "--staging-subscriptions", "--run-once", "--tracking-once", "--financials-once", "--financials-preview", "--financials-backfill", "--financial-source-metadata", "--verify-reviewed-data", "--news-once", "--news-worker", "--news-review", "--news-publish", "--news-withdraw", "--news-upstox-check" }.Contains(x)) ?? "worker";
}
