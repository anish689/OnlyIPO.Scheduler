# Staging subscription close

Related to #125. This rollout is restricted to staging. No schema, new account, new secret or production workflow is required. The standard public repository runner uses the staging environment and verifies the existing staging scheduler identity, CA and main branch. Manual dispatch and the existing staging scheduling switch govern the workflow.

## Data policy

- [ipos.markets](https://ipos.markets/api-docs) is the preferred source. Require an unambiguous company and board match, the current Indian observation day, exact total reconciled to reported bids and offer, and all applicable investor multiples. Do not infer demand from quotas, bids alone or lower bounds.
- [The IPO List (theipolist.in)](https://theipolist.in/ipo-data) is a fallback. Require the issuer, offer dates, board, lot when available and a matching dated row. The UI must link to the issuer page with this credit. Use the feed's subscription time, never file generation or download time. Missing timestamps and partial rows fail validation. Do not scrape exchange websites.
- The fixed-price [Meta Tech Ventures offer](https://www.transiqueadvisors.com/ipo-benchmarking/meta-tech-ventures-ipo/) has no separate QIB portion. The exception applies only to its exact SME issue window. Other missing categories are gaps. Zero is valid.
- Each issuer snapshot is written in a single insert with its source and observation time to IpoSubscriptionSnapshots. Upstox continues to own its existing fields. Read the newest intact dated book as a unit and retain older data with its own timestamp. Never mix two books.

## Operations

The weekday 18:11 IST run and the 21:23 recovery check are best effort. GitHub can delay either. Manual dispatch is also available after 17:00 and before 09:00 the next morning. The job scans offer dates including issues moved to Closed, reads back each book and fails on a missing or delayed observation. A passing check verifies a post-17:00 IST observation, not exchange finality. Check eligible counts against the offer calendar separately. Runs stop at 50 issues, 110 feed calls and a six minute worker deadline. Inspect failed steps and status codes before another dispatch. Respect feed cooldowns.

Staging open, upcoming and closed refreshes isolate malformed records, report the step and safe public slug, continue later issuers and fail the partition if incomplete. If issue type is missing, only an existing exact slug and matching company may supply a previous known board. Cancellation, rate limiting, authentication and database failures propagate. No partial success is reported as recovery.

Rollback by disabling the staging subscription workflow, reverting the staging isolation flag and restoring the preceding web build. The older app ignores the additional history. Retain evidence and never reset the main refresh watchdog to hide a failure.
