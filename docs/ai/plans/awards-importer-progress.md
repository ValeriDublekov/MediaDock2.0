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

Passed: 54/54 unit and 68/68 integration, no skips including frozen parity. Both builds passed (main bundle size warning); lint completed with existing warnings before the final clipboard/batch edits. The system Python command resolved to a Store shortcut, hence the local interpreter. Web tests, browser checks and `all` were requested but not approved. Next, after approval, run `.\.venv\Scripts\python.exe -B scripts/run_tests.py all` with Docker and verify upload, clipboard, export and review in an isolated browser with synthetic data. No live IMDb checks or access workarounds.

Rollout remains gated: obtain permitted, reviewed ceremony evidence and verify credits, multiple works, IDs, release years and media types. Parser v1 cannot represent multiple works on a single card; incomplete sections stay blocked. Unknown source links are not newly fabricated or rematched. Validate real coverage and investigate missing facts before cutover. The file queue is session-local; resume with original files and committed history. Require explicit approval of target, backup, restore, transfer and selected years before any real writes. No production browser, automatic apply, deployment or push.