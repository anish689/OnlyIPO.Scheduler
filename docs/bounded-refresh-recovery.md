# Recovery for missed refresh triggers

**Observed 28 December 2026** · The production scheduler and production refresh recovery variables were both true. An existing failed run is excluded by the guard. Successful publication, backup and email delivery each have their own evidence.

Maintained operational guide, 6 December 2026. Owner: Stronghandz. Implements #103. This mitigates missed GitHub refresh triggers; it does not establish an independent scheduler or uptime/freshness guarantee.

The existing staging and production watchdogs retain their cron, per-partition assessment, grace periods, incident notifications and read-only Actions permissions. When a check fails, a separate, opt-in recovery job may dispatch the existing `task=all` workflow once for a missing cycle. No new cron, paid runner, provider request loop, database role, account permission or credential is added. Only this recovery job has temporary repository-scoped `actions:write` and `issues:write`; the observer retains `actions:read`. Neither receives application/provider/database secrets.

## Guards and durable limit

- Both the existing scheduler switch and the environment's recovery switch must be exactly `true`. Recovery defaults off when the variable is absent.
- The fixed repository/default branch, known environment and event type are checked. The target workflow must be active and have the expected path.
- The existing grace must have elapsed. A full recovery is not dispatched within 130 minutes of the next normal cycle, matching the six serial job budgets.
- Any run created in the due window prevents recovery, including manual, failed, partial, cancelled and successful runs. This does not retry ingestion/source failures.
- Any active refresh, including queued/waiting/pending/requested runs, blocks dispatch. Workflow-level non-cancelling concurrency remains shared with normal/manual refreshes.
- One bot-created matching incident must be open. Recent closed incidents are inspected too. A bot-authored per-environment/per-cycle claim is written **before** the single dispatch. The same watchdog concurrency group serializes recovery decisions.
- API errors, truncated/invalid metadata, ambiguous claim receipts and ambiguous dispatch outcomes stop recovery. No HTTP retries or redirect following. A consumed claim is not reset to obtain another automatic attempt.
- History is rechecked before claiming and before dispatch. The dispatched workflow receives `recovery_cycle` and checks it again before ingestion. If a delayed normal/manual run has appeared, if the cycle has changed, or if either switch is now off, recovery makes no provider/database calls. This guard has only Actions read access.

The normal scheduled/manual matrix remains the same. An ordinary manual dispatch leaves `recovery_cycle` blank. Operators should not invent a recovery cycle to bypass these guards. A stopped/failed recovery needs human inspection; existing last-good data is preserved by the worker.

## Rollout and rollback

Repository variables are independent:

| Environment | Existing scheduler switch | New recovery switch |
| --- | --- | --- |
| Staging | `STAGING_SCHEDULER_ENABLED` | `STAGING_REFRESH_RECOVERY_ENABLED` |
| Production | `PRODUCTION_SCHEDULER_ENABLED` | `PRODUCTION_REFRESH_RECOVERY_ENABLED` |

Merge only after exact-head CI. Enable staging first and run the existing watchdog to verify live metadata handling. A healthy current cycle must not dispatch anything. Record a naturally eligible recovery and its six partition outcomes separately from deterministic fixture tests. Enable production only after staged evidence supports it. Disable the recovery variable to roll back; normal refreshes and alerts continue. Already executing refreshes are not forcibly cancelled by changing a flag.

A dispatch receipt means GitHub accepted a request, not that the job completed. The watchdog's original failure remains visible and its incident stays open until all six partitions have a genuine scheduled success in the due window. Recovery success is useful data recovery, not scheduled-trigger incident closure. Both refresh and watchdog are hosted by GitHub and can be delayed; the fallback cannot compensate when both are unavailable. No claim of exactly-once global scheduling is made.

## Evidence and limits

On 5 December, scheduled runs 47525094915 (staging) and 47541265242 (production), both on be03c7c, completed all six partitions after earlier missed morning cycles. Their later watchdogs recovered. Those observations precede this change and are not acceptance of the new fallback. GitHub support ticket 5104143 was submitted with sanitized evidence and closed because the account does not qualify for private technical support, not because the missed events were resolved.

Local deterministic tests execute decision/claim/dispatch and execution-guard code using a strict fake API: duplicate claims, closed-incident claims, late schedules, active/manual/failed runs, wrong scope, disabled switches, malformed/truncated metadata, ambiguous writes, empty 204 responses, no retries and isolated production selection. They never contact a provider or database. Required CI also retains scheduler, PostgreSQL and encrypted-backup rehearsal coverage. Hosted acceptance and enablement must be recorded after merge; this guide is not evidence of either.

References: [GitHub schedule limitations](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule), [workflow run metadata](https://docs.github.com/en/rest/actions/workflow-runs), [workflow dispatch](https://docs.github.com/en/rest/actions/workflows#create-a-workflow-dispatch-event).
