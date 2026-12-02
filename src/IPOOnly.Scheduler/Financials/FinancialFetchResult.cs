namespace IPOOnly.Scheduler.Financials;

public enum FinancialCoverageStatus { Populated, Unavailable, UnsupportedTables }

public sealed record FinancialFetchResult(IReadOnlyList<FinancialObservation> Rows, FinancialCoverageStatus Status);

public sealed record FinancialRefreshResult(int Count, FinancialCoverageStatus Status)
{
    public static FinancialRefreshResult Unavailable => new(0, FinancialCoverageStatus.Unavailable);
}
