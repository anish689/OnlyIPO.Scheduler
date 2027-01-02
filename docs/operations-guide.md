# Scheduler operations and data quality

Maintained guide; source reviewed 28 December 2026. Owner: scheduler/release maintainer. This supersedes the dated [technical handover](OnlyIPO-Technical-Handover.md) for current operation. Read [production isolation](production-isolation.md), [backup runbook](production-backups.md) and [cross-repository status](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md) together.

## Pipeline and ownership

Upstox list/detail reads become stored source snapshots and the normalized IPO read model, timelines/documents/subscription observations. Tracking resolves listed instruments and daily prices. Financials store validated annual observations with source, basis/units and citations. The API owns migrations; this worker must not use database-owner credentials or infer a missing schema is permission to create it.

The React application calls the API, not Upstox or unapproved data providers. No GMP adapter or broker-application workflow is released. Retain evidence of source rights and do not assume a public quote endpoint grants redistribution permission. No paid provider is introduced.

## Execution modes

| Mode | Effect / boundary |
| --- | --- |
| `--run-once` | One catalogue/detail sync for configured statuses; writes data |
| `--tracking-once` | Bounded recent listed-price/instrument refresh; writes data |
| `--financials-preview` | Inspect one selected company's validated candidates without persistence; still makes provider calls |
| `--financials-once` | Persist one selected financial set; feature/slug settings required |
| `--financials-backfill` | Sequential bounded financial batch; SkipFresh avoids recent successful work |
| no one-shot argument | Periodic worker with configured interval/jitter; local option, not a second hosted writer |
| News modes | Explicit collection/review/publish/withdraw tooling; not part of hosted release schedule |

See [Program.cs](../src/IPOOnly.Scheduler/Program.cs), [SchedulerOptions](../src/IPOOnly.Scheduler/SchedulerOptions.cs) and [appsettings](../src/IPOOnly.Scheduler/appsettings.json). Missing token/connection, incorrect production destination or excessive connection-pool settings must fail rather than fall back to staging.

## Workflow contract

| Workflow | Requested UTC schedule | Identity/activation | Failure boundary |
| --- | --- | --- | --- |
| staging-refresh | 04:17 and 13:17 daily | main, staging environment, `STAGING_SCHEDULER_ENABLED` | Serial six partitions; fail-fast false |
| production-refresh | 07:07 and 16:07 daily | main, production environment, `PRODUCTION_SCHEDULER_ENABLED` | Separate concurrency; manual task/all supported |
| staging-refresh-watchdog | hourly :41 and refresh completion | staging flag; Actions metadata only | Two-hour grace; all six scheduled partitions |
| production-refresh-watchdog | hourly :53 and refresh completion | production flag; Actions metadata only | Three-hour grace; production-only incident |
| staging-subscriptions | 12:41 and 15:53 weekdays | staging only, scheduled runs require `STAGING_SCHEDULER_ENABLED` | [Closing and recovery checks](staging-subscriptions.md) |
| seo-publication | 06:33 and 18:33 daily | main, approved SHA, separate enable and schedule switches | [Staging acceptance before production](seo-publication.md) |
| notifications | 04:47 daily | main, production schedule disabled | [Independent delivery gate](notification-dispatch.md) |
| production-backup | 19:43 daily | separate main-only production-backup environment and enable/schedule flags | 25-minute budget; validated snapshot/restore/encrypted offsite verification |
| production-backup-watchdog | 22:13 daily and backup completion | schedule flag; no database credentials | Checks actual verified-upload success, not merely green/skipped run |

Production missed-trigger recovery is enabled independently of publication. [Recovery guards](bounded-refresh-recovery.md) exclude a failed or partial run. For example, [run 52167812930](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52167812930) failed in the closed partition and needs investigation under [incident 126](https://github.com/anish689/OnlyIPO.Scheduler/issues/126). Do not dispatch a missing-cycle recovery for that failure.

These are requested starts, not guarantees or continuous availability monitoring. Manual runs do not satisfy scheduled-refresh acceptance. Concurrent production refreshes serialize rather than cancel; maximum per-partition budgets are 10/10/10/20/30/50 minutes. All status-array entries are overridden deliberately because configuration binding can retain defaults. Watchlist reads are explicitly disabled in hosted tracking. News and general document enrichment are off; financial RHP fallback is a distinct enabled partition.

### Refresh incident diagnosis (reviewed 5 December 2026)

Use existing Actions history and safe partition diagnostics first. Separate absent schedule events, queued/active runs, unsuccessful partitions and source completeness. A later automatic run establishes that a trigger occurred; it does not account for every earlier expected cycle. GitHub creation/start timestamps do not identify the intended cron occurrence. Do not claim a provider scheduling cause from an operational status page alone.

With an authorized GitHub token supplied privately in `GH_TOKEN`, run this from the repository root for metadata-only diagnosis:

```sh
GITHUB_REPOSITORY=anish689/OnlyIPO.Scheduler REFRESH_ENVIRONMENT=staging node scripts/check-refresh.mjs --read-only
GITHUB_REPOSITORY=anish689/OnlyIPO.Scheduler REFRESH_ENVIRONMENT=production node scripts/check-refresh.mjs --read-only
```

`--read-only` reads one bounded Actions run page and at most six job lists, prints the due cycle, observed creation/start times and per-partition results, and exits nonzero when unhealthy. It neither reads nor writes issues and needs only repository/Actions read access. Without that argument the existing watchdog still manages its bot-owned incident. Unknown arguments fail before requests. No provider/database calls, new jobs, retry loop or activation are introduced.

The watchdog rejects a newer skipped, neutral or otherwise unsuccessful partition even if an older run succeeded within the due window. A completed newer run with absent/invalid completion evidence also remains unhealthy. An active newer run can finish while the existing scheduled success is still within the unchanged grace window. All six partitions still need scheduled success; manual and wrong-branch runs cannot close the incident.

### One-time recovery after a missing schedule

Both refresh workflows support explicit `task=all` for the same six serial partitions as a scheduled run. Staging's existing default `ipo` still refreshes only the four catalogue partitions. Production already supported `all`; staging now has the matching recovery option. Targeted tasks retain their original scope. No new cron, automated redispatch, permission, database role or paid runner is added.

Before dispatch, inspect the existing workflow's queued/in-progress runs and the latest partition failures. Do not add duplicate work to an active run, retry a provider denial/rate limit, or use full recovery when only one partition failed. For a genuinely missing cycle and authorized recovery, dispatch once on `main`:

```sh
gh workflow run staging-refresh.yml --repo anish689/OnlyIPO.Scheduler --ref main -f task=all
# Production is separate; only dispatch if its own cycle needs recovery.
gh workflow run production-refresh.yml --repo anish689/OnlyIPO.Scheduler --ref main -f task=all
```

Inspect all six partition results and their data/source evidence. Keep the original missed-cycle incident open: `workflow_dispatch` restores data but does not meet the watchdog's `event=schedule` acceptance. If the manual run fails, diagnose it; do not repeatedly dispatch. The existing environment isolation, non-cancelling concurrency, per-job deadlines and source cooldown behavior remain in force. Roll back the staging `all` option if its matrix differs from scheduled coverage; existing targeted tasks remain available.

See the [2 December investigation](scheduled-refresh-investigation-2026-12-02.md) for run IDs, unchanged response fingerprints, unresolved source metadata and the proposed release sequence. The local diagnostic/checker changes are not proof of hosted recovery.

## Financial coverage and failure handling

`FinancialBatch` distinguishes populated, unavailable and failed. RHP-specific 403/404/410 retain values and count unavailable coverage without failing the whole job solely for that issuer. Upstox/provider authentication errors, 429, RHP 5xx, database/identity/schema errors and transfer failures are not blanket-converted into success. Never scrape around a restriction, fabricate values or silently select an unreviewed replacement URL.

Interrupted successful RHP response bodies use the [bounded transfer policy](financial-highlights.md#interrupted-response-body-handling): at most one same-URL retry for confirmed premature-response end or connection reset, within the original deadline and a shared 30 MiB byte budget. Unknown I/O, HTTP denials/rate limits, cancellation, timeout and document-validation failures do not retry. Event 2004 records fixed transfer stage/category and byte counts; no raw URLs, bodies or exception messages. Recovery retains the first-failure evidence.

Consolidated annual statements take priority, then standalone. Only insufficient valid coverage enters the conservative RHP fallback. Explicit reviewed replacement URLs must match configured identity/checksum; validation failure retains last-good data. Successful sets less than 24 hours old can be skipped. Historical backfill counts describe that run, not today's catalogue or freshness.

When a workflow fails: inspect the affected partition and sanitized source code/status, distinguish access/token/rate-limit/database/coverage causes, honor provider backoff, and keep previously valid data. Verify corrected source/credentials privately, then dispatch only the necessary bounded task. Record whether the watchdog observed scheduled recovery and whether the owner received an alert. Do not print credentials or raw personal payloads.

## Release and recovery

Source code, enabled repository variables, provider run status and persisted completeness are separate evidence. Production scheduling was enabled and scheduled watchdog recovery/owner notification accepted in the 22–24 November release evidence; the older manual-only plan is superseded. Re-read actual run history for a fresh readiness decision instead of assuming schedules have remained healthy.

The [latest inspected scheduled backup](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52186489028) passed. The [backup runbook](production-backups.md) covers lost authorization, missing database grants, quota exhaustion, retention and isolated restore. Do not infer full recovery from a workflow result alone.

## Safe CLI diagnostics (1 December 2026 implementation)

Issue #80 adds UTC JSON lifecycle records: event 2001 starts a run with a generated JobRunId and allowlisted mode; 2002 records outcome/duration; 2003 records safe exception type for uncaught CLI failures. Uncaught failure or cancellation exits nonzero. Existing nonzero outcomes are preserved. Provider request logging is suppressed because its default messages include raw URLs; existing partition, coverage and failure-code messages remain. Continuous-worker error handling logs exception type rather than the exception object.

These lifecycle records do not replace partition/source completeness, backup verification or watchdog alerts. A continuous host shutdown is not proof that all jobs completed, and background-framework errors still require review. No collector, new schedule, provider request, paid service or monitoring activation was added. The wrapper excludes raw exception text, tokens, arguments and connection strings; existing framework/provider logs retain their own restricted-access policy.

Local validation: 148 tests passed, one existing isolated-PostgreSQL financial-store test skipped locally; CI's PostgreSQL service must cover that test before merge. Tests cover normal/nonzero exit, cancellation, a safe run ID and exception-secret exclusion. Deploy/merge evidence is separate from these local results. Rollback is code-only. Cross-repository acceptance: [observability checkpoint](https://github.com/anish689/OnlyIPO/blob/main/docs/observability-hardening-2026-12-01.md).
