# Awards importer progress

2026-12-18 | [Master plan](awards-importer.md#roadmap) | [Offline evidence](awards-importer.md#resume-checkpoint)

- Phase 1: capture tooling implemented. Standalone CLI access and credit accuracy remain unverified for rollout.
- Phase 2: closed. Both policy decisions approved: 17 Globe categories catalog-only and two explicit Oscar WRITING bridges, initially inherited at 3/1.
- Phase 3: complete. Exact scoped aliases, participation, settings bridges and recommendation rules have focused tests.
- Phase 4: complete. Offline archive tests cover replay, sparse and ambiguous evidence, ties, reviewed corrections and legacy ownership.
- **Phase 5: complete locally; no cutover.** Local scaffolding and execution approved. All upgrades, transfers and rollback writes ran only in disposable PostgreSQL; the restored database was read-only. No deployment, historical backfill, or live transfer.
- Phase 6: [administrator endpoints](../../../server/src/MediaDock.Api/Administration/AwardImportEndpoints.cs) and [transactional review](../../../server/src/MediaDock.Infrastructure/Persistence/AwardImportReview.cs) implemented. Local synthetic verification only. No live transfer entrypoint or automatic cutover.
- Phase 7: [dashboard](../../../web/src/features/dashboard/AwardImportPanel.tsx), participation controls, coverage, clipboard handoff and manually reviewed batches implemented. [Resume here](#resume). No approval for real imports, deployment or backfill.

## Migration and parity

- [Archive schema](../../../server/src/MediaDock.Infrastructure/Persistence/Migrations/20261217145530_AddAwardImportArchive.cs), [unknown ceremony year](../../../server/src/MediaDock.Infrastructure/Persistence/Migrations/20261217152248_AllowUnknownAwardCeremonyYear.cs) and [integrity fences](../../../server/src/MediaDock.Infrastructure/Persistence/Migrations/20261217155134_EnforceAwardArchiveIntegrity.cs) are additive. The last migration requires PostgreSQL `btree_gist`. It enforces one participation row per category, overlapping raw-label/verified-ID alias scopes, append-only capture/audit evidence, source-consistent reviewed edition links and legacy ceremony/category ownership on registry writes. The downgrade leaves the shared extension installed and refuses to discard reviewed links.
- [Transactional legacy transfer](../../../server/src/MediaDock.Infrastructure/Persistence/AwardLegacyTransfer.cs) re-runs preflight, records category bindings and registry anchors, and preserves every original source row and outcome. Repeats refuse to write on a populated archive; legacy CSV and operator SQL imports are fenced after transfer. Before transfer, a Globe result disagreement fails for review instead of creating a second nomination. Local transfer is exercised through the integration tests, not API startup or the EF migrate service.
- The SHA-256-verified manifest transferred 1,196 Oscar and 1,356 Globe nominations with exactly one owner each, 34 categories (17 on), and 39 original/approved alias revisions. Two-way `EXCEPT ALL` found no differences across eight legacy tables. Oscar ceremony years remain unknown; film years were retained at the source/work level.
- The frozen baseline matched event-for-event before and after transfer, including raw multiplicity, readiness, watched/ignore/favorite flags, rated counts, taste, base and adjusted points and the per-ID cap. This also preserves the derived title, category, overlap and scope totals. Only the two approved WRITING lookup modes changed from `missing` to `default`; effective points did not change. Paired API responses matched on identical fixtures in both watched modes; tests also verify participation toggles, separate catalog ownership and edits to the bound WRITING row.
- Rollback: clean schema downgrade preserved source data and guarded downgrade refused to discard stored archive data or unknown years. The populated rehearsal restored a pre-migration PostgreSQL clone, checked migration history, and reproduced the same eight source tables and frozen recommendation events. This verifies recovery of the pre-write test snapshot, not retention of writes after a production backup. Stop writers and account for intervening writes before any future live rollback.

## Repeat locally

The focused and full backend commands passed: 49/49 award/scorer unit tests and 265/265 integration tests, including the opt-in frozen verifier. Use the same ignored, local artifacts from the [master checkpoint](awards-importer.md#resume-checkpoint): `award-manifest.jsonl`, `award-events.csv`, `award-baseline.sql`, and `award-parity-input.jsonl`. The last file was exported using `.test-tmp/award-parity-input.sql` under the exact local database/socket and read-only guards. Do not distribute those artifacts.

```powershell
$env:MEDIADOCK_FROZEN_AWARD_MANIFEST = (Resolve-Path .test-tmp/award-manifest.jsonl).Path
$env:MEDIADOCK_FROZEN_AWARD_PARITY_DIR = (Resolve-Path .test-tmp).Path
try {
    python -B scripts/run_tests.py server-integration --filter 'FullyQualifiedName~AwardImportSchemaTests'
} finally {
    Remove-Item Env:MEDIADOCK_FROZEN_AWARD_MANIFEST,Env:MEDIADOCK_FROZEN_AWARD_PARITY_DIR
}
```

Without the manifest variable the snapshot test skips; without the parity directory it checks row parity and a restored copy without the frozen scoring replay. These are local-only checks. Live execution, deployment, and backfill still require their own approval and preflight; local parity does not verify production state or the Linux deployment gate.

## Resume

The 2026-12-17 offline preflight and its limitations are recorded in the [master checkpoint](awards-importer.md#resume-checkpoint). Its ignored C# harness uses the application identity and participation rules and can be repeated without a database:

```powershell
dotnet run --project .test-tmp/award-preflight/award-preflight.csproj --artifacts-path .test-tmp/award-preflight-artifacts -- .test-tmp/award-manifest.jsonl
```

2026-12-18: [integration scenarios](../../../server/tests/MediaDock.IntegrationTests/AwardImportReviewTests.cs) passed for both sources: synthetic partial 2026 legacy ceremonies, explicit equivalence, conflicting links, pinned Globe and richer Oscar data, 2027 pending to final, correction, scoped retry, stale and competing submissions, forced rollback, one queued enrichment on replay, catalog visibility, recognition and participation. These small fixtures are not a verified historical capture. No restored or live database writes. No new migration. Docker 29.9.1. Commands from the repository root (use the two environment variables in [Repeat locally](#repeat-locally) for integration; clear them afterwards):

```powershell
.\.venv\Scripts\python.exe -B scripts/run_tests.py server-unit --filter 'FullyQualifiedName~AwardImport|FullyQualifiedName~MovieRecommendationScorerTests'
.\.venv\Scripts\python.exe -B scripts/run_tests.py server-integration --filter 'FullyQualifiedName~AwardImport|FullyQualifiedName~GoldenGlobe|FullyQualifiedName~Oscar|FullyQualifiedName~MovieAwards|FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests|FullyQualifiedName~UserAdministrationApiTests|FullyQualifiedName~CatalogOperationsApiTests'
npm --prefix web run build
npm --prefix web run build:award-capture
npm --prefix web run lint
.\.venv\Scripts\python.exe -B scripts/check_markdown_links.py
```

Documentation validation passed for 573 links across 52 files.

Passed: 54/54 unit and 68/68 integration, no skips including frozen parity. Both builds passed (main bundle size warning); lint completed with existing warnings before the final clipboard/batch edits. The system Python command resolved to a Store shortcut, hence the local interpreter.

2026-12-18 continuation: with explicit approval, `.\.venv\Scripts\python.exe -B scripts/run_tests.py all` passed: 309 unit, 270 integration, 291 web, 13 deploy and 46 runner tests; one opt-in frozen manifest integration test was skipped. With both variables from [Repeat locally](#repeat-locally), the skipped `FullyQualifiedName~AwardImportSchemaTests.FrozenManifestSurvivesTransferFieldForField` test then passed separately (1/1), including frozen scoring parity. Docker 29.9.1. Logs: `.test-tmp/mediadock-tests-pf5j1q8e/` and `.test-tmp/mediadock-tests-hjauodsv/`.

The approved isolated Chromium check passed using `.test-tmp/award-browser-smoke.cjs`: upload, preview, approval invalidation, refreshed preview, mocked confirmation, clipboard paste and empty history. A simulated extension scan verified clipboard copy, exported capture JSON and redacted diagnostic JSON contents. API responses and the extension scan were mocked; this does not verify a real scan or a database-backed browser workflow. No IMDb access or database writes.

For the first historical pilot, select Golden Globes 2026 on a separate local disposable copy, not the restored or production database. On 2026-12-18 the user supplied a v1 capture in Downloads, SHA-256 `F2868E42401BEDABF9131D5BFCDBACE21107CEED14DF979250D1909E1F71697B`. The production `ReadImdb` validator accepted it: 30 complete final categories, 172 cards and nominations, 30 winners, 142 non-winners, 80 distinct work IDs and no parser diagnostics. This is structural completeness, not verified historical accuracy. All 170 work records have unknown type and release year; all 172 lack nomination IDs and detail. Two honorary nominations have credits but no work. Offline application of the review identity conditions predicts 56 unresolved identities without credits or distinguishing detail, plus a repeated tuple for two original-song nominations for the same film and credit; this is not a database preview. Unknown media types also prevent the current type-matched catalog-link lookup. The JSON remains outside the repository and was not changed or imported.

The user shared the rendered ceremony page. Its two same-film, same-credit original-song cards explicitly say `For "The Girl in the Bubble"` and `For "No Place Like Home"`; the old parser missed these because the details are plain divs beside the credits. A narrow parser 1.0.2 change and regression fixture were added. `npm --prefix web run build` passed; after explicit approval, `.\.venv\Scripts\python.exe -B scripts/run_tests.py web --filter parseAwardCapture` passed 9/9, `npm --prefix web run build:award-capture` passed, and `.test-tmp/award-song-browser-check.cjs` verified the built scanner on an isolated synthetic page with all network requests intercepted. No new scan of IMDb was performed and the original JSON was not altered. A sampled best-picture card exposed a title and IMDb ID but no distinguishing detail; do not invent one to satisfy the review rule.

The user supplied a fresh 1.0.2 capture in Downloads, SHA-256 `AF47AF6463B28CDDC000DCC7203FBA3C746948E72709CF67EA7C60765F07B5C4`. `ReadImdb` accepted it: 30 complete categories, 172 cards and nominations, 30 winners and no diagnostics. Comparing nominations in memory against the original found exactly six added original-song details and no other nomination changes; the two previously identical song tuples are now distinct. The 56 work-only identity conflicts remain, as do unknown media type and release year for all 170 works. Neither JSON was modified or imported; no database preview was run.

### Golden Globes 2026 disposable pilot

2026-12-18: [review rules](../API_CATALOGS_AND_AWARDS.md#award-import-review) and [regressions](../../../server/tests/MediaDock.IntegrationTests/AwardImportReviewTests.cs) address the 56 work-only cards without fabricating credits or changing the captures. The [opt-in pilot](../../../server/tests/MediaDock.IntegrationTests/AwardImportSchemaTests.cs) verified the 1.0.2 file hash above against the frozen snapshot on disposable PostgreSQL. All 62 legacy nominations matched by mapped category, exact IMDb ID and outcome. The import added 110 facts and bound the 62 existing owners. Replay added and updated zero, with 172 unchanged, 30 sections and one capture. The eight legacy tables remained identical, 17 categories stayed enabled, and restore checks passed. No persistent import or deployment.

Of the 110 additions, two are honorary and 63 have verified source links. The other 45 were archived without title projections: 34 nominations for 31 titles lack a 2026 source record and 11 for seven titles have different labels. Review the ignored `.test-tmp/globes-2026-link-review-af47af64.csv` before any promotion. No title remapping or metadata inference was performed. This is an archive rehearsal, not full catalog reconciliation.

Repeat with both frozen variables from [Repeat locally](#repeat-locally) set in the same block, adding `MEDIADOCK_GLOBE_2026_CAPTURE` to its cleanup. The capture must be the exact local file; it is not distributed. Docker 29.9.1: focused review and pilot passed 7/7; affected suite passed 68/68 (`.test-tmp/mediadock-tests-oqvndyxh/`).

```powershell
$env:MEDIADOCK_GLOBE_2026_CAPTURE = (Resolve-Path -LiteralPath "$HOME/Downloads/goldenGlobes-2026 (1).json").Path
.\.venv\Scripts\python.exe -B scripts/run_tests.py server-integration --filter 'FullyQualifiedName~AwardImport|FullyQualifiedName~GoldenGlobe|FullyQualifiedName~Oscar|FullyQualifiedName~MovieAwards|FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests|FullyQualifiedName~UserAdministrationApiTests|FullyQualifiedName~CatalogOperationsApiTests'
```

Next: confirm the target and backup/restore plan before any persistent transfer, and review missing source records and alternate labels against permitted evidence. The pilot has no live transfer entrypoint. Persistent local writes and another `all` were requested but not approved; no push is needed to reproduce this pilot. Deployment alone would not transfer the legacy rows or apply the ceremony.

Rollout remains gated: obtain permitted, reviewed ceremony evidence and verify credits, multiple works, IDs, release years and media types. Parser v1 cannot represent multiple works on a single card; incomplete sections stay blocked. Unknown source links are not newly fabricated or rematched. Validate real coverage and investigate missing facts before cutover. The file queue is session-local; resume with original files and committed history. Require explicit approval of target, backup, restore, transfer and selected years before any real writes. No production browser, automatic apply, deployment or push.