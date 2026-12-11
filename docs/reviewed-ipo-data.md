# Reviewed IPO data and refresh precedence

Issue: [#109](https://github.com/anish689/OnlyIPO.Scheduler/issues/109). Review date: 10 December 2026 (India).

The 9 December comparison found seven groups: SME minimum applications, basis-of-allotment dates, a missing Govindah Nutrition offer, four exchange mappings, issue-size precision/revision errors, listing-day status lag and three failed financial sources. The audit covered 32 dated offers; 21 undated offers were not a complete market-coverage audit. This is not a claim that every published field is independently verified.

## Durable correction rules

`DataQuality/reviewed-ipo-data.json` is an embedded, versioned review ledger. Each of its 33 issuer entries binds an exact slug, normalized issuer name, review timestamp, public evidence URLs and the specific corrected fields. The original provider payload remains in `IpoSourceSnapshots`. A separate `ReviewedPublicSources` snapshot stores the ledger entry and checksum. Corrected aggregate records identify combined provenance; corrected timeline dates retain the review timestamp.

Every provider mapping and repository write reapplies these fields. A routine refresh can update subscription and other unreviewed fields, but cannot replace reviewed issue size, allotment or exchange facts. A changed offer window that conflicts with the reviewed allotment date fails visibly and requires a fresh review. Corrections do not silently expire: an official amendment requires an updated ledger version, evidence, regression tests and staged acceptance. Do not edit hosted rows alone or remove the ledger to make a refresh green.

The basis date prefers `allotment_start_date` over the provider's later `allotment_date` (settlement). Reviewed dates cover the audited offers. No unknown date is manufactured. Minimum application quantity is distinct from lot size. For SME offers opening on/after 1 July 2025, NSE circular IPO/68604 requires a minimum of two lots and above INR 200,000. Older or undated offers need explicit source quantity; inconsistent quantities fail or remain unknown. Mainboard quantities retain source semantics.

Summary or detail evidence of listing outranks a stale Closed payload. Stored Listed cannot regress to Upcoming/Open/Closed during later partitions. Withdrawn remains authoritative. India-calendar dates may determine Upcoming/Open/Closed, but a scheduled listing date alone never proves Listed.

Govindah Nutrition is a separately attributed public-source supplement until the provider supplies the same identity. It is inserted idempotently, retains a real official RHP URL, does not invent an Upstox identity and never overwrites an existing provider record. A different provider slug for the same issuer fails before inserting a duplicate; reconcile identities through a reviewed change. Its three corrected commercial fields are protected if the provider later takes ownership. It does not receive invented subscription, financial or listing evidence.

## Deployment and rollback

Production refresh now checks out the immutable `PRODUCTION_SCHEDULER_REVISION` repository variable. Until explicitly promoted, its default is accepted revision `de41d2e48e35ca50b8221363a058c6f52bd63030`. Staging follows the merged commit. This separates a staging merge from production data writes; schedules, concurrency, environment secrets and six-partition scope are unchanged.

1. Require exact-head CI, local database repeat-write tests and self-review. Verify a recent encrypted production backup before data-changing promotion.
2. Merge to main; record the merge SHA. Run staging catalogue partitions and `financials-audited-sources` (four fixed issuers, manual and serial; stops on the first failed issuer). The reviewed-document transport policy is described in [the parser guide](reviewed-rhp-parser.md).
3. Read staging public catalogue/allotment values and saved financial values. The strict source task finishes with a fixed read-only catalogue check, including all 33 detail timelines and provenance. Repeat the affected refresh to prove persistence; retain run IDs and comparison evidence.
4. Set `PRODUCTION_SCHEDULER_REVISION` to that exact staged SHA, then run the corresponding production partitions and financial acceptance. Verify public results and storage evidence independently. Never copy staging credentials or database contents to production.
5. Record partial failures and freshness gaps; manual success does not close natural-schedule, hosting or historical incident gates.

Rollback the worker pin to a previously accepted SHA only after reviewing its write behavior. The old worker lacks the correction overlay and can overwrite reviewed data, so pausing production refresh is safer than blindly reverting the worker. Restore data only via the established verified backup procedure and explicit incident recovery scope. There is no schema migration in this change. No DNS, billing, public access, notification activation or frontend changes are included.

## Provider handoff observed on 10 December

Govindah subsequently entered the provider feed with the exact same slug. The existing row is reused, the provider becomes its source for unreviewed fields, and the reviewed issue size, allotment date and exchange fields remain protected. The supplementary writer then skips that provider-owned row. Its new filing-page financial failure is handled by the exact-document adapter described in `reviewed-rhp-parser.md`.
