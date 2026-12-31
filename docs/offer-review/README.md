# Local offer reconciliation review

This candidate requires joint scheduler and API review. It does not enable dispatch or authorize a schema change.

## Contract

* A provider fetch is an observation. An absent listing date is never withdrawal. A dated observation can fill an empty listing even if an identity-only observation arrived later. A different date cannot overwrite an established one. The listing clock is independent of later undated fetches. Old observations do not replace newer row data.
* A verified reviewer supplies an offer-specific reference and effective issue time to ipo_listing_review. An eligible later correction supplies an India calendar date. A later explicit withdrawal supplies a null date and withdrawn=true. The time cutoff is the current observation. A tombstone blocks raw resurrection. Only a trusted independent reviewer should have insert permission on that table. Provider data does not issue corrections. No document was retrieved or independently authenticated here.
* ISIN format, checksum and summary/detail consistency are validated. They do not establish issuer authenticity. Automatic aliasing also requires normalized issuer equality and the same complete subscription window. Non-overlapping windows remain distinct offers. Neither venue quote nor trading lot identifies the offer. Unproven collisions throw InvalidDataException before publication, using the existing incomplete-run path. There is no automatic queue or replay.
* The catalogue writer serializes lookup, adoption, row write, alias and clock persistence and timeline replacement in one transaction. A failed timeline write rolls all of those back. The separate snapshot, document and enrichment stages are not part of this transaction. The lock and catalogue scan are conservative and must be measured at production scale. Confirm role permissions, connection timeout and lock budget before any rollout.

## Review-only migration

1. Use only a disposable synthetic database for this review. No migration is registered for automatic startup. Review-only SQL is in this folder. Run up.sql within a transaction before either dependent reader or writer. No existing row is rewritten. First matched updates adopt the original ID.
2. For existing duplicates independently confirm the ISIN, issuer, same offering, window and canonical decision from source material. Never infer a winner from slug order or name. Use link-reviewed.sql with four bound parameters inside a transaction only after approval. Expect exactly one returned ID. A conflict or zero rows means stop. Cases with missing evidence, divergent dates or multiple claimed IDs need separate review. Never bulk merge or delete parents.
3. Preserve original watchlists, overrides, consents, receipts and immutable payload history. The API resolves reviewed aliases for planning and intersects restrictions. Existing historical duplicate rows remain visible to unrelated catalogue readers until a separately reviewed cleanup. No historical data repair or backfill is implied.
4. Revert dependent code and stop writers first. Archive and verify the three review tables before down.sql in a transaction. This removes the additive schema only. Business history stays intact. Restoring former date values requires an independently reviewed snapshot and explicit decision.
5. No production grants, configuration, jobs or triggers are included. Review restricted writer permissions and grant the API only the required read access in a separate authorized change.

## Sentinel

Run OfferReviewTests and ReviewedIpoDataTests against private synthetic PostgreSQL. Replay Supreet and Sagar in both orders with zero and 12-hour offsets and Krishna without dates. Check reviewed and ambiguous aliases separately. Without a subscription window or reviewed reference, the original undated alias must be held, never guessed. Verify mixed concurrent writes, disjoint windows, older correction, withdrawal, failure rollback, link conflicts and down migration. Recheck the API dry run with an accepted prior listing, eligible and unsubscribed recipients. No external or transactional action is needed.
