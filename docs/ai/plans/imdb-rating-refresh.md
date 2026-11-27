# IMDb Rating Refresh

## Goal

Keep ratings current for canonical IMDb titles already in `imdb_titles` whose stored year is the current calendar year or the previous calendar year. Fetch IMDb's aggregate ratings dataset directly, implement the workflow in .NET, and support both an administrator-triggered run and a weekly overnight run.

The initial refresh updates only IMDb rating and vote-count fields (and the canonical update timestamp if required by existing persistence semantics). It does not create titles or overwrite title metadata, media type, enrichment status, award data, or user-owned ratings.

## Planning Layout

| Phase | Scope | Detailed plan |
| --- | --- | --- |
| 1 | Optional dataset/resource discovery; not a prerequisite for implementation | [Phase 1](imdb-rating-refresh-phase-1-discovery.md) |
| 2 | Reusable .NET download, parsing, selection, and database update pipeline | [Phase 2](imdb-rating-refresh-phase-2-dotnet-pipeline.md) |
| 3 | Manual and scheduled execution, admin visibility, and operational safeguards | [Phase 3](imdb-rating-refresh-phase-3-operations.md) |

Complete all three phases before running the consolidated feature test suites. Phase 1's dataset-shape discovery and non-mutating baseline must be recorded; its measurements may be produced by the full-snapshot Phase 2 run rather than a separate harness. Phase 2 implements the update-only service, and Phase 3 adds scheduling, admin visibility, and operational diagnostics. Do not start production scheduling until the update-only path has passed its data-integrity checks.

## Decisions

- Select rows by the canonical title's stored year: the current calendar year and the immediately preceding calendar year. Capture the current year once at run start using `Europe/Sofia`; do not hard-code specific year numbers or let a run crossing midnight change its selection window.
- Use IMDb's official [`title.ratings.tsv.gz`](https://datasets.imdbws.com/title.ratings.tsv.gz) download over HTTPS. No browser automation or Python runtime dependency is needed. Python may be used for one-off analysis, but the maintained workflow belongs in the application.
- The intended use is one individual's private, personal, non-commercial project. Do not expose the dataset or derived catalog for shared/public use, redistribution, or commercial use without separately confirming permission.
- Match dataset `tconst` values to existing canonical IMDb IDs. The ratings dataset does not provide title year or title metadata, so the existing database supplies the initial year-based candidate set.
- Keep data acquisition, TSV parsing, row-selection policy, and persistence as separate responsibilities. Implement the existing-title year selector first; defer configurable rating/vote thresholds and new-title seeding until a later phase.
- Prefetch the selected canonical IDs and current values before scanning the dataset. Avoid a database lookup per dataset row; update only changed ratings/vote counts using a measured set-based or batched approach.
- Record actual compressed and decompressed byte counts, row counts, and elapsed time. With a streaming download/decompression/parser pipeline, report dataset acquisition and scan as a combined elapsed stage unless the phases are independently measured; do not present overlapping durations as additive.

## Constraints and Risks

- Verify the actual file schema, compression, sort order, and update behavior against a full official snapshot. The file is sorted by IMDb ID (`tconst`); because IDs generally increase as titles are added, that order may roughly correlate with release recency, but it is not a guaranteed sort by release year. The ratings file does not include `startYear`.
- Do not hold a database transaction open during network download or decompression. Validate the complete snapshot and stage selected changes first, then apply all batches in one database transaction so a failed batch rolls back the entire refresh.
- Use a fixed official endpoint, bounded timeouts, cancellation, and safe retry behavior. Do not accept an arbitrary download URL.
- Preserve the existing shared OMDb request budget boundaries; this IMDb dataset refresh is not an OMDb request.
- Updating `imdb_votes` already invalidates recommendation vote weights through a database trigger. Treat the resulting dirty state as an expected derived-data side effect; do not write normalized weights directly.

## Acceptance Criteria

- A successful refresh changes ratings and vote counts only for matching, existing rows whose stored year is in the selected two-year window; unchanged and out-of-window rows remain untouched. Existing rows absent from the ratings snapshot retain their current values and are counted separately.
- The update path preserves IMDb identity, title metadata, media type, metadata/enrichment status, award links, and all user-owned data. It never inserts titles.
- The ratings/votes update is atomic. Download, decompression, or validation failures are visible in job status and do not change title rows; malformed rows fail the snapshot rather than being silently skipped.
- An administrator can start a refresh manually and inspect its outcome. The scheduler enqueues one run each Wednesday at 03:00 `Europe/Sofia`; after downtime it enqueues at most the latest missed slot. At most one refresh may be queued or running. No manual-run cooldown is required.
- If a selected row's year or rating/vote values change after prefetch, the refresh skips it rather than applying a stale snapshot value, and reports it as a concurrent conflict.
- Job history exposes dataset-processing, database-apply, finalization, and total elapsed times, dataset byte counts, and useful row counts (scanned, eligible, matched, changed, unchanged, absent from snapshot, concurrent conflicts, and invalid on failure). Streaming-stage durations are labeled according to their actual measurement boundaries.
- Runtime and resource use are measured on a full snapshot. Around ten minutes is acceptable for the initial weekly run; optimize further only where measurements justify it.
- Focused .NET unit and PostgreSQL integration tests pass through the repository runner.

## Verification

- After Phases 1-3 and their diagnostics are complete, run `python -B scripts/run_tests.py server-unit --filter "FullyQualifiedName~ImdbRatingRefresh|FullyQualifiedName~ImdbRatingSnapshotParser"` and `python -B scripts/run_tests.py server-integration --filter "FullyQualifiedName~ImdbRatingRefresh|FullyQualifiedName~ImdbTitleDatasetImporter|FullyQualifiedName~BackgroundJobSchedulerTests"` to include the parser, refresh, scheduler, API, and existing importer tests.
- Integration tests require Docker. If the admin UI changes, obtain approval before running the web test suite or browser checks. Ask before running the full local suite.

## Deferred Follow-Up

- Consider a configurable schedule for older years, such as refreshing them monthly, after the two-year Wednesday weekly path has operational measurements.
- If adding filters such as minimum vote count or minimum rating later, decide what they do: update only matching titles already in `imdb_titles`, add qualifying titles that are not there yet, or both. Adding titles also requires IMDb's `title.basics.tsv.gz` for the title, year, and type; `title.ratings.tsv.gz` contains only the IMDb ID, rating, and vote count.
## Relevant References

- [Persistence behavior](../DATA_BEHAVIOR.md), [background jobs and operations](../API_OPERATIONS_AND_JOBS.md), and [testing guide](../TESTING.md).
- [Current IMDb dataset importer](../../../server/src/MediaDock.Infrastructure/Metadata/ImdbTitleDatasetImporter.cs) and [importer integration tests](../../../server/tests/MediaDock.IntegrationTests/ImdbTitleDatasetImporterTests.cs).
- [Existing rating filters](../../../scripts/filter_title_ratings.py) and [type/year join](../../../scripts/filter_title_ratings_by_type.py); these are preprocessing tools, not a scheduled database refresh.