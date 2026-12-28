# Daily notification dispatch

Maintained guide; reviewed 29 November 2026. Owner: Stronghandz maintainer.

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
determines `reminderWindow` after the dispatch lock is acquired. Between 10:17
inclusive and noon exclusive IST, `in_window` with zero planned is a normal
quiet day. `disabled` means delivery is unavailable. A scheduled send with
`too_early`, `too_late` or an older API's `unknown` requires review and fails
after reporting both categories. Dry runs can inspect readiness outside the
window. Announcements run independently. Check both counts before investigating,
because a batch may cross noon or accept announcements. Do not replay it.
Roll out the API field before activating any schedule.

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

The cron `47 4 * * *` targets the first minute of the API window. The API clock
determines `reminderWindow` after the dispatch lock is acquired. Between 10:17
inclusive and noon exclusive IST, `in_window` with zero planned is a normal
quiet day. `disabled` means delivery is unavailable. A scheduled send with
`too_early`, `too_late` or an older API's `unknown` requires review and fails
after reporting both categories. Dry runs can inspect readiness outside the
window. Announcements run independently. Check both counts before investigating,
because a batch may cross noon or accept announcements. Do not replay it.
Roll out the API field before activating any schedule. To stop, disable
the repository schedule variable and API dispatch/category switches. Preserve
webhooks, signed unsubscribe, consent and delivery history. Netlify/availability
monitoring remain paused and unrelated to this workflow.
