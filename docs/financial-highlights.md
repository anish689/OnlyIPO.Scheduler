# Financial ingestion operator notes

Maintained guide; reviewed 5 December 2026. Owner: scheduler maintainer. [Financial source strategy](financial-refresh-strategy.md) retains design/incident evidence; [operations](operations-guide.md) describes current failure classification.

The hosted financials partition runs separately from catalogue/tracking with `Financials__Enabled=true` and `Financials__SkipFresh=true`; other hosted partitions disable financial enrichment. Successful sets younger than 24 hours can be skipped. Upstox consolidated annual statements take priority, followed by standalone; insufficient valid coverage may use a conservative RHP parser. Request/schema/identity errors never justify fabricated replacement data.

Preview one existing local IPO without writing:

```sh
DOTNET_ENVIRONMENT=Development Financials__Slug='existing-local-slug' dotnet run --project src/IPOOnly.Scheduler -- --financials-preview
```

Replace the placeholder before running; preview still calls the provider. To persist use `Financials__Enabled=true` with `--financials-once`; `--financials-backfill` processes the eligible catalogue sequentially. Verify the local database and provider-call budget first. Hosted manual reruns use the selected workflow task instead of a duplicate long-running process.

Single-company operations have a three-minute deadline; the batch has a 45-minute deadline within the hosted 50-minute job budget. API/provider auth failures and HTTP429 stop the batch. **RHP-specific 403/404/410 count as unavailable coverage**, retain stored data and allow other companies to proceed. RHP5xx, other transfer/schema/database failures remain failures. This supersedes older notes that every issuer RHP403 necessarily fails the batch.

The parser requires supported annual statement layout, basis, units and dates, keeps page/source citations, and withholds ambiguous/scanned/conflicting values. No DRHP financial publication or guessed zeros. General RHP document-fact enrichment is a separate feature and remains disabled in hosted schedules. Reviewed official replacement URLs require their configured checksum and source identity.

Document validation rejects missing PDF headers and incomplete downloads before parsing. A malformed PDF remains a failed refresh, not unavailable coverage or a successful run. Diagnostics record only a fixed reason (`MissingPdfHeader`, `IncompleteDownload`, `InvalidPdf`), byte count, coarse media kind and SHA-256 fingerprint. They exclude document bodies, URLs and raw parser messages. A provider's media label alone does not reject valid PDF bytes. A successfully validated PDF without supported financial tables has explicit `UnsupportedTables` coverage and zero observations; the batch reports a separate unsupported-tables count. This is a parser coverage gap, not populated financials or a source failure. No observations or freshness timestamps are written for it; last-good data remains. These statuses are runtime results/logs, not a schema change.

On 1 December, manual staging run 46669076683 populated one issuer, reported 27 unavailable and failed three PDF parses (Integris Medtech, TMC Transformers India and Travelstack Tech). These diagnostics support investigation of issue82; they do not by themselves establish source recovery or explain the separately missing automatic workflow triggers. Manual recovery never substitutes for scheduled acceptance.

### Interrupted response-body handling

The downloader permits at most one fresh retry, only when a successful HTTP response is interrupted inside `ReadAsync` by typed `HttpIOException.ResponseEnded` or an `IOException` wrapping socket `ConnectionReset`. Classification never inspects message text. Cancellation, timeouts, TLS/authentication, HTTP status and protocol errors take precedence; unknown I/O remains a failure. Opening or disposing a stream cannot trigger a retry. Clean short-body/content-length mismatch, malformed PDF, checksum mismatch and parser failures do not retry.

The failed response and partial buffer are discarded. A second request uses the same exact URL after the existing two-second delay, within the original deadline; the deadline is never reset. The 30 MiB transfer limit is cumulative across both attempts, including discarded partial bytes. The second response still passes all source, checksum, document and coverage checks before saving. A second interruption fails normally and retains last-good data. This replaces the former broad `HttpIOException` catch; it is document-download resilience, not availability monitoring or a provider-denial bypass.

Event `2004 / SourceDiagnostic` retains the first failure even if recovery succeeds. It records only fixed stage/category, attempt, buffered bytes, optional declared length, elapsed milliseconds and retry eligibility. No exception object/message, URL, credentials or response body is logged. Job correlation and final failed/cancelled outcomes remain intact. The original production `IOException` below did not include this detail, so its precise stage/cause cannot be retrospectively inferred.

### Three-source investigation (reviewed 2 December 2026)

[Issue #85](https://github.com/anish689/OnlyIPO.Scheduler/issues/85) has completed its bounded source-correction acceptance, recorded below; scheduled-refresh acceptance remains separate in #82. The [dated investigation](scheduled-refresh-investigation-2026-12-02.md) records matching non-PDF fingerprints in manual, automatic staging and automatic production runs. HTML content alone does not establish a challenge, landing page, withdrawal or access restriction. Do not retry these URLs speculatively or treat the failures as unavailable coverage.

An authorized operator can inspect only the three issuers' stored metadata using [financial-source-evidence.sql](../scripts/financial-source-evidence.sql). Use an existing least-privilege database connection, selected privately through standard PostgreSQL connection settings. The script performs a read-only transaction with 15-second statement and two-second lock bounds, returns one latest detail snapshot per issuer, and rolls back. Missing metadata/identity mismatch stays explicit. It makes no source requests and changes no values, schema or grants.

Keep the output private because stored URLs may contain signed query strings. For example, after selecting the intended environment privately, redirect the output into an existing private directory outside Git:

```sh
umask 077
psql -X -q --csv -v ON_ERROR_STOP=1 -f scripts/financial-source-evidence.sql > /private/approved-location/source-evidence.csv
```

`/private/approved-location` is a placeholder, not a preconfigured connection or destination. Review snapshot timestamp/hash, provider identity, issuer name/ISIN and exact `stored_rhp_url` privately. Financials currently fetches fresh provider detail; a stored snapshot is not proof that the same URL was fetched by a particular financial run. If metadata is absent, stale or mismatched, stop and obtain authorized evidence instead of guessing URLs. Return only reviewed public URLs and identity evidence to the release owner.

Before replacement, distinguish a page URL from a direct document and confirm legitimate official availability and issuer identity. The existing configured replacements still apply only to exact-source HTTP 403/404. The separate, compiled reviewed-source mapping below resolves reviewed filing URLs before any document request; it does not crawl HTML or change generic fallback behavior. Unknown HTML, checksum mismatch, redirects, transfer errors and malformed PDFs remain failures. Keep existing failure accounting and request limits. Bounded staging acceptance and subsequent production acceptance require the release owner's review; then observe automatic six-partition recovery separately.

### Exact reviewed filing sources and bounded acceptance

Manual read-only diagnostic [46820839673](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46820839673) succeeded at merged metadata revision `fc2e05d`. All three latest detail snapshots were captured at `2026-12-01T14:22:03.265687Z` and passed identity checks. Their stored RHP URLs are the exact public filing pages in [ReviewedRhpSources.cs](../src/IPOOnly.Scheduler/Financials/ReviewedRhpSources.cs). This establishes stored source meaning, not proof of what a separate fresh-detail financial request fetched.

| Issuer slug | Exact filing URL | Reviewed direct PDF | PDF SHA-256 |
| --- | --- | --- | --- |
| `integris-medtech-limited-ipo` | `https://www.sebi.gov.in/filings/public-issues/nov-2026/integris-medtech-limited-rhp_98912.html` | `https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf` | `b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d` |
| `tmc-transformers-india-limited-ipo` | `https://www.sebi.gov.in/filings/public-issues/nov-2026/tmc-transformers-india-limited-rhp_103902.html` | `https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf` | `42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1` |
| `travelstack-tech-limited-ipo` | `https://www.sebi.gov.in/filings/public-issues/nov-2026/travelstack-tech-limited-rhp_103325.html` | `https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf` | `450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57` |

The selected database target slug must match its stored provider source ID whenever either identifies a reviewed issuer; batch and single-company commands enforce this before requesting provider detail. The expected slug must also equal the validated Upstox detail identity (or catalogue summary identity) before a mapped document request. Missing/cross-issuer identity fails closed. Exact ordinal source matching selects a fixed target and expected hash before download; the received body's hash must match before parsing. No configurable target override, new general host allowance, HTML request/crawler, spoofing or redirect following is added for these mappings. Other URLs on the issuer/BRLM hosts remain disallowed. Travelstack now uses the exact byte-identical SEBI copy verified on 5 December, as described below. Existing configured 403/404 replacement selection is unchanged. Both general and reviewed downloads use the bounded body-read recovery policy below.

The 2 December Travelstack SEBI candidate was an incomplete transfer and was not then a mapped target. The parent verified the separate Nuvama BRLM PDF against declared length, EOF, 492-page structure, RHP date and issuer/CIN. Initial cached-document checks of the generic parser returned zero supported observations for all three valid PDFs. The service now calls the [exact-document parser](reviewed-rhp-parser.md) inside the open PDF, before generic page extraction, with the computed body SHA-256 and reviewed direct PDF URL. Known-document validation failure propagates without generic fallback. Other documents retain the generic parser and explicit unsupported-table outcome.

Combined offline service validation returned six annual observations for each issuer; all 18 values, loss signs, basis, physical page, currency, unit, frequency and source URL matched the independently reviewed fixture. Each document used one in-memory HTTP response from the cached PDF, with no network or database access. This verifies integration, not deployed persistence or scheduled recovery. PR89 exact-head CI passed. Manual staging run 46825844155 on merge 503e0ac4 accepted all 18 values after committed saves. Production run 46826178798 committed Integris's six values, then stopped with TMC IOException; Travelstack was not attempted. That partial run is not production acceptance. Subsequent transfer-fix and hosted acceptance evidence is maintained in the [shared current status](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md).

### Final bounded acceptance — 2 December 2026

PR90 merged the independently reviewed transfer policy as `0722ff265466144ef8e2cbbb162bd2d2c19da572`. Exact-head [CI46829376353](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46829376353) passed on `8c349cc05b88b116f020494d624fae3213c578a8`: 300 .NET tests, 35 monitoring/workflow checks and 17 backup tests, with no skips and a warning/error-free build.

| Environment | Manual run on `0722ff2` | Completion UTC | Accepted output |
| --- | --- | --- | --- |
| Staging | [46829680385](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46829680385) | 2 Dec 07:06:16 | All three issuers; six observations each, 18 total |
| Production | [46830066781](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46830066781) | 2 Dec 07:09:07 | All three issuers; six observations each, 18 total |

The release owner compared each logged year, metric, value, source and basis against the independently reviewed RHP tables. Strict identity, source URL, hash, page and six-row validation ran before each save; result logging followed the awaited database transaction commit. There was no separate authenticated financial UI/readback in this checkpoint. Neither final run recorded a transfer-interruption event, so the retry path was exercised by fault tests, not these successful hosted runs. The earlier partial production failure remains preserved and its underlying I/O cause is unknown.

This satisfies the source correction's stated local/staging/production acceptance. It does not close the separate scheduled-refresh incident: the latest inspected genuine automatic runs remain staging 46763185486 and production 46808995250, both older revisions with financial failures. No manual trial may clear that evidence or imply continuous uptime. Existing schedules/watchdogs remain unchanged; no new recurring observation was started.

Both existing refresh workflows offer the manual task `financials-three-sources`. Defaults, schedules, six scheduled partitions, environment protections, secret names, concurrency and production connection guard remain unchanged. [The fixed script](../scripts/financials-three-sources.sh) requires manual main, accepts no arguments and runs Integris, TMC and Travelstack serially with `--financials-once` and one-second spacing. Only these invocations set `Financials__RequireReviewedCoverage=true`. Before fetching financials the command requires the exact reviewed filing/issuer; before saving it requires `Populated` and six validated observations covering both reviewed metrics for FY2024–FY2026, with the expected PDF source, basis, page, INR/crore units and annual frequency. Missing, unsupported, incomplete or wrong-provenance coverage throws before saving, producing a nonzero process exit that stops the script. Ordinary coverage/retention behavior remains unchanged. Each issuer keeps the existing three-minute deadline and the workflow uses the existing ten-minute task budget. The three-source run cannot satisfy scheduled watchdog recovery.

After the release owner reviews the combined code and CI, the proposed staging command is:

```sh
gh workflow run staging-refresh.yml -R anish689/OnlyIPO.Scheduler --ref main -f task=financials-three-sources
```

Review the exact head and each issuer's coverage status, observation count, citations and retained data. Unsupported coverage remains explicit in ordinary runs, but the strict fixed-three trial fails on it. Only after satisfactory staging acceptance may the owner authorize the same bounded task in `production-refresh.yml`. Neither command is authorized by this guide. No full-catalogue retry is needed for the three-source trial. Rollback uses a code/workflow revert; no schema/grant/schedule change or destructive financial deletion is introduced.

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

The completed single diagnostic supplied the three-source identities documented above. The diagnostic itself performs no source re-download or financial acceptance. Rollback is a normal code/workflow revert or simply not dispatching it; no data rollback or change to existing refresh/watchdog activation is needed.

### Gujarat Victory source correction (5 December 2026)

Issue #96 adds the exact Gujarat Victory SEBI filing-to-PDF mapping and annual table profile documented in the [reviewed RHP manifest](reviewed-rhp-parser.md#gujarat-victory-correction---5-december-2026). The six reviewed consolidated annual observations cover revenue from operations and total profit after tax for FY2024-FY2026, physical PDF page 276. The filing body hash matches the failed staging job, establishing why HTML reached the PDF reader. The existing three-source manual command retains its original scope. Validate this correction through the existing financial partition, retaining unavailable/failed counts and then checking saved financial data through authorized acceptance. Financial API reads require `Ipo.Read`; anonymous HTTP401 is not a persistence failure. No cadence, source-denial policy, schema or account/email activation is changed.

### Travelstack source-host recovery (5 December 2026)

Following two Nuvama HTTP502 outcomes, issue #99 switches the exact target to the SEBI PDF already linked by the original filing. The complete 15,512,423-byte, 492-page download is byte-identical to the previously reviewed document; hash, issuer binding, financial cells and validation remain unchanged. See [the source manifest](reviewed-rhp-parser.md#travelstack-official-host-recovery---5-december-2026). The prior failed transfer and production failures remain historical evidence. This changes provenance to the actual SEBI download URL; it does not republish the cached file, suppress 502 failures or add dynamic fallback/retries. Strict staged acceptance precedes production; the shared status records actual outcomes.
