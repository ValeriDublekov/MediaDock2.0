# Awards importer progress

2026-12-17 | [Master plan](awards-importer.md#roadmap) | [Evidence and exact checks](awards-importer.md#resume-checkpoint)

- Phase 1: capture tooling implemented. Standalone CLI and credit accuracy remain unverified for rollout; not blockers for offline work.
- Phase 2: closed. Inventory, recommendation baselines and decision review complete. Offline check passed for 25 labels and 57 source rows. Both policies approved: 17 Globe categories catalog-only; two explicit Oscar WRITING bridges, inherited 3/1.
- Phase 3: complete offline. `MediaDock.Application/AwardImports` owns exact scoped aliases, participation, legacy settings bridges and recommendation projection. `AwardImportCategoryTests` and `AwardImportParticipationTests` freeze the 25 labels and exercise the existing scorer. No API activation or schema changes; persist bindings and validate legacy seeds before toggles in Phase 5.
- Phase 4: complete offline. [Archive tests](../../../server/tests/MediaDock.UnitTests/AwardImportArchiveTests.cs) cover replay, late IDs, sparse evidence, ties, corrections, distinct nominees and songs, repeated editions, person-only and multi-work facts, legacy ownership and ambiguous aliases. Capture reader fixtures cover immutable section observations. Frozen manifest and boundaries in the master checkpoint. No runtime writer or migration changes.
- **Next: [Phase 5](awards-importer.md#phase-5-migration-and-parity), not started.** Stopped at requested boundary, no external blocker for offline preflight.

## Resume

Start by checking `Get-FileHash .test-tmp/award-manifest.jsonl` against the master checkpoint, then preflight legacy mappings and collisions offline. Present impact, preflight, fallback and rollback before requesting EF scaffolding approval. Execution needs separate authorization on a disposable target. Phase 4 passed 40/40 focused unit and 43/43 Docker integration tests using the repository virtual environment. Approved `python -B scripts/run_tests.py all` passed 295 unit, 255 integration, 289 web, 13 deploy and 46 runner tests.

```powershell
python -B scripts/run_tests.py server-unit --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~MovieRecommendationScorerTests"
python -B scripts/run_tests.py server-integration --filter "FullyQualifiedName~AwardImport|FullyQualifiedName~GoldenGlobe|FullyQualifiedName~Oscar|FullyQualifiedName~MovieAwards|FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests"
```

Do not repeat inventory, baseline, browser or CLI checks unless evidence is missing or invalid. No database needed for this step. Keep the restore read-only, migrations separately gated and Phase 6 preview/apply out of scope. Update this tracker at handoff with checks, blockers and next action.