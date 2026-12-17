using IPOOnly.Scheduler.DataQuality;
using System.Text.Json;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace IPOOnly.Scheduler.Subscriptions;

internal record Offer(Guid Id, string Slug, string Company, string Board, DateOnly Open, DateOnly Close, int? Lot)
{
    // The fixed-price offer has no separate QIB reservation. Scope this finding to this exact issue.
    // https://www.transiqueadvisors.com/ipo-benchmarking/meta-tech-ventures-ipo/
    internal bool NoQib => Slug == "meta-tech-ventures-limited-ipo" && Board == "SME"
        && Open == new DateOnly(2026,12,15) && Close == new DateOnly(2026,12,17);
}

internal record Reading(string Source, DateTimeOffset AsOf, decimal Total, decimal? Qib, decimal Nii, decimal Retail)
{
    internal static readonly TimeSpan India = TimeSpan.FromMinutes(330);
    internal static DateOnly Day(DateTimeOffset time) => DateOnly.FromDateTime(time.ToOffset(India).Date);
    internal bool AfterClose => AsOf.ToOffset(India).Hour >= 17;
    internal bool Valid(Offer issue, DateOnly day, DateTimeOffset now) =>
        day >= issue.Open && day <= issue.Close && Day(AsOf) == day && AsOf <= now &&
        Total is >= 0 and <= 99999999.99m && Nii is >= 0 and <= 99999999.99m &&
        Retail is >= 0 and <= 99999999.99m && (issue.NoQib ? Qib is null : Qib is >= 0 and <= 99999999.99m);
}

internal sealed class SubscriptionFeed(HttpClient http, Action<string> report)
{
    internal const string Markets = "ipos.markets";
    internal const string List = "theipolist.in";
    private readonly Dictionary<string, List<string>> paths = new();
    private readonly HashSet<string> paused = new();
    private int calls;

    // Both sources expose public JSON. Never send credentials or visit a URL supplied by a feed.
    private async Task<JsonElement?> Fetch(string host, string path, CancellationToken token)
    {
        if (paused.Contains(host) || ++calls > 110) return null;
        try
        {
            using var response = await http.GetAsync("https://" + host + path, token);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode is 401 or 403 or 429 or >= 500) paused.Add(host);
                report($"Subscription feed {host} returned {(int)response.StatusCode}");
                return null;
            }
            return await response.Content.ReadFromJsonAsync<JsonElement>(token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            report($"Subscription feed {host} failed {ex.GetType().Name}");
            return null;
        }
    }

    public async Task LoadAsync(CancellationToken token)
    {
        var root = await Fetch(Markets, "/api/v1/subscription/index.json", token);
        if (root?.Field("issues").ValueKind != JsonValueKind.Array) return;
        foreach (var item in root.Value.Field("issues").EnumerateArray())
        {
            var path = item.Text("path");
            if (!Regex.IsMatch(path, @"\A/api/v1/subscription/[a-zA-Z0-9-]{1,100}\.json\z")) continue;
            var key = Key(item.Text("name"), item.Text("board"));
            if (!paths.TryGetValue(key, out var group)) paths[key] = group = [];
            group.Add(path);
        }
    }

    private static string Key(string name, string board) =>
        Regex.Replace(name.ToLowerInvariant(), @"\b(ipo|ltd|limited)\b|[^a-z0-9]", "") + ":" + board.ToLowerInvariant();

    internal static Reading? FromMarkets(Offer issue, JsonElement row)
    {
        if (!ReviewedIpoData.SameIssuer(issue.Company, row.Text("name")) ||
            !string.Equals(issue.Board, row.Text("board"), StringComparison.OrdinalIgnoreCase) ||
            row.Text("basis") != "exact" || row.Text("source") is not ("nse" or "bse") ||
            row.Time("as_of") is not { } at || row.Number("total_times") is not { } total ||
            row.Number("total_bid") is not >= 0 || row.Number("total_offered") is not > 0 ||
            Math.Abs(row.Number("total_bid")!.Value / row.Number("total_offered")!.Value - total) > 0.005m)
            return null;
        var cats = row.Field("categories");
        if (issue.Board == "SME" && row.Text("source") == "nse" &&
            cats.Field("RII").Number("times") == null && cats.Field("QIB").Number("times") == null &&
            cats.Field("NII").Number("times") == null)
            return ReviewedReservations.Calculate(issue, row, at, total);
        return cats.Field("NII").Number("times") is { } nii && cats.Field("RII").Number("times") is { } retail
            ? new Reading(Markets, at, total, cats.Field("QIB").Number("times"), nii, retail) : null;
    }

    internal static Reading? FromList(Offer issue, JsonElement root, string slug, DateOnly day)
    {
        var ipo = root.Field("ipo");
        if (ipo.Text("slug") != slug || !ReviewedIpoData.SameIssuer(issue.Company, ipo.Text("name")) ||
            !string.Equals(issue.Board, ipo.Text("board"), StringComparison.OrdinalIgnoreCase) ||
            ipo.Text("open_date") != issue.Open.ToString("yyyy-MM-dd") ||
            ipo.Text("close_date") != issue.Close.ToString("yyyy-MM-dd") ||
            (issue.Lot.HasValue && ipo.Number("lot_size_shares") != issue.Lot) ||
            root.Time("subscription_last_updated") is not { } at ||
            root.Field("subscription_by_day").ValueKind != JsonValueKind.Array) return null;
        var rows = root.Field("subscription_by_day").EnumerateArray().Where(x => x.Text("date") == day.ToString("yyyy-MM-dd")).ToArray();
        if (rows.Length != 1 || rows[0].Number("total_times") is not { } total ||
            rows[0].Number("nii_times") is not { } nii || rows[0].Number("retail_times") is not { } retail) return null;
        return new Reading(List, at, total, rows[0].Number("qib_times"), nii, retail);
    }

    public async Task<Reading?> GetAsync(Offer issue, DateOnly day, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        Reading? best = null;
        if (paths.TryGetValue(Key(issue.Company, issue.Board), out var matches) && matches.Count == 1 &&
            await Fetch(Markets, matches[0], token) is { } row &&
            FromMarkets(issue, row) is { } first && first.Valid(issue, day, now))
        {
            if (first.AfterClose) return first;
            best = first;
        }
        var slug = Regex.Replace(issue.Slug, @"(?:-(?:limited|ltd))?-ipo\z", "");
        if (Regex.IsMatch(slug, @"\A[a-z0-9-]{1,100}\z") &&
            await Fetch(List, "/data/ipos/" + slug + ".json", token) is { } doc &&
            FromList(issue, doc, slug, day) is { } fallback && fallback.Valid(issue, day, now) &&
            (best is null || fallback.AsOf > best.AsOf)) best = fallback;
        var reviewed = ReviewedReservations.LastDatedBook(issue, day);
        return reviewed != null && reviewed.Valid(issue, day, now) && (best == null || reviewed.AsOf > best.AsOf) ? reviewed : best;
    }
}

internal static class FeedFields
{
    internal static JsonElement Field(this JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    internal static string Text(this JsonElement obj, string name) =>
        obj.Field(name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";
    internal static decimal? Number(this JsonElement obj, string name) =>
        obj.Field(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDecimal(out var n) ? n : null;
    internal static DateTimeOffset? Time(this JsonElement obj, string name) =>
        obj.Text(name).EndsWith('Z') && obj.Field(name).TryGetDateTimeOffset(out var time) ? time : null;
}
