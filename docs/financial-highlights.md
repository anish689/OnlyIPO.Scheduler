# Financial ingestion operator notes

Maintained guide; reviewed 27 November 2026. Owner: scheduler maintainer. [Financial source strategy](financial-refresh-strategy.md) retains design/incident evidence; [operations](operations-guide.md) describes current failure classification.

The hosted financials partition runs separately from catalogue/tracking with `Financials__Enabled=true` and `Financials__SkipFresh=true`; other hosted partitions disable financial enrichment. Successful sets younger than 24 hours can be skipped. Upstox consolidated annual statements take priority, followed by standalone; insufficient valid coverage may use a conservative RHP parser. Request/schema/identity errors never justify fabricated replacement data.

Preview one existing local IPO without writing:

```sh
DOTNET_ENVIRONMENT=Development Financials__Slug='existing-local-slug' dotnet run --project src/IPOOnly.Scheduler -- --financials-preview
```

Replace the placeholder before running; preview still calls the provider. To persist use `Financials__Enabled=true` with `--financials-once`; `--financials-backfill` processes the eligible catalogue sequentially. Verify the local database and provider-call budget first. Hosted manual reruns use the selected workflow task instead of a duplicate long-running process.

Single-company operations have a three-minute deadline; the batch has a 45-minute deadline within the hosted 50-minute job budget. API/provider auth failures and HTTP429 stop the batch. **RHP-specific 403/404/410 count as unavailable coverage**, retain stored data and allow other companies to proceed. RHP5xx, other transfer/schema/database failures remain failures. This supersedes older notes that every issuer RHP403 necessarily fails the batch.

The parser requires supported annual statement layout, basis, units and dates, keeps page/source citations, and withholds ambiguous/scanned/conflicting values. No DRHP financial publication or guessed zeros. General RHP document-fact enrichment is a separate feature and remains disabled in hosted schedules. Reviewed official replacement URLs require their configured checksum and source identity.

Document validation rejects missing PDF headers and incomplete downloads before parsing. A malformed PDF remains a failed refresh, not unavailable coverage or a successful run. Diagnostics record only a fixed reason (`MissingPdfHeader`, `IncompleteDownload`, `InvalidPdf`), byte count, coarse media kind and SHA-256 fingerprint. They exclude document bodies, URLs and raw parser messages. A provider's media label alone does not reject valid PDF bytes. Existing size/deadline/cancellation limits and last-known-good retention still apply; validation adds no retries or source fallback.

On 1 December, manual staging run 46669076683 populated one issuer, reported 27 unavailable and failed three PDF parses (Integris Medtech, TMC Transformers India and Travelstack Tech). These diagnostics support investigation of issue82; they do not by themselves establish source recovery or explain the separately missing automatic workflow triggers. Manual recovery never substitutes for scheduled acceptance.

### Three-source investigation (reviewed 2 December 2026)

[Issue #85](https://github.com/anish689/OnlyIPO.Scheduler/issues/85) remains open. The [dated investigation](scheduled-refresh-investigation-2026-12-02.md) records matching non-PDF fingerprints in manual, automatic staging and automatic production runs. HTML content alone does not establish a challenge, landing page, withdrawal or access restriction. Do not retry these URLs speculatively or treat the failures as unavailable coverage.

An authorized operator can inspect only the three issuers' stored metadata using [financial-source-evidence.sql](../scripts/financial-source-evidence.sql). Use an existing least-privilege database connection, selected privately through standard PostgreSQL connection settings. The script performs a read-only transaction with 15-second statement and two-second lock bounds, returns one latest detail snapshot per issuer, and rolls back. Missing metadata/identity mismatch stays explicit. It makes no source requests and changes no values, schema or grants.

Keep the output private because stored URLs may contain signed query strings. For example, after selecting the intended environment privately, redirect the output into an existing private directory outside Git:

```sh
umask 077
psql -X -q --csv -v ON_ERROR_STOP=1 -f scripts/financial-source-evidence.sql > /private/approved-location/source-evidence.csv
```

`/private/approved-location` is a placeholder, not a preconfigured connection or destination. Review snapshot timestamp/hash, provider identity, issuer name/ISIN and exact `stored_rhp_url` privately. Financials currently fetches fresh provider detail; a stored snapshot is not proof that the same URL was fetched by a particular financial run. If metadata is absent, stale or mismatched, stop and obtain authorized evidence instead of guessing URLs. Return only reviewed public URLs and identity evidence to the release owner.

Before replacement, distinguish a page URL from a direct document and confirm legitimate official availability and the issuer identity. Record the replacement PDF checksum. The current replacement mechanism applies only to exact-source HTTP 403/404; it does not automatically fall back on HTTP-success HTML. Any extension needs separate reviewed code/tests and confirmed source evidence. Keep existing failure accounting and request limits. One bounded staging financial acceptance and subsequent production acceptance require the release owner's concrete plan; then observe automatic six-partition recovery separately. Do not run this query or a financial batch merely to validate documentation.

Tests cover source ordering, unavailable versus failure handling, signs/units/basis, bounded transfer, malformed responses, retained data and controlled PDF extraction. They do not certify every issuer layout or current upstream completeness. Use recorded run counts only for the timestamp/revision that produced them; see [current release status](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md).
