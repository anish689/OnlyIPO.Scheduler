# Scheduled refresh investigation — 2 December 2026

Dated checkpoint, observed 2 December 2026 UTC. Owner: scheduler maintainer, coordinated by the parent release owner. Scope: [#82](https://github.com/anish689/OnlyIPO.Scheduler/issues/82), [#85](https://github.com/anish689/OnlyIPO.Scheduler/issues/85), scheduler diagnostics and PR preparation. Base: `3e38a3f88e6c9d3b2c5bdbb452a7b94bb100461b`. This is not approval to merge, dispatch, activate schedules, replace documents or close either incident. The [shared current status](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md) owns overall release readiness.

## Subsequent source-recovery checkpoint

The sections below preserve the original investigation. Since that checkpoint, watchdog PR87, read-only metadata PR88 and reviewed-source/parser PR89 have merged with exact-head CI. Diagnostic [46820839673](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46820839673) confirmed the three stored URLs are filing pages and identities match. [Financial ingestion notes](financial-highlights.md) own the reviewed PDF/hash/issuer mappings and current transfer contract.

On merge `503e0ac4f12703992e64951f042bdc1dc16e22f8`, bounded manual staging [46825844155](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46825844155) passed with six observations per issuer, 18 total, matching the independent document review. Production [46826178798](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46826178798) failed at 06:39:09 UTC after Integris committed six observations; TMC returned `IOException` and Travelstack was not attempted. No precise I/O stage/cause is available from that run. The failed issuer's last-good values remain. An issuer-published alternative TMC URL returned 403 and was rejected without another request or source substitution.

The transfer correction adds fixed diagnostics and narrowly classified body-read recovery; it does not retroactively make that production run successful. After PR90 merged as `0722ff265466144ef8e2cbbb162bd2d2c19da572`, final manual staging [46829680385](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46829680385) and production [46830066781](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46830066781) both accepted all three issuers and all 18 independently matched observations. Strict validation preceded each committed save. Neither run recorded a transfer-interruption event. The source correction meets #85 acceptance; genuine six-partition scheduled/watchdog recovery in #82 remains separate and open. See the [shared release checkpoint](https://github.com/anish689/OnlyIPO/blob/main/docs/release-workstreams-2026-12-02.md) for later evidence and the latest status; this record does not activate accounts, email, domains or availability monitoring.

## Original evidence and conclusions

Read issues and comments, Actions workflow/run/job metadata, and existing financial job logs before considering source requests. Raw logs, credentials, response bodies and private source metadata are excluded from this record. No provider or live database request was made.

The repository is public, active, not archived and has default branch `main`. Both refresh workflows report `active`; `STAGING_SCHEDULER_ENABLED` and `PRODUCTION_SCHEDULER_ENABLED` equal `true`. Their values were last updated on 28 September and 22 November respectively. Both run on main with actor/triggering actor `anish689`. The configured cron remains staging `17 4,13 * * *`, production `7 7,16 * * *`. Relevant workflow edits on 27 November changed the SDK, not the schedule.

| Observed event | UTC creation/start | Result and evidence |
| --- | --- | --- |
| Staging schedule [46452862095](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46452862095) | 30 Nov 15:39:36 | Six partitions successful; financial job `141967797481`: 241 attempted, 213 populated, 28 unavailable, 0 failed |
| Production schedule [46503107009](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46503107009) | 30 Nov 20:09:52 | Successful run in schedule history |
| Staging manual acceptance [46674335330](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46674335330) | 1 Dec 15:02:26 | Financial job `142737901632`: 30 attempted, 0 populated, 27 unavailable, 3 failed |
| Staging schedule [46763185486](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46763185486) | 1 Dec 22:46:08 | Five partitions successful; financial job `143056848138`: 243 attempted, 213 populated, 27 unavailable, 3 failed |
| Production schedule [46808995250](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46808995250) | 2 Dec 04:19:13 | Five partitions successful; financial job `143214143285`: 190 attempted, 162 populated, 25 unavailable, 3 failed |

The latest scheduled staging/production runs were created 31h06m32s and 32h09m21s after their respective preceding runs, despite two configured daily starts. `created_at` equals `run_started_at` for these runs; that does not expose GitHub's pre-creation scheduling queue. Staging's latest creation is 9h29m08s after the nearest preceding configured start; production's is 12h12m13s after it. These are comparisons, **not attribution to a particular intended occurrence**. The API does not establish whether earlier cron occurrences were delayed, dropped or affected by another platform condition.

Automatic triggering has resumed since the earlier issue comments. Complete scheduled-refresh acceptance has not recovered: financials still fails. Staging watchdog [46768723407](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46768723407) and production watchdog [46813165557](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/46813165557) failed after those automatic runs. Do not call a manual catch-up or five successful partitions recovery.

The parent's new failure-email report was checked against a fresh latest-12 run query: these remain the newest refresh/watchdog failures, with watchdog update times 1 December 23:20:15 UTC and 2 December 04:54:26 UTC respectively. Announcement/unsubscribe and notification workflow work remain with the parent. No full financial retry is authorized before source classification is corrected.

Watchdog job logs `143076290172` (staging) and `143228191201` (production) explicitly report five completed partitions, `financials: failure`, and exit code 1. The due cycles are 1 December 13:17 UTC and 16:07 UTC. These latest alerts are correct financial-failure alerts, not a watchdog API/setup error or merely a stale missing-trigger report.

[GitHub's scheduling documentation](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule) allows delayed/dropped scheduled events under high load. The workflows already use off-hour minutes. Recent activity, active workflow state, true gates and resumed automatic execution rule out an ongoing disabled-workflow/gate condition at inspection time; they do not prove GitHub's internal cause or account status during a historical gap. No cron re-registration, grace extension or redundant recurring job is justified by this evidence alone. Further cause attribution needs GitHub scheduling/audit evidence, not source retries or an availability probe.

## Financial source evidence

All three failed with `MissingPdfHeader`, HTTP-success responses and coarse media kind `html`. Byte count and SHA-256 were identical in all three inspected post-validation financial jobs:

| Issuer slug | Bytes | SHA-256 |
| --- | ---: | --- |
| `integris-medtech-limited-ipo` | 9001 | `2D847D0F6CD74AA7097EC984957DD9C40802EA225ACF1A65770503BA971C8F4A` |
| `tmc-transformers-india-limited-ipo` | 9152 | `96F21EDF04BD3A105C14BF9CE0FE5E54B0FB5CC453B496D7236B7F0F1651C9EE` |
| `travelstack-tech-limited-ipo` | 9022 | `112A3C2C7D0786199BD6D3D3079759876E2F84679ED3C2AD721B3B048E9BBB6D` |

This supports a persistent non-PDF response, not a transient parser-only failure. It does **not** identify what the HTML says or prove a particular provider restriction. Recent logs intentionally suppress URLs/bodies. The older 30 November financial log reports Integris unavailable without validated coverage and does not expose these three document URLs. Exact stored source URLs, contemporaneous identity metadata and official replacement checksums remain unverified. No synthetic URL, response interpretation or replacement was introduced. Last-good retention and failed accounting remain intact.

The prepared [read-only metadata query](../scripts/financial-source-evidence.sql) selects only these three issuers and their latest stored Upstox detail identity/RHP fields, capture times and snapshot hashes. It preserves missing rows and distinguishes mismatched identity or missing URL. An authorized operator must run it privately against the chosen environment; this investigation did not obtain or use a live database credential. Stored snapshots are not a log of the fresh detail fetched by every financial batch.

## Local changes and verification

The watchdog had a separate false-recovery defect: an older success within the due window could hide a newer skipped/neutral partition or a completed run with absent completion evidence. `assessRefresh` now rejects those outcomes, including invalid/future completion timestamps. This defect did not cause the schedule delivery gaps and did not hide the current explicit financial failures.

The checker now supports explicit `--read-only`, with the same unhealthy exit result, no issue API access and bounded Actions reads. Normal watchdog issue creation/update/recovery remains enabled. Diagnostics separate observed schedule creation/start from per-partition completion and explicitly avoid inferring the intended cron occurrence. CI includes real CLI tests with strict fake API sequences. There are no refresh schedule, activation flag, source request, credential, permission, email, runner or cost changes.

Local verification on macOS with Node 24.11.1, Python 3.9.6 and disposable PostgreSQL 17:

- 31 monitoring/CLI/workflow/backup-health tests passed, 0 failed, 0 skipped. CLI cases cover read-only success/failure, no issue access, unknown arguments, default incident creation, skipped-result non-recovery and legitimate recovery. The hosted workflow remains pinned to Node 22; exact-head CI is pending.
- 17 existing backup tests passed, 0 failed, 0 skipped, including isolated reader/snapshot/restore/encryption and negative paths. No real backup/Drive mutation occurred.
- Read-only SQL fixture passed: latest detail selected; market/list records excluded; missing issuer/detail retained; identity mismatch and blank URL reported; attempted write rejected and fixture rows retained. The disposable server was stopped. This is query validation, not hosted source evidence.
- The new read-only checker was also run once for each environment against live Actions metadata. Both correctly exited 1 with open/upcoming/closed/listed/tracking completed and financials failure. Due cycles were 1 December 13:17 UTC (staging) and 16:07 UTC (production). No issue API or hosted mutation was used.
- Full .NET build could not start: pinned SDK 10.0.404 is absent locally (installed SDKs 8.0.424 and 10.0.100). No .NET source or SDK/package pin was changed. .NET build/tests and dependency audit require the pinned SDK and exact-head CI; do not reuse PR #84's green result for this branch.

The branch is local and unmerged. Hosted acceptance, notification receipt and exact-head CI have not been performed. No `AGENTS.md` was present in the inspected worktree or its workspace ancestry; the maintained development workflow, documentation standard and current sources governed the changes.

## Concrete handoff and release sequence

1. Parent/release owner reviews this branch and publishes a focused PR referencing #82/#85 without closing either. Run required exact-head CI, including the pinned .NET build/audit/tests; review the final diff. The only workflow change is inclusion of the CLI regression tests in existing CI.
2. An authorized source-data operator privately runs the three-issuer metadata query, reviews identity/capture time and supplies reviewed public source facts. If stale/missing, obtain authorized metadata before fetching any document. Do not enable raw HTTP logs or export whole snapshots.
3. For each confirmed source, review whether it is a page, unavailable document or access-limited response. Obtain an authorized official RHP where appropriate, verify issuer identity and checksum, then prepare the exact source mapping and any narrowly required code change. The present 403/404 replacement path does not handle successful HTML; do not silently extend it or reinterpret failures as coverage gaps. No retry loop, bypass or guessed financials.
4. Report that concrete correction and request bounds to the parent before merge or hosted work. After review/authorization and green CI, use one bounded staging financial acceptance, verify counts/fingerprints/retention, and only then a bounded production acceptance. Stop on persistent source/auth/rate-limit failures instead of resending.
5. Observe subsequent real schedule events for both environments, all six partition outcomes and unchanged watchdog recovery. Document the earlier missed occurrences separately. If gaps recur, use the run IDs/timestamps and unchanged configuration in a GitHub support investigation; GitHub internal scheduling telemetry is an access dependency. No paid infrastructure or new recurring traffic is proposed.
6. Parent updates the shared current-status release record, distinguishing implemented, merged, deployed, enabled and accepted. Keep #82/#85 open until their respective acceptance is evidenced. Existing automatic schedules and watchdogs were neither disabled nor re-enabled by this work.

Rollback of this code is a normal revert of checker/tests/docs after review; it needs no data rollback, provider changes or activation changes. Do not disable a watchdog to conceal a release failure. Public launch and unrelated workstreams remain owned by the parent release plan.
