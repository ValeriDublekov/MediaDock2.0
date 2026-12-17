# Awards Importer: Oscars and Golden Globes

Status: proposed implementation. No migration, capture, production write or change to recommendation defaults is authorized by this plan. The [current Golden Globes procedure](../GOLDEN_GLOBES_IMPORT.md) remains in effect until cutover.

## Goal and decisions

Import a new ceremony, complete a partially imported historical ceremony, and update results after winners are announced. Capture **all categories** by default, independently of recommendation preferences. Start with Oscars and Golden Globes only. Use a versioned exchange format and source adapters so another award can be added later without a new capture workflow. Keep the existing source catalogs and [IMDb metadata ownership](../DATA_SCHEMA.md); no universal catalog rewrite, new scoring formula or production browser service.

- Archive every category and its original label, even honorary, person-only, song, ensemble, TV and other non-film awards. Preserve nominees, credits and work details, not just distinct films. A navigation entry without a rendered section is evidence of a possible gap, not a nomination or a confirmed empty category.
- Show all imported categories in award history. Only project supported film/series associations into the title catalogs. Never turn a person into a film, infer a winner from ordering or invent a title ID. A missing link must remain visible for review.
- Proposed default: preserve existing recommendation participation and weights. New categories start catalog-only until enabled per source/category. Newly added facts in already enabled categories can affect results. Record changes to eligibility separately from changes to points.

## Impact map

| Owner | Change and consumers |
| --- | --- |
| Shared TypeScript parser | A Chrome extension and local Playwright CLI produce the same JSON. Neither writes to PostgreSQL. |
| Server reconciliation service | Own validation, preview, approval, transaction and audit. Reuse matching and persistence rules in [OscarDatasetImporter](../../../server/src/MediaDock.Infrastructure/OscarAwards/OscarDatasetImporter.cs) and [GoldenGlobeDatasetImporter](../../../server/src/MediaDock.Infrastructure/GoldenGlobes/GoldenGlobeDatasetImporter.cs). Route legacy writes through compatible identity checks. |
| Persistence and enrichment | Map legacy rows, category aliases and pinned links; review [Oscar CSV filters](../../../server/src/MediaDock.Infrastructure/OscarAwards/OscarCsvDatasetReader.cs), compact dataset helpers, raw SQL and the old SQL template before migration. Retire routine SQL generation at cutover. Existing enrichment jobs retain ownership of provider lookups. |
| Catalogs, recognition and settings | Extend [award views](../API_CATALOGS_AND_AWARDS.md) for complete history. Apply participation consistently in [recommendations](../../../server/src/MediaDock.Api/Recommendations/MovieRecommendationsApiService.cs), including watched eligibility, taste and scoring. Keep [existing scoring rules](../MOVIE_RECOMMENDATION_ENGINE.md) for enabled categories. |

## Phase 1: Capture and parser

1. Verify permitted use and inspect Golden Globes 2026 (results), 2027 (nominations) and an Oscar ceremony with known results. Save small sanitized test fixtures, not full pages or browser credentials. Keep temporary captures under `.test-tmp/`.
2. Define JSON v1 with source, event ID, ceremony edition/year, URL, timestamp, parser version, capture completeness, raw category labels/IDs, nominations, title and person IDs where present, media type, work/credit details, outcome and diagnostics. Keep Oscar ceremony number, ceremony year and film year separate. Distinguish pending, won, not won and unknown; missing markup is not a loss.
3. Parse rendered sections after stable scrolling. Compare navigation and rendered sections both ways. Count raw cards, distinct nominations, titles and winners separately. Collapse poster/text links within a card, not two nominees for the same work. Flag ambiguous markup, multiple legitimate winners, incomplete sections and invalid IDs. Never silently report partial data as complete.
4. Build a local Chrome extension first: explicit active-tab scan, review, JSON export and redacted diagnostic export for DevTools/AI-assisted parser maintenance. No AI dependency at runtime. Add a local Playwright CLI using the same parser and schema, headless or visible, with clear failure on access denial. No browser credentials in exports or access-control workarounds.

Exit: fixture tests compare expected categories, nominees, outcomes and diagnostics across both adapters, including duplicate links, shared films, changed markup and incomplete captures. Verify actual headless support separately from an interactive browser. Use file upload as the baseline transport.

## Phase 2: Identity, storage and recommendation policy

1. Before schema edits, inventory actual legacy categories, aliases, collisions, orphan records, manual links and weights on an approved read-only snapshot. Specify ownership for each field. Keep existing source rows authoritative for supported facts; add related storage for missing nominee identities, non-title facts, provenance and import history. Keep raw snapshots distinct from current facts. Do not count archive and catalog projections twice.
2. Resolve source + ceremony edition + stable category + nomination identity. Prefer a durable source nomination ID if available; otherwise use reviewed source-specific work, nominee and detail keys. Store aliases for renamed categories. Do not use display spelling, `award_other`, winner state or title ID alone as nomination identity. Ambiguous legacy matches require review, not a second insert.
3. Replace winner-dependent Golden Globes v1 matching across all writers. Reconcile historical pairs differing only by winner with evidence; block unresolved collisions. Preserve distinct actor/song nominations for one film. Bridge Oscar legacy keys based on ceremony, film stable key, nominee and detail even when IMDb supplies fewer fields. Preserve richer CSV facts. Do not reuse category/year filters from historical CSV preparation for full imports.
4. Store source-qualified category participation independently of point overrides. Preserve existing effective behavior, including legacy fallback mappings, before enabling backfill. Assign separate stable keys to new categories. Disabled categories must not qualify a candidate, affect category averages or add points, even via source defaults. Preserve existing title/category/ceremony scoring deduplication. Keep all facts visible in catalog details.
5. Follow [data contracts](../DATA_CONTRACTS.md) and [operations](../OPERATIONS.md). Scaffold EF migrations, preflight ambiguous mappings and duplicate keys, rehearse on isolated PostgreSQL, compare counts, links, overrides and recommendation baselines. No destructive merge or drop until reconciliation, backup and rollback have been verified.

Exit: migration preserves legacy data and recommendation results before backfill. Tests prove that a catalog-only category is visible but does not qualify a title even with nonzero default points; enabling it affects only the intended source/category. Existing CSV reimports cannot recreate duplicates.

## Phase 3: Preview and transactional update

1. Add admin operations for JSON preview, apply and import history following [API conventions](../API_CONTRACTS.md). Validate source/edition, schema, size, IDs and completeness server-side. Resolve current categories and links from the database. Never fetch arbitrary submitted URLs. Preview must not change catalog data.
2. Default to merge for new and existing ceremonies. Show per-category and total counts for new categories, additions, updates with old/new values, unchanged facts, conflicts and database-only rows. Include all categories by default; require explicit confirmation for new mappings. Permit explicitly scoped retries. Block affected sections on incomplete evidence or unresolved conflicts.

| Incoming evidence | Apply behavior |
| --- | --- |
| Previously omitted category or nomination | Add only missing facts, reuse verified title links and existing nominations. |
| Identical or reordered capture | No fact changes or duplicate enrichment jobs. |
| Confirmed results after nominations | Update outcomes in place, including ties. Mark non-winners only with complete result evidence. |
| Older, pending or incomplete capture | Never downgrade known results. Missing rows remain untouched and are reported. |
| Corrected winner, changed nominee/link or ambiguous alias | Require explicit reviewed correction with provenance. Never overwrite pinned links automatically. |

3. Bind approval to the payload hash, selected scope, mappings and database revision. Reject stale previews; serialize competing writes per edition. Apply atomically per ceremony with uniqueness constraints, replay protection and an audit of actor, source, counts and before/after values. Roll back failed writes. Queue existing enrichment only for eligible pending links after successful commit with retry-safe dispatch.

Exit: integration tests cover no-write preview, authorization, stale approvals, concurrency, rollback, source conflicts, repeat imports, winner corrections, absent categories and enrichment retries for both sources.

## Phase 4: Administration and historical rollout

1. Add admin upload, preview, category mapping, conflict review, confirm, history and retry. Show catalog inclusion separately from recommendation participation and weights. Support optional extension handoff through the same review flow; no automatic apply. Keep manual JSON upload available.
2. Build a coverage report by source and ceremony from captured evidence versus actual database rows. Distinguish not yet scanned, incomplete, missing categories, missing nominations, pending results and reconciled. Do not assume today's category list existed in older years.
3. Pilot on an isolated partial Golden Globes 2026 dataset, then an Oscar edition. Import all evidenced categories, compare counts and sample credits, verify catalog/recognition and recommendation changes, then replay. Exercise 2027 pending-to-final using a synthetic results fixture until verified results exist. Do not infer stored data from the previous SQL example.
4. After explicit approval, backfill selected years in resumable batches, one transaction and report per ceremony. Skip unchanged editions, retry only failures, retain unresolved items and verify restore procedures before live writes. Update runbooks, schema, API and recommendation docs at cutover.

Exit: for both sources a partial ceremony becomes complete against reviewed evidence, a second pass has zero fact changes, and later winners update the same nominations. Every category is accounted for as imported or explicitly unresolved. No silent exclusions or deletions; unresolved editions cannot be marked complete.

## Verification gates

Use the [repository runner](../TESTING.md). Wire parser fixtures into a runner-managed suite before running them; test runner changes with `python -B scripts/run_tests.py runner`. Add focused tests for each phase before its check. Example filters (include new test names as implemented):

```powershell
python -B scripts/run_tests.py server-unit --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~MovieRecommendationScorerTests"
docker info --format '{{.ServerVersion}}'
python -B scripts/run_tests.py server-integration --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~GoldenGlobe|FullyQualifiedName~Oscar|FullyQualifiedName~MovieAwards|FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests"
```

Run all affected integration tests with Docker. Ask before web tests or browser-driven checks after frontend edits, including extension and Playwright smoke checks. Ask separately before the full local `all` pre-push suite. Validate documentation with `python -B scripts/check_markdown_links.py`.