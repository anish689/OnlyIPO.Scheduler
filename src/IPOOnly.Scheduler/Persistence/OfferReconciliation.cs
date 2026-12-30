using IPOOnly.Scheduler.DataQuality;
using IPOOnly.Scheduler.Upstox;
using Npgsql;


namespace IPOOnly.Scheduler.Persistence;

internal static class OfferIdentity
{
    internal static string? Validate(string? summary, string? detail)
    {
        var values = new[] { summary, detail }.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim().ToUpperInvariant()).Distinct().ToArray();
        if (values.Length == 0) return null;
        var isin = values[0];
        if (values.Length != 1 || isin.Length != 12 || !isin.StartsWith("IN", StringComparison.Ordinal)
            || !char.IsAsciiDigit(isin[11]) || !isin.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("Conflicting or malformed instrument identity.");
        var digits = string.Concat(isin.Select(c => char.IsAsciiDigit(c) ? c.ToString() : (c - 'A' + 10).ToString()));
        var sum = digits.Reverse().Select((c, i) => (c - '0') * (1 + i % 2)).Sum(n => n > 9 ? n - 9 : n);
        return sum % 10 == 0 ? isin : throw new InvalidDataException("Instrument checksum mismatch.");
    }
}

public sealed partial class IpoRepository
{
    private sealed record Prior(Guid Id, IpoRecord Row, string? Isin, DateTimeOffset? Clock, bool Withdrawn, bool Alias);

    private static InvalidDataException Hold() => new("Conflicting or ambiguous offer. Quarantine for review.");

    // Low-volume catalogue: serialize identification, legacy adoption, slug reservation and timeline.
    // No network enrichment is performed while the transaction is open.
    private async Task<Guid?> ReconcileAsync(IpoRecord input, bool supplemental, CancellationToken token)
    {
        await using var connection = await dataSource.OpenConnectionAsync(token);
        await using var tx = await connection.BeginTransactionAsync(token);
        await using (var gate = new NpgsqlCommand("LOCK TABLE ipos, ipo_offer_state, ipo_offer_alias IN SHARE ROW EXCLUSIVE MODE", connection))
            await gate.ExecuteNonQueryAsync(token);
        var candidates = new List<Prior>();
        await using (var query = new NpgsqlCommand("""
            SELECT s.isin, s.listing_clock, coalesce(s.withdrawn,false),
                   EXISTS(SELECT FROM ipo_offer_alias a WHERE a.slug=@slug AND a.ipo_id=i."Id"), i.*
            FROM ipos i LEFT JOIN ipo_offer_state s ON s.ipo_id=i."Id"
            """, connection))
        {
            Add(query, "slug", input.Slug);
            await using var reader = await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var isin = reader.IsDBNull(0) ? null : reader.GetString(0);
                var slug = reader.GetString(reader.GetOrdinal("Slug"));
                var name = reader.GetString(reader.GetOrdinal("CompanyName"));
                if (slug != input.Slug && !reader.GetBoolean(3) && !ReviewedIpoData.SameIssuer(name, input.CompanyName)
                    && (isin == null || isin != input.InstrumentIsin)) continue;
                candidates.Add(new(reader.GetGuid(reader.GetOrdinal("Id")), ReadRecord(reader, slug, name), isin,
                    reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1), reader.GetBoolean(2), reader.GetBoolean(3)));
            }
        }
        if (input.OpenDate > input.CloseDate || string.IsNullOrWhiteSpace(input.CompanyName) || string.IsNullOrWhiteSpace(input.Slug)) throw Hold();
        var prior = Resolve(input, candidates);
        if (prior == null && input.Status == "Withdrawn") throw Hold();
        var old = prior?.Row;
        if (supplemental && old != null && old.SourceName != "Reviewed public sources") return null;
        var current = old != null && input.SourceUpdatedAt < old.SourceUpdatedAt ? old : input;
        if (old != null && current != old && current.ListingDate == null && current.OpenDate == null && current.CloseDate == null)
            current = current with { LotSize = old.LotSize ?? current.LotSize, PriceBandMaximum = old.PriceBandMaximum ?? current.PriceBandMaximum,
                PriceBandMinimum = old.PriceBandMinimum ?? current.PriceBandMinimum, MinimumInvestment = old.MinimumInvestment ?? current.MinimumInvestment };
        var listing = old?.ListingDate;
        var clock = prior?.Clock ?? (listing.HasValue ? old!.SourceUpdatedAt : null);
        var withdrawn = prior?.Withdrawn == true || old?.Status == "Withdrawn";
        // A status-only observation has no authority to withdraw a dated admission.
        if (!withdrawn && old != null && current.Status == "Withdrawn") current = old;
        var reviewed = false;
        if (prior != null)
        {
            await using var review = new NpgsqlCommand("""
                SELECT issued_at, listing_date::timestamp AT TIME ZONE 'UTC', withdrawn FROM ipo_listing_review
                WHERE ipo_id=@id AND issued_at<=@observed ORDER BY issued_at DESC LIMIT 1
                """, connection);
            Add(review, "id", prior.Id);
            Add(review, "observed", input.UpdatedAt);
            await using var reader = await review.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token))
            {
                var issued = reader.GetFieldValue<DateTimeOffset>(0);
                if (!clock.HasValue || issued > clock)
                {
                    clock = issued;
                    reviewed = true;
                    withdrawn = reader.GetBoolean(2);
                    listing = withdrawn ? null : reader.GetFieldValue<DateTimeOffset>(1);
                }
            }
        }
        // Fetch time establishes observation, never authority to replace a known value.
        if (!withdrawn && listing == null && input.ListingDate != null && input.Status != "Withdrawn")
        {
            listing = input.ListingDate;
            clock = input.SourceUpdatedAt;
        }
        if (old != null && current.Slug != old.Slug)
            current = ReviewedIpoData.Apply(current with { Slug = old.Slug });
        var rowToSave = current with
        {
            Slug = old?.Slug ?? input.Slug,
            CompanyName = old?.CompanyName ?? input.CompanyName,
            OpenDate = current.OpenDate ?? old?.OpenDate,
            CloseDate = current.CloseDate ?? old?.CloseDate,
            AllotmentDate = current.AllotmentDate ?? old?.AllotmentDate,
            RefundDate = current.RefundDate ?? old?.RefundDate,
            DematCreditDate = current.DematCreditDate ?? old?.DematCreditDate,
            ListingDate = listing,
            Status = withdrawn ? "Withdrawn" : reviewed && current.Status == "Withdrawn" ? "Closed" : current.Status
        };
        if (rowToSave.OpenDate > rowToSave.CloseDate || rowToSave.ListingDate < rowToSave.CloseDate || rowToSave.ListingDate < rowToSave.AllotmentDate) throw Hold();
        var id = await UpsertCoreAsync(connection, rowToSave, supplemental, token);
        if (!id.HasValue) return null;
        await using (var state = new NpgsqlCommand("""
            INSERT INTO ipo_offer_state(ipo_id,isin,opens,closes,listing_clock,withdrawn)
            VALUES (@id,@isin,@opens,@closes,@clock,@withdrawn)
            ON CONFLICT (ipo_id) DO UPDATE SET isin=excluded.isin, opens=excluded.opens,
              closes=excluded.closes,listing_clock=excluded.listing_clock,withdrawn=excluded.withdrawn;
            INSERT INTO ipo_offer_alias(slug,ipo_id,evidence) VALUES (@slug,@id,@basis)
            ON CONFLICT (slug) DO NOTHING;
            """, connection))
        {
            Add(state,"id",id); Add(state,"isin",prior?.Isin ?? input.InstrumentIsin);
            Add(state,"opens",rowToSave.OpenDate); Add(state,"closes",rowToSave.CloseDate);
            Add(state,"clock",clock); Add(state,"withdrawn",withdrawn); Add(state,"slug",input.Slug);
            Add(state,"basis",input.Slug == rowToSave.Slug ? "original slug" : "issuer, ISIN and subscription window");
            await state.ExecuteNonQueryAsync(token);
        }
        var events = new UpstoxIpoMapper().MapTimeline(rowToSave, rowToSave.UpdatedAt)
            .Select(e => e with { SourceName = rowToSave.SourceName,
                SourceUpdatedAt = e.EventType switch
                {
                    "ListingDate" => clock ?? rowToSave.SourceUpdatedAt,
                    "AllotmentDate" when !supplemental => e.SourceUpdatedAt,
                    _ => rowToSave.SourceUpdatedAt
                } }).ToArray();
        await ReplaceTimelineEventsAsync(connection,id.Value,events,token);
        await tx.CommitAsync(token);
        return id;
    }

    private static IpoRecord ReadRecord(NpgsqlDataReader reader, string slug, string name)
    {
        T Get<T>(string key) => reader.GetFieldValue<T>(reader.GetOrdinal(key));
        T? Value<T>(string key) where T : struct => reader.IsDBNull(reader.GetOrdinal(key)) ? null : Get<T>(key);
        string? Text(string key) => reader.IsDBNull(reader.GetOrdinal(key)) ? null : Get<string>(key);
        return new(slug, name, Text("Description"), Get<string>("Status"), Get<string>("MarketType"),
            Get<int>("Exchanges"), Value<decimal>("IssueSize"), Value<decimal>("PriceBandMinimum"),
            Value<decimal>("PriceBandMaximum"), Value<int>("LotSize"), Value<decimal>("MinimumInvestment"),
            Value<decimal>("FaceValue"), Value<DateTimeOffset>("OpenDate"), Value<DateTimeOffset>("CloseDate"),
            Value<DateTimeOffset>("AllotmentDate"), Value<DateTimeOffset>("RefundDate"), Value<DateTimeOffset>("DematCreditDate"),
            Value<DateTimeOffset>("ListingDate"), Text("Registrar"), Value<decimal>("OverallSubscription"),
            Text("DrhpDocumentUrl"), Text("RhpDocumentUrl"), Get<string>("SourceName"), Get<string>("SourceUrl"),
            Get<DateTimeOffset>("SourceUpdatedAt"), Get<DateTimeOffset>("CreatedAt"), Get<DateTimeOffset>("UpdatedAt"));
    }

    private static Prior? Resolve(IpoRecord input, List<Prior> candidates)
    {
        static bool SameLegacyWindow(Prior a, Prior b) => a.Row.OpenDate.HasValue && a.Row.CloseDate.HasValue &&
            a.Row.OpenDate == b.Row.OpenDate && a.Row.CloseDate == b.Row.CloseDate;
        bool SameWindow(Prior p) => input.OpenDate != null && input.CloseDate != null &&
            input.OpenDate == p.Row.OpenDate && input.CloseDate == p.Row.CloseDate;
        bool Distinct(Prior p) => input.OpenDate > p.Row.CloseDate || input.CloseDate < p.Row.OpenDate;
        bool Issuer(Prior p) => ReviewedIpoData.SameIssuer(input.CompanyName,p.Row.CompanyName);
        var known = candidates.SingleOrDefault(p => p.Alias);
        var direct = candidates.SingleOrDefault(p => p.Row.Slug == input.Slug);
        var prior = known ?? direct;
        if (prior != null)
        {
            if (direct != null && direct != prior && (!Issuer(direct) || !SameLegacyWindow(direct, prior))) throw Hold();
            if (!Issuer(prior) || Distinct(prior) ||
                (input.OpenDate != null && prior.Row.OpenDate != null && input.OpenDate != prior.Row.OpenDate) || (prior.Isin != null && input.InstrumentIsin != null && prior.Isin != input.InstrumentIsin)
                || (prior.Row.Slug != input.Slug && (prior.Isin == null || prior.Isin != input.InstrumentIsin))) throw Hold();
            return prior;
        }
        if (candidates.Count == 0) return null;
        var matches = candidates.Where(p => p.Isin != null && p.Isin == input.InstrumentIsin && Issuer(p) && SameWindow(p)).ToArray();
        if (matches.Length == 1 && candidates.All(p => p == matches[0] || Distinct(p))) return matches[0];
        if (input.OpenDate != null && input.CloseDate >= input.OpenDate && input.InstrumentIsin != null &&
            candidates.All(p => Issuer(p) && p.Row.OpenDate != null && p.Row.CloseDate != null && Distinct(p))) return null;
        throw Hold();
    }
}
