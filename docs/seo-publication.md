# Fresh bilingual public-data publication

Maintained operations guide. Owner: Stronghandz / release maintainer. Reviewed 29 December 2026. Tracks [issue117](https://github.com/anish689/OnlyIPO.Scheduler/issues/117) and [frontend issue218](https://github.com/anish689/only-ipo-web/issues/218). Implementation and manual/natural hosted acceptance are separate; consult the [release index](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md) for observed state.

## Scope and architecture

The public operations runner orchestrates the existing Cloudflare Git builds for `youripo-staging` and `youripo-production`. The private frontend repository stays within its existing Cloudflare Git integration. The controller has no database, account, email, broker or ingestion credentials. It never captures private data or stores snapshots in this repository. Native builds capture only anonymous public API data and render both English and Hindi before publication.

The workflow runs only from main, in the `seo-publication` environment restricted to main. Its standard Ubuntu runner is free for this public repository. No artifacts or caches are uploaded. The native build command is `npm run build:seo:publication`, destination `dist`. Ordinary Git auto-deploy is disabled on both projects, and preview branches remain disabled. Environments keep their distinct identities and feature flags; code promotion never activates accounts, email, brokers, indexing or the final domain.

## Checking the hosted pages

After a successful build and commit check, the controller waits 60 seconds for the public hosts to update before making a single acceptance pass. It checks both languages on the home, IPO and allotment routes, including the HTML expiry against the manifest. Reusing a fresh manifest still requires passing these page checks. A failed staging check stops promotion. Newly built deployments retain the existing rollback, cooldown and attempt limits.

Use the fixed route, status and failed check names in the log to investigate. A working immutable preview alone cannot establish that the public host passed. Keep response bodies and cookies out of public logs.

Staging test membership requires the saved staging Pages flags `VITE_MEMBERSHIP_ENABLED=true` and `VITE_MEMBERSHIP_EARLY_BIRD_PAISE=14900`. Live billing must stay disabled. A change in the staging offer invalidates reuse of the previous staging bundle and consumes a normal build slot. Both homepages must show the offer, prices and test notice. The publisher does not set the flags or grant Plus approval.

The publisher requires the staging offer on ordinary and one-time runs. Before reserving a new staging build, it checks capacity and sends one unauthenticated GET to the fixed staging health URL. A timeout, non-200 response, Retry-After header or response other than Healthy stops the run before any write. A Render hibernation limit is reported separately. A passing check cannot guarantee that subsequent data requests will succeed.

The public catalogue can show the Plus plan without accepting payments. The approved display uses `PRODUCTION_PLUS_OFFER_PAISE=14900` on the canonical production project with account and membership access off. Both language versions must show the ₹149 offer, ₹299 comparison, closed-subscription notice and terms. An older free-only build is ineligible for reuse. Remove the display setting before a separately approved live release. Never set the staging test flag in the production catalogue.

## Required configuration

| Location | Setting | Purpose |
| --- | --- | --- |
| Repository variable | `SEO_PUBLICATION_ENABLED` | Explicit master switch, initially false |
| Repository variable | `SEO_PUBLICATION_SCHEDULE_ENABLED` | Separately enable natural schedule after manual acceptance |
| Repository variable | `SEO_APPROVED_COMMIT` | Full accepted frontend main SHA |
| Repository variable | `SEO_CANONICAL_PUBLICATION_ENABLED` | Allows the matching production apex search policy only. The account and mail switches remain independent. |
| Main-only `seo-publication` environment secret | `SEO_CLOUDFLARE_PAGES_TOKEN` | Account-restricted Pages Edit token; no DNS, billing or user-token permissions |
| Existing Pages projects | Build command and auto-build controls above | Native private-source build |
| Separate branch | `ops/seo-publication-state` | Durable cooldown and sanitized acceptance records |

The Pages token can manage Pages projects within the chosen account; Cloudflare does not offer a two-project scope here. The controller itself fixes the two destinations. Store only this token in GitHub's environment secret, never a global key, Wrangler OAuth token, password or private repository token. Rotation/revocation belongs to the owner; failed authentication stops builds. Keep expiry in the owner's credential inventory. `GITHUB_TOKEN` writes only the separate state path through this implementation, but GitHub's contents permission is repository-wide; main branch protection and exact reviewed workflow revisions remain necessary controls.

## Verified publication history

[Run 52016673321](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52016673321) succeeded on a natural schedule. Four later runs failed through [52236932569](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52236932569). The most recent run accepted staging, then production failed. The 28 December production homepage check returned 503 after the previous snapshot expired. The schedule and canonical publication switches were enabled. No release gate was relaxed.

Before publishing a new approved revision, compare current main, the accepted SHA, live manifests, persisted retry times and rolling attempt counts. A staging-only test bundle may report a separate source run. It cannot be reused as a production snapshot or as proof that a main build passed. Leave the state branch and cooldowns intact.

## State and bounded execution

Initialize `seo-publication-state.json` on the state branch from `initialState()` only for first setup. Missing/corrupt state fails closed. Every write includes the previous Git blob SHA, so a concurrent update stops before another deployment. Workflow concurrency does not cancel an in-flight run. A 24-hour reservation is committed before any native build; interruption cannot silently reset cooldown. Capture results may extend backoff beyond that reservation when Render supplies a longer Retry-After.

Each environment permits at most four attempts in a rolling day; routine cadence is two. The controller reuses an accepted same-SHA publication only when capture is under six hours old, source refresh under 36 hours old and more than one hour remains before expiry, with a matching hosted manifest. Otherwise it reserves, patches four publication lease variables, verifies unrelated project settings are identical, and submits one native build. No capture/build retry occurs. Provider status polling does not call the application API.

A build checks its actual Git SHA against approval, its lease and persisted cooldown before public capture. Source refresh must be current and snapshot completeness/unique records must pass. The public source timestamp is not replaced by the capture timestamp. Native build failure retains the previous deployment. Successful deployment must pass revision, manifest, bilingual HTML, host-specific robots and real-404 checks. Verify private-route noindex on the apex and the gated Pages preview. The canonical production check also validates the public sitemap. A failed hosted check rolls back to the previous canonical deployment; production is never attempted after staging failure. Ambiguous submission, unfinished deployment or unverified rollback sets `needsReview` and stops future builds even after cooldown. Inspect the provider before repairing that flag; never clear it merely to retry.

## Operation and cost

Dispatch `seo-publication.yml` with `target=staging` first. After hosted acceptance, `target=both` verifies/reuses staging then publishes production. Only after those results are accepted should the schedule switch be true. The cron requests 00:03 and 12:03 IST (18:33 and 06:33 UTC). GitHub may delay or miss delivery. Preserve expiry at India midnight and report gaps accurately; the browser can still revalidate through its existing public path. This is data publishing, not a keepalive or uptime monitor.

Normal cadence means 124 Cloudflare builds per 31 days, bounded to 248 attempts by the daily cap, within the current Free account-wide 500-build allowance before other projects use it. Check account usage before activation and release. No plan upgrade is permitted by this workflow. If quota is exhausted, stop, retain the artifact and respect its expiry. No private-repository runner, extra paid service or snapshot storage is introduced.

## Failure handling and rollback

Review a failed workflow in GitHub Actions. Logs show environment, deployment, approved SHA, counts, source/expiry times, cooldown and rollback state only. They do not include raw provider logs or credentials. On `needsReview`, inspect the named Cloudflare deployment and canonical artifact. Cancel a still-active build through the provider if needed, verify/restore the prior artifact, then make a documented metadata-only state correction preserving attempts and Retry-After. Any unresolved provider/state permission problem is a publication interruption, never a healthy result.

Disable `SEO_PUBLICATION_ENABLED` to stop all publishing, or the schedule switch to permit manual-only work. Do not delete the state branch, shorten provider cooldown or extend snapshot expiry. New frontend revisions require exact-head CI, reviewed approval SHA, staging-first acceptance and rollback evidence. Canonical launch requires another reviewed configuration because the current publisher rejects public/indexable/account activation.

## Validation ownership

`node --test scripts/seo-publication.test.mjs` proves ordering, persisted reservations, compare-and-swap conflicts, quotas, failure backoff, ambiguous builds, rollback, stale source rejection and closed production controls with fictional provider responses. Existing CI remains required. Hosted acceptance must record actual native build IDs, commit, counts, source refresh and expiry for each environment. Manual acceptance does not close the first natural scheduled-publishing gate, nor the separate ingestion recovery, allotment incident or Render health investigations.

References: [Cloudflare build limits](https://developers.cloudflare.com/pages/platform/limits/), [Pages deployment API](https://developers.cloudflare.com/api/pages/deployments/methods/create/), [GitHub Actions billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions).

## Preserving an approved production membership release

Leave `SEO_PLUS_RELEASE_SHA` unset for the existing public catalogue. The optional Plus profile needs separate approvals in the protected publication environment and in the production Pages project. Both values must match the exact approved web revision. The workflow continues to require canonical publication approval. The Pages build must already have the matching public, account, recovery, reminder preference, ₹149 membership and canonical indexing configuration. Pilot settings and new IPO announcements remain off. A single pin cannot activate these features.

The workflow writes only the four capture lease values. It still checks staging first, enforces the rolling four-attempt limit and honours provider backoff and manual review. It does not touch scheduled recovery, the delivery schedule or production customer records. A new or reused production manifest must match the approved release profile, so an anonymous-only deployment cannot count as an accepted Plus deployment. A bad deployment follows the existing rollback and review process. Pausing publishing alone does not disable existing accounts or sales.

## One-time catalogue release on 30 December 2026

[Issue 117](https://github.com/anish689/OnlyIPO.Scheduler/issues/117) also covers the [single-use GitHub Actions window](../.github/workflows/web-window-20261230.yml) for 04:08 IST on 30 December (22:38 UTC on 29 December). It uses the existing public repository on standard Ubuntu runners. No new cron, application credential, account activation, recovery change or database access is involved.

The earlier 00:01 IST publication completed on both sites but one production phone check failed. The new dispatch covers web #241 only. The fourth staging attempt leaves the rolling window at 04:06:11.414 IST. Validate the recorded ledger again before dispatch. A missing staging test offer must stop this release before the first reservation. The guest browser checks type into the initial search box before opening other controls to exercise early input during startup.

The release maintainer dispatches once from main after CI, providing the full approved website revision. The separate main-only GitHub environment `web-window-20261230` has no secrets. Set its wait timer shortly before dispatch so it expires about five minutes before the requested time. Verify the waiting run in Actions. The [time check](../scripts/web-window.mjs) covers the final ten minutes and prevents early publication. If the publisher starts 20 minutes late or more, or the recorded ledger, effective approvals or capacity differ, stop for review. Only the first run attempt is eligible. A delayed or failed run is never a reason to reset the ledger.

The publishing job shares the regular controller's concurrency group, main-only environment, state reservation and rollback rules. The two budgets are checked before starting. Staging must pass before production. The membership release pin must remain empty. The [browser job](../scripts/web-smoke/verify.mjs) runs separately with read-only repository permission, no provider credentials and fresh guest contexts. It checks the canonical manifest, test-offer isolation, search, filters, allotments, sign-in and recovery boundaries on both sites. It never submits credentials, requests a recovery message or opens checkout. Check all three job conclusions and the hosted evidence before recording acceptance. A red browser result requires investigation and does not retry the build.

To stop before publication, cancel the waiting run. If a provider build has already started, use the failure and rollback procedure above. No further trigger exists after this window. The dated workflow and timer can be retired after review.

## Owner acceptance and Plus verification candidate, 29 December 2026

Normal publications retain the existing closed-account controls. For an independently approved owner check only, match the production Pages setting `PRODUCTION_OWNER_CHECK` and protected environment variable `SEO_OWNER_CHECK`. The format is `OwnerLogin:<approved web SHA>:<UTC expiry in seconds>`. Use a full lowercase 40-digit SHA and a deadline within one hour. No identity, credential or token belongs in either value. Coordinate a single existing account in the API, with the preview pilot on Pages and all broad release, delivery and payment switches off.

Use the manual main workflow, target both, with the matching fixed owner choice. The default is disabled. A scheduled job or re-run cannot initiate the check. A separately approved `OwnerRecovery` choice also requires the matching recovery flag. Keep the production public offer at 14900 paise. The workflow cannot set these approvals. It must validate staging first, honor the rolling limit, check the scoped manifest and deadline and avoid reusing an acceptance deployment. Allow enough capacity for a return to normal publication. Close the API pilot, remove both temporary settings, restore recovery to false and publish a normal closed build. Missing approval, an expired check or contradictory flags requires review.

For a future independently approved live Plus release, verify the actual English and Hindi markup on both production aliases. Require the subscription destination, prices, 365-day term, seven-day trial, voluntary enrollment and payment terms. Reject closed-enrollment and test notices. A mismatch during promotion follows the existing rollback path. A mismatch during reuse stops publication. These checks create no transactions.

## Private purchase candidate, 30 December 2026

The manual `OwnerPurchase` choice uses the same protected workflow and deadline checks as owner recovery. Require `OwnerPurchase:<approved web SHA>:<UTC expiry in seconds>` in both protected approvals, with recovery on and public release, public accounts, live membership flags and public preferences off. The same expiry and single owner are enforced independently by the [API](https://github.com/anish689/OnlyIPO/blob/main/docs/production-account-release-gate.md). Never put the recipient in workflow inputs. The customer alone makes any live payment.

Retain staging-first acceptance, the four-attempt rolling limit per environment and rollback capacity. If staging is paused, do not dispatch. A scoped manifest cannot be reused for a public release. The workflow does not set the owner approvals, alter mail schedules or prove inbox delivery. Restore the closed configuration and publish under normal controls after acceptance.
