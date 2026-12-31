using Npgsql;
namespace IPOOnly.Scheduler.Tests;

internal static class OfferSchema
{
    internal static async Task Create(NpgsqlDataSource db)
    {
        await using var setup = db.CreateCommand("""
            CREATE TABLE "IpoTimelineEvents" (
            "Id" uuid PRIMARY KEY, "IpoId" uuid REFERENCES ipos("Id"), "EventType" text, "Label" text,
            "EventDate" timestamptz, "AvailabilityStatus" text, "SourceName" text,
            "SourceUpdatedAt" timestamptz,"CreatedAtUtc" timestamptz,"UpdatedAtUtc" timestamptz,
            UNIQUE("IpoId","EventType"));
            """ + File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"up.sql")));
        await setup.ExecuteNonQueryAsync();
    }
}
