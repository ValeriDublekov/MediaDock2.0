# Awards Importer: Oscars and Golden Globes

Start with the [progress tracker](awards-importer-progress.md) for current status and next action. The [resume checkpoint](#resume-checkpoint) preserves the evidence. The [current Golden Globes procedure](../GOLDEN_GLOBES_IMPORT.md) remains in effect until cutover.

## Roadmap

| Phase | Depends on | Deliverable |
| --- | --- | --- |
| [1. Capture](#phase-1-capture-and-parser) | Permitted inputs | JSON v1 tooling and capture limitations |
| [2. Analysis](#phase-2-analysis-and-design) | Legacy snapshot and capture contract | Baselines, crosswalk and approved policies |
| [3. Categories](#phase-3-categories-and-participation) | 2 | Category resolution, settings and recommendation rules |
| [4. Archive](#phase-4-nomination-identity-and-archive) | 3 | Winner-independent identity and lossless archive model |
| [5. Migration](#phase-5-migration-and-parity) | 3 and 4 | Legacy compatibility and proven parity before backfill |
| [6. Import](#phase-6-preview-and-transactional-update) | 1 and 5 | Reviewed transactional import |
| [7. Rollout](#phase-7-administration-and-historical-rollout) | 6 and verified capture evidence | Administration and approved historical batches |

Phases 3-5 split the former Phase 2 implementation. Former Phases 3 and 4 are now 6 and 7. Keep new persistence paths inactive until parity is proven. Phase numbering does not authorize migrations, deployment or writes.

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

## Phase 2: Analysis and design

Exit met: the [snapshot and baselines](#resume-checkpoint), [category and link decisions](#phase-2-decision-record), [storage contract](#storage-contract) and [migration gates](#migration-gates) are documented. Both policy decisions are approved. This closes design only; preserving unresolved links is intentional. Implementation and migration proof belong to Phases 3-5.

## Phase 3: Categories and participation

1. Freeze the [category decisions](#category-decisions) in portable offline fixtures, not snapshot PKs. Start with the 17 separate Globe keys, both WRITING bridges and three foreign-language aliases. Reject conflicting mappings.
2. Implement [storage contract](#storage-contract) items 1, 2 and 7 as testable rules. Keep participation independent of settings, defaults and overrides. Exercise both watched modes, taste and scoring deduplication without changing the formula. Defer schema-dependent activation to Phase 5.

Exit: focused [unit tests](#verification-gates) show disabled facts remain visible but cannot qualify, affect taste or score even at nonzero defaults; an enabled zero-point category can qualify. Toggling one source/key leaves others unchanged. Both WRITING settings edits resolve correctly with initial 3/1 parity.

## Phase 4: Nomination identity and archive

1. Before the first persistence model edit, obtain the lossless row-level manifest under the [read-only guards](#migration-gates). Aggregate reports cannot prove field parity. Map all readers and writers, including raw SQL, CSV, ingestion, API and web. Settle ownership and fallback before editing.
2. Implement [storage contract](#storage-contract) items 3-6. Preserve richer CSV facts and legacy keys. Separate evidence, current facts and title projections. Do not reuse historical CSV category/year filters for complete imports.

Exit: offline identity and model tests cover replay, winner changes, ties, distinct actors/songs, missing credits, person-only and multi-work records. Ambiguous matches are blocked, not inserted again. Verify both sources' legacy bridges without activating new writers.

## Phase 5: Migration and parity

Local exit met, without deployment or cutover. See [migration and parity evidence](awards-importer-progress.md#migration-and-parity) for the frozen row and scoring comparisons, affected API coverage and disposable rollback rehearsal.

1. Follow [data contracts](../DATA_CONTRACTS.md), [operations](../OPERATIONS.md) and every [migration gate](#migration-gates). Present impact, preflight results, fallback and rollback before requesting approval for EF scaffolding. Obtain separate execution approval; rehearse only on an authorized disposable PostgreSQL instance.
2. Integrate all persistence readers and writers, including CSV replay, settings and recommendations. Replace winner-dependent Globe v1 matching or disable incompatible paths before cutover. Compare the row manifest and frozen baselines before any backfill.

Exit: affected [integration tests](#verification-gates) pass, reimports cannot recreate duplicates, rollback is rehearsed and there are no unexplained field, link, eligibility, taste or score differences. No destructive merge or drop before reconciliation, backup and rollback verification.

## Phase 6: Preview and transactional update

Local implementation and [synthetic checks](awards-importer-progress.md#resume) available. See the [review contract](../API_CATALOGS_AND_AWARDS.md#award-import-review). The original checkpoints below describe earlier phases, not current activation.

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

## Phase 7: Administration and historical rollout

Dashboard, manual batches and synthetic pilots are implemented locally. [Outstanding rollout gates](awards-importer-progress.md#resume) still apply. Parser 1.0.1 preserves explicit winners alongside pending results as mixed evidence, never deriving losses in an unconfirmed section.

1. Add admin upload, preview, category mapping, conflict review, confirm, history and retry. Show catalog inclusion separately from recommendation participation and weights. Support optional extension handoff through the same review flow; no automatic apply. Keep manual JSON upload available.
2. Build a coverage report by source and ceremony from captured evidence versus actual database rows. Distinguish not yet scanned, incomplete, missing categories, missing nominations, pending results and reconciled. Do not assume today's category list existed in older years.
3. Pilot on an isolated partial Golden Globes 2026 dataset, then an Oscar edition. Import all evidenced categories, compare counts and sample credits, verify catalog/recognition and recommendation changes, then replay. Exercise 2027 pending-to-final using a synthetic results fixture until verified results exist. Do not infer stored data from the previous SQL example.
4. After explicit approval, backfill selected years in resumable batches, one transaction and report per ceremony. Skip unchanged editions, retry only failures, retain unresolved items and verify restore procedures before live writes. Update runbooks, schema, API and recommendation docs at cutover.

Exit: for both sources a partial ceremony becomes complete against reviewed evidence, a second pass has zero fact changes, and later winners update the same nominations. Every category is accounted for as imported or explicitly unresolved. No silent exclusions or deletions; unresolved editions cannot be marked complete.

## Local capture

The [source adapter](../../../web/src/awardCapture/parseAwardCapture.ts) recognizes the IMDb event pages for both award sources. It inspects only the rendered document, records an incomplete result for navigation and markup gaps, and never fetches submitted URLs from the API. IMDb's [published data-use policy](https://help.imdb.com/article/imdb/general-information/can-i-use-imdb-data-in-my-software/G5JTRESSHJBBHTGX) restricts automated extraction. The local operator requested a one-off personal inspection; this does not establish permission for distribution or recurring scraping. Do not schedule the tool, distribute captures, or bypass a blocked browser. Use licensed or otherwise permitted inputs for any continuing import workflow.

```powershell
npm --prefix web run build:award-capture
```

For Chrome, load the unpacked `.test-tmp/award-capture-extension/` directory, open the event tab, choose the evidence available, and select **Scan active tab**. Leave the tab and popup open while the scan runs. Review category counts and gaps before exporting JSON. Store the export in `.test-tmp/`; the separate diagnostics export contains counts and codes but no URLs, labels, IDs or nominations. The Oscar ceremony number must be supplied separately from the event year.

For CLI use, install the Playwright Chromium runtime with `npx playwright install chromium` from `web/` when needed. Use the same built scanner and run from the repository root:

```powershell
npm --prefix web run capture:awards -- https://www.imdb.com/event/ev0000292/2027/1/ --results pending
npm --prefix web run capture:awards -- https://www.imdb.com/event/ev0000003/2025/1/ --ceremony-number 97 --results final --visible
```

The CLI starts headless unless `--visible` is supplied and uses no saved browser profile. It writes JSON to `.test-tmp/award-captures/`; exit code `2` means evidence was exported but is incomplete. Access denial or a redirect is a failure, not an empty ceremony. `--results final` is an operator assertion; the parser still requires an explicit winner and complete category evidence before assigning losses. Media type and release year remain unknown when the adapter lacks verified evidence; do not infer them from title names.

## Phase 2 decision record

Design only, 2026-12-17. Local restore `mediadock_prod_restore_20261029`; no new data collection. IDs below are snapshot locators, **not** portable keys. Rates are win/nomination before taste and cap. An excluded association has no scoring event, unlike an eligible event worth zero. Approval covers the two category policies below, not implementation or backfill.

### Category decisions

Each row below is a separate `golden_globes` identity proposal. Shared disposition for **every** row: exact raw award exists, no alias, `award_other`, zero nominations, no participation filter today. Stored fallback 0/0 is **not** an override; inherited 2/0.5, no actual events. Retain original ID, spelling and previous key in the crosswalk; add an exact alias only for this label. **Approved:** all 17 start visible in the catalog with recommendation participation off, no exceptions. If enabled later they inherit 2/0.5 at today's settings. No inferred synonyms, historical merges or type assignments. Block this seed if any affected row has acquired nominations or customized weights since the snapshot.

| Award ID | Raw label shorthand (exact text in local CSV) | Proposed key |
| ---: | --- | --- |
| 230 | Director, motion picture | `director_motion_picture` |
| 234 | Original score, motion picture | `original_score_motion_picture` |
| 237 | Original song, motion picture | `original_song_motion_picture` |
| 241 | Female actor, limited/anthology/TV movie | `female_limited_anthology_tv_movie` |
| 242 | Male actor, limited/anthology/TV movie | `male_limited_anthology_tv_movie` |
| 228 | Female actor, film drama | `female_motion_picture_drama` |
| 231 | Male actor, film drama | `male_motion_picture_drama` |
| 232 | Female actor, film musical/comedy | `female_motion_picture_musical_comedy` |
| 236 | Male actor, film musical/comedy | `male_motion_picture_musical_comedy` |
| 227 | Female supporting actor, film | `female_supporting_motion_picture` |
| 229 | Male supporting actor, film | `male_supporting_motion_picture` |
| 243 | Female supporting actor, TV | `female_supporting_tv` |
| 244 | Male supporting actor, TV | `male_supporting_tv` |
| 245 | Female actor, TV drama | `female_tv_series_drama` |
| 246 | Male actor, TV drama | `male_tv_series_drama` |
| 247 | Female actor, TV musical/comedy | `female_tv_series_musical_comedy` |
| 248 | Male actor, TV musical/comedy | `male_tv_series_musical_comedy` |

| Source and current evidence | Stable identity and history | Participation and effective points | Review boundary |
| --- | --- | --- | --- |
| `oscar`: `WRITING (Adapted Screenplay)` 120, previously produced/published 55, another medium 50 | Retain mixed-case canonical key and all three raw labels; `WRITING (ADAPTED SCREENPLAY)` is a settings row only | On; exact lookup misses, 3/1 default, 225 matched events, base 315, 67 rated IDs | No change needed for parity; explicit settings bridge only |
| `oscar`: `WRITING (Original Screenplay)` 120, written directly for screen 105 | Retain mixed-case canonical key and both raw labels; `WRITING (ORIGINAL SCREENPLAY)` is a settings row only | On; exact miss, 3/1 default, 225 matched events, base 315, 75 rated IDs | Same; never case-fold all keys |
| `golden_globes` 216: `Best Motion Picture – Non-English Language` (en dash) | Preserve award and exact alias to `foreign_film_foreign_language` | On, override 1/0.5; 12 matched events, base 7 | Existing mapping only |
| `golden_globes` 226: `Best Motion Picture - Non-English Language` (hyphen) | Same key; retain separate raw award and alias | On, same override; zero nominations | Do not coalesce raw awards or infer duplicate facts |
| `golden_globes`: `Foreign Film - Foreign Language` | Same key; alias only, no award row to invent | On at key level, same override; no event | Require edition evidence before extending to historical facts |

**Approved for WRITING:** retain both original uppercase rows, values 3/1 and `is_override=false`. Explicitly bind each to its corresponding mixed-case canonical key for future settings edits without creating a second editable row. Audit the change from missing to inherited; effective points must stay unchanged. Stop for a second target, an active formerly missed override or a conflicting exact row; no automatic precedence. Existing foreign-language alias resolution is compatibility evidence, not proof that different historical contests were identical.

### Link decisions

For each `golden_globes` ID below, preserve the source title PK, exact `(title, year, nominee_type)`, nomination FK, manual IMDb ID, version 1 and enrichment state. Keep the category **on**. Never merge by IMDb ID, change a canonical type to fit a category, unpin, or enqueue a rematch. The 53 source `series` pins below have **no event** for eligibility, taste or points from that link. A separate valid association can still qualify the IMDb ID. No decision is needed to carry these forward. Require per-row evidence of the work/edition, intended source type and canonical target before any correction; a mixed TV category alone is insufficient.

| Current mismatch and category | Source IDs (one retained identity each) | Rate if matched today |
| --- | --- | --- |
| 42 to `movie`, limited/anthology/TV movie | 56, 85, 95, 104, 167, 193, 220, 222, 264, 272, 281, 292, 293, 305, 329, 366, 388, 403, 445, 465, 481, 499, 509, 555, 573, 582, 638, 678, 689, 763, 810, 812, 886, 887, 994, 1029, 1038, 1084, 1105, 1153, 1159, 1182 | Default 2/0.5 |
| 6 to `movie`, stand-up | 1242, 1422, 1424, 1425, 1426, 1427 | Override 0/0 |
| 5 to `documentary`, stand-up | 1238, 1244, 1253, 1267, 1423 | Override 0/0; documentary unsupported |

These four other series rows are **matched and eligible**. Keep separate source identities and original years; shared IMDb metadata and one candidate per ID do not establish a work or season alias. No manual change for parity. Block reuse as a new season/anthology mapping, relinking or date correction until independently evidenced.

| IMDb ID | Source row, exact title and ceremony | Current category | Retained rate and contribution |
| --- | --- | --- | --- |
| `tt13207736` | 478 Dahmer - Monster: The Jeffrey Dahmer Story (2023) | Limited/anthology/TV movie | On, default 2/0.5; nomination 0.5 |
| `tt13207736` | 1418 Monster (2025) | Limited/anthology/TV movie | On, 2/0.5; nomination 0.5; ID total 1, adjusted 1.133864 |
| `tt1844624` | 1036 American Horror Story: Asylum (2012) | TV drama | On, 2/0.5; nomination 0.5 |
| `tt1844624` | 859 American Horror Story: Coven (2014) | Limited/anthology/TV movie | On, 2/0.5; nomination 0.5; ID total 1, adjusted 1.106867 |

### Storage contract

Proposed logical constraints, not DDL. Preserve [source ownership](../DATA_CONTRACTS.md), [schema](../DATA_SCHEMA.md) and [version fences](../DATA_BEHAVIOR.md).

1. `award_categories`: immutable ID, unique exact `(source, stable_key)`. Keep a source-consistent FK throughout. Extend `award_category_aliases` with exact raw name, adapter namespace, optional verified source category ID, edition scope and decision provenance. Enforce one target per alias in overlapping scopes; conflicting ID/name evidence blocks resolution. Normalization suggests candidates only. Preserve every original award/label and mapping revision; never use `award_other` as a new identity. New evidenced categories get independent IDs, unresolved evidence stays archived without automatic projection.
2. `award_category_participation`: one required boolean per category, default false. Explicitly seed the five active Oscar and twelve mapped Globe keys true, including stand-up. Fail migration on missing seed for existing facts. Keep all 19 `recommendation_award_weights` rows and the singleton source defaults intact, including the unused fallback row. Bind at most one weight row to one category by exact source/key or reviewed bridge. Only `is_override=true` replaces dynamic defaults, including explicit zeros. No copying defaults into overrides or sharing fallback edits across new keys. Settings must enumerate categories even without a weight; toggling participation never edits rates.
3. `award_editions`: unique source/event/edition, including ceremony discriminator for repeat events; retain Oscar number, ceremony year and film year separately. `award_capture` and immutable section/card observations retain permitted input hash, adapter/schema version, provenance, raw labels/IDs, completeness, outcome evidence and diagnostics. Distinguish navigation-only, rendered empty, partial and complete. Keep unresolved observations and database-only rows; a missing card never deletes a fact.
4. `award_nomination` is the identity registry. Unique `(edition, category, identity_namespace, identity_key)` plus unique source-scoped external-ID and legacy-key crosswalks. Resolve durable nomination ID first, then reviewed equivalent crosswalk, then a complete versioned, unambiguously encoded tuple of source work identities, nominee IDs/roles and distinguishing detail (song, episode, credit). Preserve credit order in evidence; sort only semantically unordered sets. Compare full tuples on hash hits. Never key on outcome, display text alone, card position or IMDb ID alone. If an ID arrives later attach it to the same verified identity. Sparse, contradictory or multiple matches stay unresolved, not a second fact. Give every retained legacy row a lossless source-table/PK anchor even when external matching is blocked.
5. Existing Oscar and Globe rows own supported facts and outcomes; use unique typed FKs to registry identities. Related `award_nominee`, `award_work`, `award_credit` rows support zero or many works, people, groups, song and non-title details, including unresolved names. Extension-only facts own their outcomes until represented by an authoritative source row. Keep pending/unknown/not-won/won evidence distinct; legacy false alone is not confirmed loss. Preserve legacy booleans for parity. Transfer ownership atomically on projection, retaining history, never dual-write competing current outcomes. Separate nominee cards for the same work survive even if legacy v1 cannot represent them: keep distinct extension facts, no fabricated film or repeated v1 key. History reads each registry identity once; eligible title associations use verified source FKs only. `imdb_titles` alone owns provider metadata.
6. Bridge both Oscar film stable-key paths, ceremony, category, nominee and detail; preserve richer CSV fields when capture is sparse. Retain Globe v1 hashes as lookup aliases only; reconcile winner-only pairs by evidence or block. All CSV writers, capture reconciliation and any remaining [SQL import](../templates/golden_globes_import.sql) must share the winner-independent identity boundary or be disabled before cutover. Keep compact CSV filters out of archive ingestion. Unique constraints plus edition serialization prevent concurrent duplicates. Audit every mapping, correction and outcome revision with before/after, evidence and actor.
7. Use one enabled, type-compatible association set for candidate existence (both watched modes), taste and scoring. Do not apply user candidate exclusions to the rated taste population. Count distinct rated IMDb IDs per media/source/category; group events by IMDb ID/source/category/edition, any win replaces nominations once. Cap after combining sources. Never add archive copies to source events. Catalog, award history and recognition remain independent of participation. Settings, recommendation API queries and scorer must agree on stable keys.

### Migration gates

Local execution was approved for disposable PostgreSQL only. These gates also apply to any future environment; no live execution, deployment, or backfill is authorized here.

1. Verify approved target, schema/history, backup, restore and rollback rehearsal, frozen inputs and writer exclusions. For this snapshot use only local socket, exact database guard, `BEGIN ... READ ONLY` with repeatable read and `ROLLBACK`. Never rehearse writes on this restore. Later scaffold EF only after approval; inspect snapshot, SQL, FKs, indexes and deletion behavior on a separate authorized disposable database. Keep legacy tables/keys readable and reversible; no cascade loss or destructive cleanup.
2. Preflight exact and normalized alias collisions, edition ambiguity, unknown fallbacks, orphan references, unrepresentable multi-card facts, duplicate tuples, conflicting v1 outcomes, partial Oscar keys and weight targets. Compare every original PK, FK, import key, raw field, link/version/status, default and override in both directions, not just totals. Require one owner per legacy fact and zero unexplained additions/deletions. Preserve 1196 Oscar and 1356 Globe nominations, 14 original aliases, 177 pins/166 IDs, 68 unlinked, 57 type mismatches (53 pinned, four other), nine matched series missing ratings. Distinguish proposed new aliases from preserved originals. A blocked correction may remain untouched; non-lossless migration or ambiguous ownership stops cutover.
3. Before backfill, compare the same frozen user, settings, metadata and filters with the [checkpoint](#resume-checkpoint). Translate keys via reviewed crosswalk only. Diff `award-events.csv` by IMDb/source/key/edition including raw multiplicity, win, rate mode, base, rated count, taste and adjusted points; `award-titles.csv` by IMDb/source including readiness and every eligibility flag; `award-categories.csv` by source/key/media; `award-summary.csv` at all four scopes; `award-union.csv` by IMDb including overlap and cap. Require empty symmetric differences and exact discrete/base values, compare decimal results before rounding where available and totals at six decimals. Record any approved lookup-mode change separately; never mask point drift. Add a paired API comparison on identical fixtures: the SQL baseline is not a ranking oracle.
4. Assert default Oscar 402/885, Globe movies 396/288 and series 300/406.5 (694.5 together), overlap 202, union 896, 1686 events/247 wins, 1579.5 base, 1674.911508 adjusted before cap, five capped, 1669.274708 after cap. Include watched union 1156. Separate later backfill, policy and link-change deltas by ID and cause; recompute taste spillovers and shared caps rather than attributing all differences to new titles.
5. Regression fixtures: disabled-only nonzero category visible but absent in both candidate modes, taste and score; mixed enabled/disabled title; enabled zero-only rated-ready metadata without a personal rating qualifies; toggle one source with same key in another, change defaults, restore overrides. Exercise both WRITING settings misses and conflicting overrides, both dashes and alias-only history, all 17 isolated keys, all pin dispositions and stale enrichment versions. Verify multiple actors/songs, ties, repeated editions, person-only and multi-work facts, mixed pending/honorary results, incomplete evidence, winner changes, reordered/replayed CSV and JSON, concurrent inserts and rollback. Assert distinct archive counts and deduplicated scoring separately. Use [verification gates](#verification-gates) after implementation.

## Resume checkpoint

- Phase 5 implementation checkpoint (2026-12-17): [local verification completed](awards-importer-progress.md#migration-and-parity) with three migrations, a transactional legacy transfer, writer fences, settings and recommendation bindings, frozen parity and rollback. New capture writers are not active. The [progress tracker](awards-importer-progress.md#repeat-locally) records exact repeat commands. Live cutover and historical backfill remain outside this phase.
- Phase 5 offline preflight (2026-12-17): verified the frozen manifest SHA-256 below and ran the ignored `.test-tmp/award-preflight/` C# harness against the actual legacy alias and participation code. All 2552 nominations have source references and nonblank import keys; zero generated legacy-alias collisions, duplicate Globe year/award/title anchors or unreferenced source titles. All 1196 Oscar stored keys reproduce from current fields; no partial source key or missing nominee ID. All 14 original aliases coexist with the approved crosswalk, with no case-insensitive or normalized cross-target collision; all 30 Globe award mappings match the original aliases. The 17 fallback awards have no nominations and resolve to 17 distinct disabled keys. All 17 active category seeds and 19 weight targets are accounted for; both WRITING bridges retain inherited 3/1. This is snapshot-only: the preflight did not access a database or execute a migration, and does not prove edition disambiguation, representability of unobserved multi-card facts, provider links, field parity, scoring parity or rollback. The harness and build artifacts remain local under `.test-tmp/`; see the [progress tracker](awards-importer-progress.md#resume) for the repeat command and proposed safeguards.
- Phase 4 (2026-12-17): before model edits, `.test-tmp/award-manifest.sql` exported `.test-tmp/award-manifest.jsonl` (SHA-256 `D0E14420F64737CFED574B7705BB4EF53A019ED66FC7041E677BC5032669B46D`) under the local Docker Desktop socket, exact `mediadock_prod_restore_20261029` and read-only guards in repeatable read, ending in rollback. Parsed full rows: 1196 Oscar nominations, 588 movies, 1356 Globe nominations, 1329 titles, 30 awards, 14 aliases, 19 weights, one general settings row. Keep both files ignored and local. This freezes the input, not migration parity.
- Offline [observations](../../../server/src/MediaDock.Application/AwardImports/AwardCaptureArchive.cs), [registry](../../../server/src/MediaDock.Application/AwardImports/AwardNominationRegistry.cs) and [legacy bridges](../../../server/src/MediaDock.Application/AwardImports/AwardLegacyRows.cs): scoped full JSON tuple v1 (unordered works and nominees, ordered credits), source external IDs, typed table/PK anchors, lookup-only v1 hashes. Unresolved observations and rejected legacy rows remain available; null resolution means stop for review. `IdentityComplete` and verified source title IDs must come from reviewed evidence, never assumed from capture completeness or an IMDb link. A legacy owner blocks competing winner writes. Keep extension-only facts separate; project verified titles only. No schema, runtime activation or CSV filters in this model.
- Phase 5 touchpoints: EF, both CSV importers, operator SQL, and the recommendations/settings APIs now respect the archive boundary. Existing catalog, award recognition, favorites, dashboard, enrichment, ingestion dispatch and web routes retain the original sources and keys. Capture preview/apply and historical rollout are separate phases.
- Implemented: JSON v1 [reader](../../../server/src/MediaDock.Application/AwardImports/AwardImportCaptureReader.cs), shared parser and browser scanner, Chrome extension build, Playwright CLI, and [read-only legacy inventory](../templates/award_import_inventory.sql). None is wired to a runtime write path.
- Passed: `python -B scripts/run_tests.py server-unit --filter 'FullyQualifiedName~AwardImportCaptureReaderTests'` (18); `python -B scripts/run_tests.py web --filter parseAwardCapture` (6 offline fixtures before extension edits); `npm --prefix web run build:award-capture`; `npm --prefix web run build`; `python -B scripts/run_tests.py server-integration --filter 'FullyQualifiedName~AwardImportInventoryTests'` (1 on disposable PostgreSQL).
- Approved browser verification on 2026-12-17: rebuilt the scanner and fixed its injection export and previously skipped honorary categories. The synthetic Chromium regression and the Chrome popup's active-tab scan passed; both export controls appeared, but download contents were not checked. The production web build passed. The added Vitest fixture has not been run with the web suite.
- Stable-scroll scanner results from already open IMDb tabs (aggregate only; no interactive ceremony JSON exported):

	| Ceremony | Categories | Raw cards | Parsed nominations | Distinct title IDs | Winners | Scanner status |
	| --- | ---: | ---: | ---: | ---: | ---: | --- |
	| Golden Globes 2026 | 30 | 172 | 172 | 80 | 30 | Complete |
	| Golden Globes 2027 | 29 | 171 | 171 | 86 | 1 | Incomplete: `pending` conflicts with an explicit honorary winner |
	| Oscars 2025 | 27 | 126 | 126 | 50 | 29 | Complete; two categories have multiple explicit winners |

- The fresh headless CLI for Golden Globes 2027 returned HTTP 403; do not bypass it. The fresh visible CLI for Oscars 2025 exported an incomplete diagnostic JSON with zero categories under `.test-tmp/award-captures/`; the loaded document did not confirm the requested edition and did not expose recognized sections. Neither verifies a usable standalone CLI capture. The interactive totals do not establish work/credit accuracy. Verify release year, media type, unmatched named credits and multiple-work cards with source evidence and regression fixtures before using captured facts. Preserve 2027's mixed result evidence without inferring losses.
- Read-only inventory completed on 2026-12-17 against the authorized local restore `mediadock_prod_restore_20261029` only. The query verified the database name, local Unix socket and read-only mode in the same repeatable-read transaction, then rolled back. No live server access, migrations or database writes. The local report at `.test-tmp/award-import-inventory.csv` has 714 rows: 225 Oscar category/ceremony rows, 278 Golden Globe category/year rows, 14 aliases, 177 manual IMDb links, 19 award weight rows and one default-weight row. The query found no legacy collision candidates, conflicting manual IMDb links, unlinked Oscar nominations or unreferenced source titles on this restore. These are snapshot-specific results, not merge decisions or proof of the current production state.
- Phase 2 baseline measured 2026-12-17 on that restore, reusing the 714-row report. From the repo root, `& .\.test-tmp\award-review.ps1` rechecks saved CSVs offline. To refresh only the two inputs on the same authorized local restore, run `& .\.test-tmp\award-run.ps1` then `& .\.test-tmp\award-run.ps1 -Gaps` before review. Both SQL scripts (`award-baseline.sql`, `award-gaps.sql`) use local Docker Desktop, socket, database and read-only guards, repeatable read and rollback. Keep the ignored scripts and CSVs local, including personal eligibility flags. No browser rerun, migrations or writes.
- [Eligibility and event loading](../../../server/src/MediaDock.Api/Recommendations/MovieRecommendationsApiService.cs): count distinct canonical IMDb IDs with a nomination, movie only for Oscars, matching nominee and IMDb type for Globes. Ready requires enriched, nonblank title and IMDb rating. For the sole active user, both candidate columns exclude ignored and **any** favorite per current query (not just `ToWatch` as documented; zero default-count difference here). Default also excludes personal ratings. No year/genre filters or paging. Points below are for default candidates only, before request coefficients.

	| Source | Type-matched IDs | Ready | Include watched | Default | Default events (wins) | Base | Taste-adjusted before cap |
	| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
	| Oscars, movie | 588 | 588 | 579 | 402 | 748 (96) | 885 | 929.542488 |
	| Globes, movie | 587 | 587 | 577 | 396 | 410 (56) | 288 | 298.926385 |
	| Globes, series | 349 | 340 | 331 | 300 | 528 (95) | 406.5 | 446.442635 |
	| Distinct union | 1184 | 1175 | 1156 | 896 | 1686 (247) | 1579.5 | 1674.911508 |

- [Scoring](../../../server/src/MediaDock.Application/Recommendations/MovieRecommendationScorer.cs): 202 default movies overlap. Cap the combined adjusted sum once per IMDb ID at 10 (5 affected); sum of components **1669.274708**. SQL reproduction, rounded to six decimals, not an API ranking test. Taste counts distinct rated IDs per media/source/key across editions, compares category mean to all personal ratings, clamps ratio to 0.5-1.5, defaults to 1 below three ratings or without positive global mean. Scoring groups by IMDb ID/source/exact key/ceremony or year; any win replaces nomination points. No rows collapsed here: 1196 Oscar and 1231 Globe type-matched events, base 1511 and 967 respectively before readiness/user filters. See `.test-tmp/award-events.csv`, `award-categories.csv`, `award-titles.csv`, `award-summary.csv` and `award-union.csv` (default only). In summary, union adjusted values are **after** cap; never sum repeated title totals from event rows.
- Inventory review (`award-writing.csv`, `award-variants.csv`): eight Oscar labels map to five canonical keys, including three adapted and two original writing labels. Both mixed-case canonical writing keys miss uppercase weight rows under exact comparison (450 events); do not silently normalize. All 14 aliases are Globe aliases, covering 12 keys. Of 30 Globe labels, 13 match aliases; both dash variants of Non-English Language share `foreign_film_foreign_language` (0 and 12 nominations); `Foreign Film - Foreign Language` is alias-only. Preserve this existing resolution without assuming historical equivalence. The other 17 labels (acting, director, score, song) have no nominations and share `award_other`; no identity or participation decision follows from that fallback.
- Win/nomination defaults: Oscar 3/1, Globes 2/0.5. Of 19 rows, 13 inherit (including `award_other` despite stored 0/0); absent keys also inherit. Six overrides: Oscar `DIRECTING` 2/1, `CINEMATOGRAPHY` 1/1; Globes `foreign_film_foreign_language`, `television_movie`, `television_special_variety_or_musical` 1/0.5 and `best_performance_in_stand_up_comedy_on_television` 0/0. The latter has 12 nominations, one type-matched ID (`tt34491055`), excluded for missing rating, **not** zero points. No default candidate has zero total here.
- Reconciled all raw counts by key. Of 1356 Globe nominations, 68 lack IMDb IDs (2 movie, 66 series), 57 mismatch type (4 movie to documentary, 48 series to movie, 5 series to documentary); another nine matching series lack ratings. `award-pins.csv` and `award-gaps.csv`: 177 manual rows (76 movie, 101 series), version 1, 166 distinct syntactically valid IDs. All 53 series mismatches are pinned; preserve links and review types. Two IDs span different names (`tt13207736` and `tt1844624`); review anthology/season identity without merging source rows. Valid format does not verify a match.
- Phase 2 analysis and proposed design complete; see [decision record](#phase-2-decision-record), [link decisions](#link-decisions), [storage contract](#storage-contract) and [migration gates](#migration-gates). Offline `& .\.test-tmp\award-decisions.ps1` passed on saved inputs: `award-decision-categories.csv` has 25 labels (17 + 5 + 3); `award-decision-links.csv` has 57 distinct source IDs (42 + 6 + 5 excluded and four eligible). All three files are local under `.test-tmp/`. No new SQL, baseline measurement, inventory, browser or CLI run. `python -B scripts/check_markdown_links.py` passed (527 links, 51 files).
- User approved both policies on 2026-12-17: all 17 empty Globe categories start catalog-only; explicitly bind both uppercase Oscar WRITING settings rows to their mixed-case canonical keys, preserving inherited 3/1. No further policy decision pending. Preserve the 53 pins, both name pairs and historical aliases unchanged; corrections require separate evidence.
- Design checkpoint closed. Resume from the [progress tracker](awards-importer-progress.md); the implementation, migration and rollout gates remain in force.

## Verification gates

Use the [repository runner](../TESTING.md). Wire parser fixtures into a runner-managed suite before running them; test runner changes with `python -B scripts/run_tests.py runner`. Add focused tests for each phase before its check. Example filters (include new test names as implemented):

```powershell
python -B scripts/run_tests.py server-unit --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~MovieRecommendationScorerTests"
docker info --format '{{.ServerVersion}}'
python -B scripts/run_tests.py server-integration --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~GoldenGlobe|FullyQualifiedName~Oscar|FullyQualifiedName~MovieAwards|FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests"
```

Run all affected integration tests with Docker. Ask before web tests or browser-driven checks after frontend edits, including extension and Playwright smoke checks. Ask separately before the full local `all` pre-push suite. Validate documentation with `python -B scripts/check_markdown_links.py`.