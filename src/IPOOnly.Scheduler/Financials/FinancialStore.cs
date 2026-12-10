using Npgsql;

namespace IPOOnly.Scheduler.Financials;

public sealed class FinancialStore(NpgsqlDataSource dataSource)
{
    internal async Task VerifySavedAsync(Guid ipoId, IReadOnlyList<FinancialObservation> expected, CancellationToken token)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT "Metric", "PeriodEnd", "Basis", "Frequency", "Value", "Currency", "Unit", "Source", "SourceUrl", "PageNumber"
            FROM "IpoFinancials" WHERE "IpoId" = @id
            """);
        command.CommandTimeout = 5;
        command.Parameters.AddWithValue("id", ipoId);
        await using var reader = await command.ExecuteReaderAsync(token);
        var seen = new HashSet<(string, DateOnly)>();
        while (await reader.ReadAsync(token))
        {
            var metric = reader.GetString(0); var period = reader.GetFieldValue<DateOnly>(1);
            var row = expected.SingleOrDefault(x => x.Metric == metric && x.PeriodEnd == period);
            if (row is null || !seen.Add((metric, period)) || reader.GetString(2) != row.Basis
                || reader.GetString(3) != row.Frequency || reader.GetDecimal(4) != row.Value
                || reader.GetString(5) != row.Currency || reader.GetString(6) != row.Unit
                || reader.GetString(7) != row.Source || reader.GetString(8) != row.SourceUrl
                || (reader.IsDBNull(9) ? (int?)null : reader.GetInt32(9)) != row.PageNumber)
                throw new InvalidDataException("Saved financial acceptance mismatch.");
        }
        if (seen.Count != expected.Count) throw new InvalidDataException("Saved financial acceptance row count mismatch.");
    }

    public async Task<bool> IsFreshAsync(Guid ipoId, CancellationToken token)
    {
        await using var query = dataSource.CreateCommand("SELECT MAX(\"RetrievedAtUtc\") FROM \"IpoFinancials\" WHERE \"IpoId\" = @id");
        query.Parameters.AddWithValue("id", ipoId);
        return await query.ExecuteScalarAsync(token) is DateTime retrieved && retrieved >= DateTime.UtcNow.AddHours(-24);
    }

    public async Task SaveAsync(Guid ipoId, IReadOnlyList<FinancialObservation> rows, CancellationToken token)
    {
        if (!FinancialValidation.Usable(rows)) return;
        await using var connection = await dataSource.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        // Bound contention without changing global database or API settings.
        await using (var limits = new NpgsqlCommand("SET LOCAL lock_timeout = '2s'; SET LOCAL statement_timeout = '5s'; SET LOCAL idle_in_transaction_session_timeout = '10s'", connection, transaction))
            await limits.ExecuteNonQueryAsync(token);
        // Serialize concurrent enrichment for the same IPO before replacing its snapshot.
        // NO KEY UPDATE also permits concurrent foreign-key checks (e.g. tracking an IPO).
        await using (var gate = new NpgsqlCommand("SELECT \"Id\" FROM ipos WHERE \"Id\" = @id FOR NO KEY UPDATE", connection, transaction))
        {
            gate.Parameters.AddWithValue("id", ipoId);
            if (await gate.ExecuteScalarAsync(token) is null) throw new InvalidDataException("Unknown IPO.");
        }
        // One coherent validated snapshot replaces the previous set atomically. Empty/error fetches never reach here.
        await using (var remove = new NpgsqlCommand("DELETE FROM \"IpoFinancials\" WHERE \"IpoId\" = @id", connection, transaction))
        {
            remove.Parameters.AddWithValue("id", ipoId);
            await remove.ExecuteNonQueryAsync(token);
        }
        foreach (var row in rows.DistinctBy(x => (x.Metric, x.PeriodEnd)))
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "IpoFinancials" ("Id", "IpoId", "Metric", "PeriodEnd", "Basis", "Frequency", "Value", "Currency", "Unit", "Source", "SourceUrl", "PageNumber", "RetrievedAtUtc")
                VALUES (@id,@ipo,@metric,@period,@basis,@frequency,@value,@currency,@unit,@source,@url,@page,@at)
                """, connection, transaction);
            command.Parameters.AddWithValue("id", Guid.NewGuid()); command.Parameters.AddWithValue("ipo", ipoId);
            command.Parameters.AddWithValue("metric", row.Metric); command.Parameters.AddWithValue("period", row.PeriodEnd);
            command.Parameters.AddWithValue("basis", row.Basis); command.Parameters.AddWithValue("frequency", row.Frequency);
            command.Parameters.AddWithValue("value", row.Value); command.Parameters.AddWithValue("currency", row.Currency);
            command.Parameters.AddWithValue("unit", row.Unit); command.Parameters.AddWithValue("source", row.Source);
            command.Parameters.AddWithValue("url", row.SourceUrl);
            command.Parameters.AddWithValue("page", NpgsqlTypes.NpgsqlDbType.Integer, (object?)row.PageNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("at", row.RetrievedAtUtc);
            await command.ExecuteNonQueryAsync(token);
        }
        await transaction.CommitAsync(token);
    }
}
