-- Issue #85: authorized metadata inspection only. No document/provider requests.
-- Use an existing least-privilege connection; keep output private (URLs may be signed).
-- This identifies stored detail metadata, not the exact body fetched by financials.
\set ON_ERROR_STOP on
BEGIN READ ONLY;
SET LOCAL statement_timeout = '15s';
SET LOCAL lock_timeout = '2s';
WITH targets(slug) AS (
    VALUES ('integris-medtech-limited-ipo'),
           ('tmc-transformers-india-limited-ipo'),
           ('travelstack-tech-limited-ipo')
)
SELECT t.slug,
       s."SourceRecordId" AS source_record_id,
       s."CapturedAtUtc" AS snapshot_captured_at,
       s."PayloadHash" AS snapshot_sha256,
       s."PayloadJson"::jsonb -> 'data' ->> 'id' AS detail_id,
       s."PayloadJson"::jsonb -> 'data' ->> 'name' AS issuer_name,
       s."PayloadJson"::jsonb -> 'data' ->> 'isin' AS isin,
       s."PayloadJson"::jsonb -> 'data' ->> 'rhp_url' AS stored_rhp_url,
       CASE
           WHEN i."Id" IS NULL THEN 'missing_ipo'
           WHEN s."SourceRecordId" IS NULL THEN 'missing_detail_snapshot'
           WHEN (s."PayloadJson"::jsonb -> 'data' ->> 'id') IS DISTINCT FROM s."SourceRecordId" THEN 'identity_mismatch'
           WHEN nullif(btrim(s."PayloadJson"::jsonb -> 'data' ->> 'rhp_url'), '') IS NULL THEN 'missing_rhp_url'
           ELSE 'review_required'
       END AS evidence_state
FROM targets t
LEFT JOIN ipos i ON i."Slug" = t.slug
LEFT JOIN LATERAL (
    SELECT "SourceRecordId", "CapturedAtUtc", "PayloadHash", "PayloadJson"
    FROM "IpoSourceSnapshots"
    WHERE "IpoId" = i."Id" AND "SourceName" = 'Upstox'
      AND "SourceEndpoint" = 'ipos/' || "SourceRecordId"
      AND "SourceRecordId" NOT LIKE 'market:%'
    ORDER BY "CapturedAtUtc" DESC, "Id" DESC
    LIMIT 1
) s ON true
ORDER BY t.slug;
ROLLBACK;
