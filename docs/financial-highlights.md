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

## Manual read-only source metadata diagnostic

Reviewed 2 December 2026; owner: scheduler maintainer, parent release owner approves merge/dispatch. Issue #85's three original RHP URLs are not exposed by the anonymous public IPO list. The normal detail endpoint requires `IPO.READ`; this diagnostic uses the existing staging scheduler database identity instead of activating accounts or fetching source documents.

The [manual-only workflow](../.github/workflows/financial-source-metadata.yml) has no inputs or schedule. It requires a `workflow_dispatch` event on main, uses the existing `staging` environment and `onlyipo-staging-refresh` concurrency lock, and has only `contents: read`. Checkout uses the repository's audited SHA; setup-dotnet pins the official v4 commit `67a3573c9a986a3f9c594539f4ab511d57bb3ce9`, resolved from the upstream tag on 2 December (no previous setup-dotnet SHA pin existed in this repository). Checkout uses the event's exact SHA; a pre-secret step verifies HEAD/ref/event and records SHA/run ID/attempt. The only credential available to the diagnostic step is `STAGING_DATABASE_CONNECTION`. The CLI validates that secret before opening a connection: exact host `aws-0-ap-southeast-1.pooler.supabase.com`, port `5432`, database `postgres`, role `onlyipo_scheduler.khkmdkyepgktwuqhvqwt`, nonempty password, `SSL Mode=VerifyFull` and `Root Certificate=/tmp/onlyipo-supabase-ca.crt` are required. Identity comes from the [documented staging inventory](https://github.com/anish689/OnlyIPO/blob/main/docs/hosting-phase-h1-release.md); the CA contract is maintained in [staging hosting](hosting-staging.md). Mismatched configuration fails closed without target/TLS overrides. The verified workflow CA checksum and environment protection rules remain. The diagnostic disables pooling/enlistment and bounds timeouts independently. No provider token, production identity, issue permission, artifact upload, new recurring job or paid runner is added.

After parent review, green exact-head CI and authorized merge, the concrete proposed dispatch is:

```sh
gh workflow run financial-source-metadata.yml -R anish689/OnlyIPO.Scheduler --ref main
```

Dispatch has not been authorized merely by this documentation. The workflow executes only `dotnet IPOOnly.Scheduler.dll --financial-source-metadata`. That CLI mode requires the single argument and `DOTNET_ENVIRONMENT=Staging`; it branches before host construction, DI/provider registration, token validation and any worker startup. Its only database configuration comes from `ConnectionStrings__IPOOnlyDatabase`. Mixed write/diagnostic arguments are rejected. The existing lifecycle logger reports only fixed mode/outcome and exception type on failure, never the exception object, connection string or raw database/provider error.

The [diagnostic implementation](../src/IPOOnly.Scheduler/Financials/FinancialSourceMetadata.cs) opens one non-pooled connection, sets session `default_transaction_read_only=on`, starts an explicit repeatable-read transaction and sets `TRANSACTION READ ONLY`. It applies a 15-second SQL timeout, two-second lock timeout and a 45-second CLI deadline, and explicitly rolls back before output. It projects only bounded identity/RHP fields from the latest stored Upstox detail snapshot for these fixed slugs:

- `integris-medtech-limited-ipo`
- `tmc-transformers-india-limited-ipo`
- `travelstack-tech-limited-ipo`

No raw JSON snapshot is transferred to the CLI; no market/user writes, migrations, provider/document requests or retry loop are implemented. The diagnostic workflow is not a watched refresh workflow, and its output cannot clear a refresh incident.

Logs contain three JSON records with fixed slug/issuer labels, UTC capture time, fixed evidence state, SHA-256 of the exact stored RHP URL, and optionally a public hostname/path/path kind. Identity must match the fixed slug and recognized issuer name before any path is shown. Current ingestion stores `summary.Id` as both the IPO slug and detail snapshot `SourceRecordId`; the diagnostic also requires the stored detail `data.id` to agree. SQL projects identity fields only when each is at most 256 bytes; oversized values become null, never an accepted truncated prefix. Actual stored identity remains to be observed; any disagreement produces `identity_mismatch` with no path. Host/path output is restricted to recognized SEBI public filing/document directories or Upstox IPO document directories over HTTPS. Queries (including empty `?`), fragments, userinfo, nonstandard ports, controls, path traversal, encoded delimiters, unknown hosts/paths and oversized values withhold the URL. No raw query/body, arbitrary issuer text or signed URL is printed. A URL hash is not a PDF-body checksum. `sebi_filing_page` describes a recognized URL route; `pdf_candidate` describes its path, not a fetched/validated document.

`review_required` means the three-issuer metadata lookup succeeded, not that financials recovered. Missing/mismatched/withheld metadata exits nonzero after safe records; connection/query failures produce only the safe lifecycle failure. Retain that failure; do not loosen allowlists or activate features to force green. Stored snapshot metadata cannot prove the exact URL fetched by a separate fresh-detail financial run. Review capture time and identity before mapping an official replacement.

Parent next action after reviewing a single diagnostic result: classify the original URLs, verify the proposed official RHP and body checksum, and prepare a narrowly scoped mapping/implementation if warranted. The separately acquired Travelstack candidate began with `%PDF-` but its local copy lacked a valid trailer/xref; it is distinct from the original 9022-byte HTML response and is not an approved replacement. No source re-download or financial acceptance is included in this diagnostic. Rollback is a normal code/workflow revert or simply not dispatching it; no data rollback or change to existing refresh/watchdog activation is needed.
