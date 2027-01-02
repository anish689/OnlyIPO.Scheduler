# Daily notification dispatch

**Production schedule disabled · 28 December 2026.** [PR verification](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52245487689) ran tests and skipped delivery. The schedule guard applies to scheduled runs. A manual send is a separate operation and requires explicit approval. Keep real addresses, credentials and private receipts out of this repository.

Maintained guide; reviewed 28 December 2026. Owner: Stronghandz maintainer.

This repository hosts only the fixed-target caller. The API owns consent, account
checks, provider credentials, quota, durable idempotency and delivery receipts.
The ingestion database role receives no new access. Public standard GitHub runners
and protected environments keep this within the current free plan. No availability
pings, paid plan, retries or extra hosted service are introduced.

`notifications.yml` runs network-free caller tests for its pull requests. Manual
execution selects staging/production and defaults to dry-run. A single daily
04:47 UTC / 10:17 IST production invocation requires repository variable
`PRODUCTION_NOTIFICATION_SCHEDULE_ENABLED=true`. Keep it off until hosted email
acceptance. GitHub may delay/drop schedules; a manual success is not proof of a
scheduled execution.

The cron `47 4 * * *` targets the first minute of the API window. The API clock
determines `reminderWindow` after the dispatch lock is acquired. For an in-window
start the API checks the time again after both categories finish. Between 10:17
inclusive and noon exclusive IST, `in_window` with zero planned is a normal
quiet day. `disabled` means delivery is unavailable. A scheduled send with
`too_early`, `too_late` or an older API's `unknown` requires review and fails
after reporting both categories. Dry runs can inspect readiness outside the
window. Announcements run independently. Check both counts before investigating,
because a batch may cross noon or accept announcements. Do not replay it.
Roll out the API field before activating any schedule.

A dry-run exits unsuccessfully if either category reports any suppression,
deferral or acceptance, including a positive planned count with a blocked
recipient. The summary reports aggregate counts and a preflight warning.
An expired approval can instead return HTTP 503. Stop and review the evidence.
Do not retry automatically or clear a daily slot. A normal send retains its
existing suppression rules. A quiet run or out-of-window diagnostic cannot
verify delivery. Keep the schedule off during an accounts-only or paid launch
that has not separately cleared reminder acceptance.

### Reading the caller result

Exit zero means the caller finished without an operational error. It grants no
release approval. For a validated response, read the first JSON line. The caller
derives `disposition` locally and always sets `releaseApproved` to `false`.
Missing or invalid results provide no clearance. Keep the two category flags,
counts, mode and window with the disposition for review.

| Disposition | Meaning |
| --- | --- |
| `unavailable` | The invocation failed or the response could not be validated. HTTP 503 alone cannot establish the cause. |
| `disabled` | Reminders disabled, even if announcements succeeded. A real API with neither category ready returns HTTP 503. |
| `inconsistent` | A disabled category reports work or send acceptances exceed planned work. The caller fails. |
| `blocked` | Deferrals or any dry-run acceptance or suppression. The caller fails. |
| `diagnostic` | Early, late or unknown window. Send mode fails even if some work completed. |
| `quiet` | In the window with no reminders planned. |
| `incomplete` | A send reports suppression or fewer acceptances than planned. Do not replay. |
| `eligible_preflight` | Clean in-window dry-run with at least one planned reminder. |
| `eligible_completion` | In-window send with reminders and matching planned and accepted counts across both categories. Delivery, receipt and release review remain separate. |

Create main-only, branch-only environments `notifications-staging` and
`notifications-production`; each stores only its distinct
`NOTIFICATION_DISPATCH_KEY` (48–128 characters). Do not store database/provider
keys here or reuse ingestion/backup environments. The API holds the matching
private key and explicit environment/enable settings. Keys never appear in logs.

The caller makes one POST to the fixed matching Render API, rejects redirects,
uses a bounded timeout and prints only aggregate counts. Deferred work or any
transport/configuration error fails the run without automatic retry. Preserve
GitHub's $0 paid-usage budget and existing owner failure-email notifications.
Inspect a failed run and provider status before a manual resend; never bypass
quota, consent, backoff or unresolved delivery records. Free capacity and hosting
wakes can delay or omit a delivery; no delivery-time guarantee.

Acceptance and API migration/release/rollback details are in the private companion
[notification runbook](https://github.com/anish689/OnlyIPO/blob/main/docs/notification-dispatch.md).
After acceptance, record the first actual scheduled execution.

To stop, disable
the repository schedule variable and API dispatch/category switches. Preserve
webhooks, signed unsubscribe, consent and delivery history. Netlify/availability
monitoring remain paused and unrelated to this workflow.
