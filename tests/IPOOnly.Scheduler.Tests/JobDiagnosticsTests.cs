using IPOOnly.Scheduler.Observability;
using Microsoft.Extensions.Logging;
using Xunit;
namespace IPOOnly.Scheduler.Tests;
public sealed class JobDiagnosticsTests
{
    [Fact] public async Task Failed_job_has_nonzero_exit_and_safe_correlated_events()
    {
        var log = new Capture();
        var code = await JobDiagnostics.RunAsync("--run-once", () => throw new InvalidOperationException("secret-token https://private.invalid/?token=secret"), log);
        Assert.Equal(1, code); Assert.Equal(3, log.Lines.Count);
        Assert.All(log.Lines, line => Assert.DoesNotContain("secret", line));
        var ids = log.Lines.Select(x => x.Split("JobRunId=")[1].Split(' ')[0]).Distinct().ToArray();
        Assert.Single(ids); Assert.Contains("Outcome=failed", log.Lines[^1]); Assert.Null(log.Exception);
    }
    [Theory] [InlineData(0, "completed")] [InlineData(1, "failed")]
    public async Task Partial_failure_exit_is_not_reported_as_success(int exit, string outcome)
    {
        var log = new Capture(); Assert.Equal(exit, await JobDiagnostics.RunAsync("worker", () => Task.FromResult(exit), log));
        Assert.Contains("Outcome="+outcome, log.Lines[^1]);
    }
    [Fact] public async Task Cancellation_is_distinct_and_nonzero()
    {
        var log = new Capture(); Assert.Equal(1, await JobDiagnostics.RunAsync("worker", () => throw new OperationCanceledException("secret"), log));
        Assert.Contains("Outcome=cancelled", log.Lines[^1]);
    }
    [Fact] public void Unknown_arguments_are_never_logged_as_job_names() => Assert.Equal("worker", JobDiagnostics.JobName(["--secret-token=private"]));
    private sealed class Capture : ILogger
    {
        public List<string> Lines { get; } = []; public Exception? Exception;
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState,Exception?,string> format) { Exception=exception; Lines.Add(format(state,exception)); }
    }
}
