# Fresh bilingual public-data publication

Maintained operations guide. Owner: Stronghandz / release maintainer. Reviewed 12 December 2026. Tracks [issue117](https://github.com/anish689/OnlyIPO.Scheduler/issues/117) and [frontend issue218](https://github.com/anish689/only-ipo-web/issues/218). Implementation and manual/natural hosted acceptance are separate; consult the [release index](https://github.com/anish689/OnlyIPO/blob/main/docs/current-status.md) for observed state.

## Scope and architecture

The public operations runner orchestrates the existing Cloudflare Git builds for `youripo-staging` and `youripo-production`. The private frontend repository stays within its existing Cloudflare Git integration. The controller has no database, account, email, broker or ingestion credentials. It never captures private data or stores snapshots in this repository. Native builds capture only anonymous public API data and render both English and Hindi before publication.

The workflow runs only from main, in the `seo-publication` environment restricted to main. Its standard Ubuntu runner is free for this public repository. No artifacts or caches are uploaded. The native build command is `npm run build:seo:publication`, destination `dist`. Ordinary Git auto-deploy is disabled on both projects, and preview branches remain disabled. Environments keep their distinct identities and feature flags; code promotion never activates accounts, email, brokers, indexing or the final domain.

## Required configuration

| Location | Setting | Purpose |
| --- | --- | --- |
| Repository variable | `SEO_PUBLICATION_ENABLED` | Explicit master switch, initially false |
| Repository variable | `SEO_PUBLICATION_SCHEDULE_ENABLED` | Separately enable natural schedule after manual acceptance |
| Repository variable | `SEO_APPROVED_COMMIT` | Full accepted frontend main SHA |
| Main-only `seo-publication` environment secret | `SEO_CLOUDFLARE_PAGES_TOKEN` | Account-restricted Pages Edit token; no DNS, billing or user-token permissions |
| Existing Pages projects | Build command and auto-build controls above | Native private-source build |
| Separate branch | `ops/seo-publication-state` | Durable cooldown and sanitized acceptance records |

The Pages token can manage Pages projects within the chosen account; Cloudflare does not offer a two-project scope here. The controller itself fixes the two destinations. Store only this token in GitHub's environment secret, never a global key, Wrangler OAuth token, password or private repository token. Rotation/revocation belongs to the owner; failed authentication stops builds. Keep expiry in the owner's credential inventory. `GITHUB_TOKEN` writes only the separate state path through this implementation, but GitHub's contents permission is repository-wide; main branch protection and exact reviewed workflow revisions remain necessary controls.

## State and bounded execution

Initialize `seo-publication-state.json` on the state branch from `initialState()` only for first setup. Missing/corrupt state fails closed. Every write includes the previous Git blob SHA, so a concurrent update stops before another deployment. Workflow concurrency does not cancel an in-flight run. A 24-hour reservation is committed before any native build; interruption cannot silently reset cooldown. Capture results may extend backoff beyond that reservation when Render supplies a longer Retry-After.

Each environment permits at most four attempts in a rolling day; routine cadence is two. The controller reuses an accepted same-SHA publication only when capture is under six hours old, source refresh under 36 hours old and more than one hour remains before expiry, with a matching hosted manifest. Otherwise it reserves, patches four publication lease variables, verifies unrelated project settings are identical, and submits one native build. No capture/build retry occurs. Provider status polling does not call the application API.

A build checks its actual Git SHA against approval, its lease and persisted cooldown before public capture. Source refresh must be current and snapshot completeness/unique records must pass. The public source timestamp is not replaced by the capture timestamp. Native build failure retains the previous deployment. Successful deployment must pass revision, manifest, bilingual initial-HTML, noindex, robots and real-404 checks. A failed hosted check rolls back to the previous canonical deployment; production is never attempted after staging failure. Ambiguous submission, unfinished deployment or unverified rollback sets `needsReview` and stops future builds even after cooldown. Inspect the provider before repairing that flag; never clear it merely to retry.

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
