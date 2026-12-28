# Reviewed RHP annual table adapters

Maintained manifest, reviewed 5 December 2026. Owner: scheduler maintainer. Related work: #85.

`ReviewedRhpFinancialParser` covers only the four document hashes below. It reads the original PdfPig word geometry in fixed, reviewed rectangles. It does not fetch documents, select provider mappings, write observations, or change the generic parser. The parent independently visually checked the annual financial tables and Travelstack basis pages; `Fixtures/ReviewedRhp/expected-financials.json` preserves that independent numeric oracle. This change alone does not establish deployed coverage or incident closure.

## Integration contract and ownership

```csharp
public static IReadOnlyList<FinancialObservation>? TryParse(
    PdfDocument pdf, string sha256, string sourceUrl,
    DateTimeOffset at, CancellationToken token);
```

Call inside the existing `PdfDocument` lifetime, before generic text extraction, using SHA-256 computed from exactly the bytes opened. Do not pass a configured expected hash as though it were verified. `sourceUrl` must be the exact reviewed PDF URL below, not the originating SEBI HTML filing page. Hash hex is case-insensitive; URL comparison is ordinal with no normalization or query allowance.

- `null`: unknown hash only. The caller may run its existing generic parser.
- Six observations: exactly FY2026/FY2025/FY2024 revenue from operations and total profit after tax. Source remains `RHP`, URL is the exact input, page number is the physical PDF page, timestamp is supplied by the caller, currency is INR and unit is crore.
- `InvalidDataException`: recognized hash but source, document identity, geometry, units, header, basis, numeric cell or observation validation failed. No partial result and no generic fallback. Messages contain fixed codes, not source text or URLs.
- Cancellation propagates as `OperationCanceledException`, including for unknown hashes.

`FinancialEnrichmentService` performs caller integration: it validates the exact expected issuer detail ID/slug and originating filing URL, fetches only the reviewed target and checks its body hash before invoking this parser. It passes the computed hash and exact direct PDF URL inside the PDF lifetime, before generic extraction. The parser cannot validate an entity identity absent from its API. Mapping and bounded manual workflow contracts are documented in [financial highlights](financial-highlights.md).

## Exact document manifest

| Issuer | SHA-256 | Exact source URL | Pages; P&L physical / printed | Basis |
| --- | --- | --- | --- | --- |
| Gujarat Victory Forgings Limited; CIN U27201GJ1990PLC014433 | `8983ff890880a8fd4cdbe73fda3fe497f60cbecaa189991d9a9a5005fefa3add` | https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796200663505.pdf | 449; 276 / 272 | Explicit restated consolidated statement |
| TMC Transformers (India) Limited; CIN U29299GJ2009PLC107122 | `42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1` | https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf | 519; 340 / 335 | Explicit restated consolidated statement |
| Integris Medtech Limited, formerly Integris Health Private Limited; CIN U85110DL2008PLC177230 | `b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d` | https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf | 685; 419 / 414 | Explicit restated consolidated statement; FY2025/FY2024 special-purpose combined provenance retained below |
| Travelstack Tech Limited; CIN U74140DL2014PLC267404 | `450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57` | https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf | 492; 296 / 290 | Reviewed standalone for this exact hash only, requiring both basis pages below |

The cover's RHP heading, issuer and dated heading are checked, as are the issuer and CIN on the P&L page. Cover dates are 27 November 2026 (TMC/Travelstack) 28 November 2026 (Integris), and 1 December 2026 (Gujarat Victory). Every table explicitly states INR millions. Divide by ten exactly with decimal arithmetic; do not round away thousandths of a crore.

### Basis evidence that must remain attached to the document hash

Integris physical page 419 identifies a restated consolidated P&L. Its footer states that FY2026 derives from audited consolidated financial statements and FY2025/FY2024 from audited special-purpose combined financial statements. The relevant combined-statement and year anchors are required by the profile. We preserve the source's overall consolidated statement label and this exact historical provenance; we do not claim those earlier years were ordinary audited consolidated accounts.

Travelstack physical page **266 / printed 260** states that the company has no subsidiary and no joint venture or associates as of the RHP. Physical page **292 / printed 286**, the independent auditor examination report, identifies Travelstack as the Company/Issuer and its restated P&L covering years ended March 31, 2026, 2025 and 2024. The parent visually reviewed both pages for the exact SHA-256 `450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57`. Both sets of bounded anchors are required. The standalone basis is this document-specific review decision, never an inference from the absence of the word consolidated. Local review images are `output/release-workstreams-2026-12-02/travelstack-basis-{266,292}.png` in the parent workspace; no full PDF or page reproduction is committed.

## Selected financial facts

All values below are the visually reviewed **INR million** cells in FY2026 / FY2025 / FY2024 order. Production code reads the cells; it does not hardcode these values.

| Issuer | Revenue from operations | Total profit after tax |
| --- | --- | --- |
| Gujarat Victory | 8169.85 / 6076.50 / 5111.51 | 499.23 / 203.75 / 93.05 |
| TMC | 4172.35 / 2716.85 / 2475.25 | 957.12 / 466.45 / 150.99 |
| Integris | 25786.00 / 19024.66 / 15533.82 | 2916.48 / 706.84 / -48.84 |
| Travelstack | 9681.22 / 7163.48 / 5477.69 | 431.58 / -62.71 / -1140.74 |

Gujarat Victory, TMC and Travelstack each have a note column and one interim column before the three annual columns. Integris has a note column and two interim columns. Separate exact header rectangles validate all of these; only annual numeric rectangles yield observations. The fixed total-profit labels reject substitution of owners-only, pretax or comprehensive-income rows. Gujarat Victory owners-only profit (498.31 / 225.93 / 101.15) and comprehensive income (496.27 / 205.06 / 93.32) are not total PAT. Integris owners-only values (2829.87 / 506.95 / -118.36) are not total PAT. Travelstack FY2026 PAT includes a tax credit: 431.58, not pretax 56.14 or comprehensive income 433.13.

## Geometry and failure boundaries

Coordinates are PdfPig 0.1.16 page points, bottom-origin. Profiles validate page dimensions to 0.05 points. Prose membership uses word left/bottom origins because Integris's font bounding boxes overlap; complete numeric horizontal boxes must fit their selected columns. Header words are ordered by the same three-point baseline grouping used in existing extraction, then by left coordinate. Exact bounded anchor text is required, with whitespace normalized only within words.

Numbers require one baseline, adjacent fragments (gap at most 1.5 points; overlap at most 0.25 points), valid decimal/comma grouping and exactly two decimal places. Parentheses and minus signs preserve losses. Missing/dash/footnoted/percent/misaligned cells fail; no zero substitution occurs. Revenue must be nonnegative. All six rows pass existing `FinancialValidation` before being returned. A changed known layout fails the entire document, including if only one annual PAT cell is missing.

Fixtures retain only selected factual headings/identity/basis anchors and table cells, including bounded rival profit rows for negative tests, with the original word coordinates. They contain no full PDF, full cover or full auditor paragraph. The independent expected-values fixture is distinct from geometry extraction. Tests mutate identity, source, period, unit, basis and numeric geometry to verify rejection, and verify all 18 annual observations including negative PAT and source provenance.

## Release verification and closure

Before merging: focused geometry/rejection tests, Release build, and a local no-network smoke run opening each exact cached PDF through the public API and comparing all six observations to the independent oracle. The full existing suite runs in CI on the exact final commit (and again with caller integration); it need not be duplicated locally. Full-PDF smoke inputs remain local; CI runs bounded geometry fixtures and existing tests without downloading those PDFs.

Local acceptance on 2 December 2026: 42 focused tests passed; the public API opened each of the three original cached PDFs and all 18 observations matched the independent oracle, including source/basis/page and loss signs. All three wrong-URL calls failed. Offline cached-package restore used the pinned .NET 10.0.404 SDK; no PDF was fetched and no database was accessed. The parent workspace retains the harness and results under `output/release-workstreams-2026-12-02/pdf-parser-check/reviewed-smoke*`.

Combined caller validation on 2 December used the exact cached PDFs through the mapped service, not a direct parser-only call: all 18 observations matched the independent oracle, and each issuer returned `Populated` with six rows. This used mocked HTTP responses and no network or database; it does not establish persistence or hosted acceptance.

Before claiming runtime coverage: parent reviews the combined integration and entity binding and approves any hosted diagnostic or deployment. Observe the actual deployed revision, accepted source/hash/issuer mapping and six validated rows per issuer, with no duplicates, owner/interim mixing or loss-sign changes. Current download/source metadata success alone cannot establish table coverage. This combined parser/mapping change neither deploys nor closes a provider/release incident; deployment evidence and database acceptance remain parent-owned.

## Gujarat Victory correction - 5 December 2026

Related issue #96, discovered during staging recovery 47401602178. The exact source filing is `https://www.sebi.gov.in/filings/public-issues/dec-2026/gujarat-victory-forgings-limited-rhp_80600.html`; its 9,191-byte body hash `a9eaa72ea425abe939e054b39cb6493284cee9c36a8a6ce1322d3160723e2185` matches the recorded `MissingPdfHeader` failure. The filing embeds the exact SEBI PDF above. The provider slug is singular `gujarat-victory-forging-limited-ipo`; the document's issuer name is plural Forgings. The compiled mapping binds that exact issuer slug, source URL, target URL and content hash.

The first local download was incomplete (6,887,480 of the PDF's declared 9,460,973 bytes), was rejected by both readers, and was not used as the reviewed hash. One subsequent bounded download completed at 9,460,973 bytes. The maintainer visually reviewed its cover and physical page 276: issuer/CIN, dated RHP heading, explicit consolidated basis, INR millions, three annual columns and total profit row. Numeric expectations were recorded independently of geometry extraction. No full PDF, signatures or personal footer fields are committed; the fixture retains bounded identity/table facts only.

The adapter uses the existing exact-document validation and decimal unit conversion, including split numeric fragments. Unknown filing HTML, changed hashes, wrong issuer/source, redirects and malformed numeric cells still fail. No database schema, general host allowlist, schedule, retry budget or publication flag changes. Existing staging `task=financials` can validate the correction without rerunning successful catalogue/tracking partitions; production follows staging acceptance. Manual validation does not prove automatic schedule reliability. Hosted outcomes must be recorded in the shared release checkpoint before closing #96.

Local validation on 5 December: 114 focused tests passed, with one PostgreSQL-dependent test explicitly skipped locally and left to required CI. All 41 workflow/monitoring/backup-policy tests passed. The mapped service consumed the complete cached PDF through an in-memory HTTP handler: all six values and provenance matched the separate visual oracle, and a wrong issuer was rejected before any request. No database or live provider request was made by that smoke check. Its local restore could not retrieve NuGet vulnerability data; required CI must complete the online audit before merge.

## Travelstack official-host recovery - 5 December 2026

Issue #99 records Nuvama HTTP502 at 4 December 19:41:59 UTC and again 19:45:40 UTC in production runs 47404984767 and 47409915769. Existing values were retained and both financial jobs failed visibly. The exact original SEBI filing embeds `https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf`. A single bounded read on 5 December IST now completed at **15,512,423 bytes**, with terminal EOF and **492 pages**. Its bytes and SHA-256 are identical to the independently reviewed Nuvama document already used by this adapter. The earlier incomplete SEBI transfer on 2 December remains failed evidence; it was never used as a trusted document.

Only the compiled target URL, emitted source provenance and matching fixture change; issuer, source filing, checksum, financial values, geometry, page/basis checks and budgets remain unchanged. The old Nuvama URL is no longer an accepted URL for this exact parser profile, and remains outside the general host allowlist. No automatic fallback host or 502 retry is added. Stage using the existing bounded `financials-three-sources` task, which forces strict source/coverage validation for the reviewed trio even when ordinary freshness checks would skip them; then validate production. This is source recovery, not proof that Nuvama's outage or GitHub's missed schedule events are resolved.

Local validation passed 114 focused tests, with one PostgreSQL-only case deferred to required CI. The complete cached SEBI PDF passed the mapped enrichment service and matched all six independently reviewed values, including both negative profit years and exact source/basis/page metadata. Wrong-issuer input was rejected before any request. The smoke check used an in-memory HTTP handler and no database; hosted downloads and committed saves remain separate acceptance.

## Three audited filing-page failures — 10 December 2026

Issue #109 adds exact adapters for Atomberg Technologies, Social Worth Technologies and Oravel Stays (OYO). Public Upstox issue metadata supplies SEBI filing HTML rather than PDF bytes. Each exact issuer/filing URL is now bound to the official embedded PDF, its complete SHA-256, physical page count and reviewed annual table. General host permissions and retry budgets are unchanged.

| Issuer | Physical PDF page / total | FY2026 / FY2025 / FY2024 revenue, INR crore | FY2026 / FY2025 / FY2024 PAT, INR crore |
| --- | --- | --- | --- |
| Atomberg | 363 / 581 | 1293.767 / 959.512 / 796.976 | -148.881 / -117.405 / -199.080 |
| Social Worth | 318 / 540 | 1584.548 / 1208.940 / 771.863 | 257.465 / 113.732 / 101.248 |
| Oravel | 652 / 1224 | 9357.984 / 6252.831 / 5388.789 | 994.184 / 244.822 / 229.579 |

All three are explicitly consolidated, yearly, INR millions converted to crore by division by 10. Six-month/quarter columns are excluded. Total restated profit is used, not comprehensive income or owner-only profit. The geometry fixture contains only bounded factual anchors, headings and selected rows. Oravel's cover has two off-page glyphs; its adapter validates issuer identity and basis on the financial statement, plus the full-document hash and page count, without weakening the page-geometry validator.

The separate oracle was checked against the official table images. A local full-PDF smoke opened all three cached documents through the public parser and matched all 18 observations. Strict `financials-audited-sources` acceptance forces these three source/coverage checks and stops on the first failure. Hosted downloads, persisted values, ordinary future refresh and natural schedule reliability remain separate checks and must be recorded in release evidence. Existing financial data is retained on a failed or unknown document; no failure is relabelled as empty success.

## Govindah and reviewed-source precedence — 11 December 2026

The repeated staging catalogue refresh passed on 10 December. Its later full refresh populated all three repaired sources (Atomberg, Oravel and Social Worth), but the newly arrived provider record for Govindah failed with `MissingPdfHeader`: its RHP link is the SEBI filing page, not PDF bytes. The earlier two Atomberg transfers interrupted at 7,129,695 and 8,411,375 bytes remain recorded failures; later successful retrieval does not establish continuous source availability. Sanitized exception-category diagnostics were added in PR111 without changing retry eligibility.

Govindah's exact provider filing `https://www.sebi.gov.in/filings/public-issues/dec-2026/govindah-nutrition-limited_106135.html` embeds the official 432-page PDF `https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796715017672_1434.pdf`. SHA-256: `bb3ba8ffb64fd0e9232b48a6cca76267510e496482cf07714f8ba675e3f2caa5`. Physical page 259 is the restated P&L; page 225 explicitly states there is no subsidiary. The table is standalone and uses **INR lakhs**, converted to crore by division by **100**, unlike the other profiles' millions divided by 10. The unit, annual dates, issuer and profit label are exact anchors; the June interim column is excluded.

| Year ended | Revenue from operations, crore | Profit after tax, crore |
| --- | --- | --- |
| 31 March 2026 | 224.6187 | 12.2231 |
| 31 March 2025 | 176.6144 | 8.0064 |
| 31 March 2024 | 139.1483 | 3.2693 |

Reviewed issuers now require their exact reviewed filing identity before any financial request. Their reviewed PDF takes precedence even if an ISIN and provider table become available later. A changed filing requires a new source review; it cannot silently replace reviewed annual facts. Unreviewed issuers retain their existing provider/fallback flow. Checksum failure, interrupted transfer and unknown documents retain the stored financial snapshot.

The existing manual `financials-audited-sources` task now checks four fixed issuers serially, stopping on the first failure, with a 15-minute job ceiling to cover four existing three-minute document budgets plus setup. There are no new scheduled jobs or broader retry rules. Each strict acceptance saves and reads back all six rows, comparing values, periods, units, basis and source/page metadata. Local validation: 341 .NET tests (including isolated PostgreSQL), 63 workflow checks, and full-PDF comparisons of all 24 values passed. Hosted acceptance is a separate gate.

## Bounded interrupted-document continuation — 11 December 2026

Strict staging run `48715481004` saved and read back all six rows for each of Atomberg, Social Worth and Oravel. Govindah's successful HTTP response stopped after 1,227,271 of 11,661,881 bytes with an unclassified body-read `IOException`; no partial document was parsed or stored. The official server advertises byte ranges and a last-modified validator.

Checksum-reviewed PDFs can now resume once after a body-read interruption when the original HTTP 200 response declares its length, `application/pdf`, byte-range support, no content encoding, and a strong ETag or Last-Modified validator. Partial bytes must contain the PDF signature. The continuation uses the same exact URL with `Range` and `If-Range`; it must return HTTP 206 with the exact remaining range, total/remaining lengths, type and unchanged validator. An ignored range, changed document, denial, malformed response or second interruption fails. The completed document still requires its full reviewed SHA-256 and all issuer/table validations before saving.

This does not classify arbitrary I/O errors as generally retryable. Only a plain body-read IOException with those additional document/response conditions can use continuation. Cancellation, timeout, TLS/protocol failures, unknown wrapped exceptions and unreviewed documents do not gain retry eligibility. The existing maximum of two document attempts, original three-minute deadline and cumulative 30 MiB transfer budget remain. No alternative host, redirect, cache-busting or scheduled traffic is added. Existing typed transport retries remain available where continuation is not possible.

Protocol references: [Content-Range](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/Content-Range) and [If-Range](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/If-Range). Hosted completion remains a separate acceptance gate; source availability is not guaranteed.

## Govindah issuer-host recovery — 11 December 2026

Strict staging run `48717342495` again saved and independently read back the first 18 values. Govindah's initial SEBI response interrupted at 2,209,575 bytes. Its valid conditional range response also interrupted, after a combined 8,933,952 of 11,661,881 bytes; the two-attempt limit stopped further requests and stored values were retained. The continuation implementation is therefore tested, but it cannot guarantee a complete transfer from an unreliable host.

The issuer's official [IPO page](https://www.govindahnutrition.com/ipo) publishes `https://www.govindahnutrition.com/_files/ugd/6f66a5_7e05ef6e53a04864824de81e3ab6a755.pdf`. Its displayed download labels are reversed: the link labelled Abridge Red Herring Prospectus serves the complete RHP. Verification used the document itself: HTTP 200 without redirect, 11,661,881 bytes, 432 pages, and SHA-256 **bb3ba8ffb64fd0e9232b48a6cca76267510e496482cf07714f8ba675e3f2caa5**, byte-identical to the previously reviewed SEBI PDF. The other link serves an eight-page abridgment and is not used.

Only this exact compiled target and its source provenance change. The provider filing identity, full checksum, annual values, geometry, basis, page count and transfer budgets remain unchanged. The issuer domain is not added to the general host allowlist, and there is no automatic fallback-host chain. The old SEBI target is rejected by this parser profile. The complete issuer-hosted PDF must pass local comparison and staging saved-row acceptance before production promotion.

## Social Worth manager-host recovery and catalogue readback — 11 December 2026

Run `48718719772` verified Atomberg, then Social Worth interrupted twice (4,034,192 bytes initially; 5,020,768 combined after its valid continuation). Govindah was not attempted in that run. The lead manager JM Financial publishes the same complete Social Worth prospectus at `https://www.jmfl.com/Common/getFile/6234`: HTTP 200, 9,775,927 bytes and SHA-256 `5948bb3a8bcc99a980f40fb7165b1d4cedc40886659e5e31c76679a49b5046fb`, identical to the reviewed SEBI file. Only the exact target/provenance change; the general allowlist, checksum, table, values and budgets remain. No third attempt is introduced.

The bounded manual financial acceptance task now ends with `--verify-reviewed-data`. This standalone mode uses the existing environment-pinned ingestion role and verified TLS, sets read-only both at connection startup and inside a repeatable-read transaction, queries only the fixed 33-issuer review ledger, and compares saved issue sizes, basis dates, detail timeline dates, exchange overrides, confirmed listing guards and provenance. It fails on missing, changed or duplicate rows, with no partial success report. SQL has a five-second statement limit and the mode a 30-second deadline. It accepts no SQL, issuer or environment override argument and can run only through manual main-branch acceptance. No provider calls, account data, schema/permission changes or new workflow/schedule are introduced. This verifies older timeline dates whose detail API correctly requires sign-in; the anonymous 401 is not treated as a broken page or bypassed.

### Verified document reuse — 11 December 2026

The successful six-partition production run 48720856696 populated the four reviewed sources. A subsequent acceptance run 48724000784 hit another Atomberg SEBI body interruption (3,157,703 bytes initially; 9,277,088 combined after its one valid continuation). Saved observations were retained. Repeated downloads of the same immutable, checksum-pinned document are not a reliable acceptance dependency.

`Financials:ReviewedPdfCacheDirectory` is optional and unset by default. The existing staging/production refresh workflows set a dedicated runner-temporary directory. The original group includes Atomberg, Social Worth, Oravel, Govindah and APPL Containers. Five explicit SHA-256 PDF paths are restored from the same main-branch GitHub cache key, derived from the reviewed-source manifest. There are no broad restore prefixes, executable cache paths, customer records, request logs or credentials. The pinned cache action reads only these public documents.

Every hit rechecks the complete SHA-256, PDF signature, 30 MiB per-file ceiling, exact issuer/source identity, parser profile and six annual observations. It never substitutes a cached document for a changed/unreviewed source. Corrupt, oversized or linked files fail visibly without a network retry. Missing/evicted cache entries use the existing bounded source download; only complete, validated PDF content is written atomically. Download attempts, transfer budgets and deadlines are unchanged. The cache is not evidence that the upstream site is currently reachable.

For the original group, only a successful manual `financials-audited-sources` run, including committed financial readback and the 33-record catalogue check, saves an immutable cache. Ordinary scheduled runs restore it but do not save partial collections. A new manifest produces a new key and requires acceptance again. Do not delete a cache to conceal an acceptance failure; investigate a mismatch and invalidate only the named reviewed cache through the normal incident process when needed.

The 28 December [production run](https://github.com/anish689/OnlyIPO.Scheduler/actions/runs/52349764189) stopped after the TMC Transformers filing and its single range continuation both ended early. Existing financials were retained. A separate immutable TMC cache uses the identical checksum and coverage checks. Only the fixed manual `financials-three-sources` workflow on main can save that one public PDF after all three issuers pass. Validate staging first, then production. Ordinary financial runs can restore this cache. The original five-file key, approved manifest, attempt ceiling, schedules and recovery guards are unchanged. A successful targeted acceptance does not resolve a failed scheduled refresh.

Storage is at most 180 MiB per accepted manifest (six files capped at 30 MiB). Existing repository cache usage was zero before rollout. GitHub's included allowance is 10 GB per repository; unused entries expire after seven days and the default cap evicts older entries. No storage-cap increase, paid setting, new workflow or schedule is introduced. Review usage with each manifest change; do not opt into paid cache storage. References: [GitHub cache security and limits](https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching), [cache administration](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/manage-caches).


## APPL Containers filing recovery — 13 December 2026

Issue [119](https://github.com/anish689/OnlyIPO.Scheduler/issues/119). Scheduled staging run `49018160232` and production run `49037723756` failed in financials only: APPL returned a 9,012-byte HTML body with SHA-256 `4ce2e27d4f45914c49003dc212a3c92929bb0e66f4c8e106740864ed6a411bc8`. The public [SEBI filing](https://www.sebi.gov.in/filings/public-issues/dec-2026/appl-containers-limited-rhp_106220.html) reproduces that fingerprint and embeds the RHP, rather than being PDF bytes itself. Its PDF transfers were incomplete during local review; partial files were rejected and not hashed as accepted sources.

The issuer's [published RHP](https://www.applcontainers.com/documents/investors-downloads/offer-documents/APPL_RHP_09.12.26_with_RFS.pdf), linked from its investor downloads page, is the reviewed target: 10,354,993 bytes, 598 pages, SHA-256 `5067b2f21451612b0aefb91e140ec3ab493dbb2c1ce2517f5d0bc3ced302c162`. This is an independently verified official issuer copy; byte identity with the incomplete SEBI download is not claimed. The cover identifies APPL, CIN U28129GJ2021PLC126531, RHP dated 9 December 2026. Physical PDF page 368 / printed page 364 contains the restated consolidated profit-and-loss table. Cover identity, table identity, basis, units, annual headings and exact row labels are required before extracting numbers.

| Year ended 31 March | Revenue from operations (INR crore) | Profit after tax (INR crore) |
| --- | --- | --- |
| 2026 | 117.5638 | 15.7392 |
| 2025 | 325.8196 | 51.9153 |
| 2024 | 243.9414 | 26.1948 |

The reviewed table uses lakhs, divided by 100 explicitly. June 2026 interim amounts, total income, pretax profit, comprehensive income and attributable-profit rows are not substitutes. Values were independently transcribed from a rendered full PDF page before running the parser. Geometry fixtures retain nearby competing rows; regression cases reject changed identity/units/year headers, missing cells, wrong URLs/checksums and other issuer identities.

The mapping is exact to the provider issuer and original SEBI filing URL. It does not globally allow the issuer host, follow arbitrary HTML links, add provider-denial retries or alter last-good retention. The bounded manual audited-source task now checks five issuers and saves five checksum-verified public PDFs only after database readback. The cache manifest changes once; the previous cache is not used under the new key. Normal refreshes can then reuse the exact accepted files.

Hosted acceptance is pending. Manual acceptance must precede updating the immutable production worker revision. A later natural six-partition run and watchdog result are separate evidence; this source fix does not prove missed-schedule fallback execution or resolve the historical Render/allotment incidents.
