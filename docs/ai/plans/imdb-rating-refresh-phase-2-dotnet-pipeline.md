# IMDb Rating Refresh: Phase 2

## Goal

Implement the update-only pipeline in .NET with a reusable boundary between dataset acquisition, parsing, row selection, and persistence.

## Tasks

1. Add a typed refresh service that downloads from the fixed IMDb dataset endpoint with cancellation, bounded timeouts, and safe retry behavior. Stream/decompress the response rather than storing the full uncompressed dataset in a background-job payload.
2. Parse the tab-separated rating rows with invariant numeric handling and explicit header/row validation. Treat malformed rows and duplicate IDs as snapshot failures; do not skip them and commit the remaining rows. Keep memory bounded and stage only selected matches, or use another all-or-nothing approach justified by Phase 1 measurements.
3. Implement an initial `ExistingTitlesByYear` selection policy for the current and previous `Europe/Sofia` calendar years, capturing the year once at run start. Keep the policy separate from parsing and persistence so a later minimum-votes/minimum-rating policy can be added without changing download mechanics.
4. Prefetch the matching canonical IDs and existing rating/vote values before processing. Use an in-memory lookup or sorted merge based on measured candidate volume; do not query PostgreSQL once per dataset row.
5. Apply changed values in set-based or bounded batches inside one database transaction. Do not insert titles, update non-rating metadata, or hold a transaction during network/decompression work. Validate the complete snapshot, including the gzip trailer, before opening the transaction; any failed batch must roll back all changes. At apply time, require the row's year to remain in the selected window and its rating/vote values to match the prefetched values. Skip and count rows that no longer match as concurrent conflicts; never retry them with stale snapshot data.
6. Preserve current import behavior and contracts for the existing uploaded TSV path. Reuse its persistence logic only where semantics match; do not make manual seed imports update-only by accident.
7. Leave existing rating/vote values untouched when a selected canonical ID is absent from the snapshot, and report those IDs separately. Verify that vote-count changes rely on the existing recommendation-weight invalidation trigger rather than directly modifying derived weights.
8. Add unit coverage for parsing, selection, ID matching, absent, unchanged, and conflicting rows, plus PostgreSQL integration coverage for atomic updates, metadata preservation, and trigger behavior. Add failure coverage proving invalid input or a failed batch leaves no partial refresh.

## Checks

- Add and maintain the focused test coverage below, but defer running the consolidated feature suites until Phase 3 and its diagnostics are complete; then use the commands in the parent plan. Integration tests require Docker.
- Cover current-year and previous-year rows, older and null-year rows, IDs absent from the dataset, rating/vote changes, unchanged and concurrently changed values, malformed rows, and preservation of title, media type, enrichment status, and relationships.
- Assert result counts with deterministic fixtures and record full-snapshot processing, database-apply, and total timings in refresh results; a separate Phase 1 dry run is not required.

## Local Baseline

On 2026-11-11, a Release .NET process downloaded and processed the full official snapshot against a disposable PostgreSQL 17 container with 1,000 synthetic current-year candidates. It scanned 1,731,223 rows (8,747,316 compressed and 30,249,130 decompressed bytes), matched and updated 881 candidates, and counted 119 absent. Database prefetch took 151 ms, combined acquisition and processing 1,217 ms, database apply 117 ms, and the service total 1,486 ms; peak process working set was 167,370,752 bytes. The candidates' years and values were synthetic; these figures are not a production workload or a guarantee of download speed, memory use, or execution time on the host.

`ProcessingMilliseconds` includes HTTP headers, download, decompression, parsing, and retry delays, but excludes database prefetch. `TotalMilliseconds` covers the refresh service from its start through database apply, not background-job finalization. Finalization timing and end-to-end job reporting remain Phase 3 work.

## Exit Criteria

- The pipeline performs an update-only refresh for the selected year window and does not depend on Python.
- Database work is batched and measured; no per-row query is issued for the full ratings dataset.
- A failed download, decompression, validation, parse, or database batch leaves no partial refresh.
- Existing manual dataset-import tests and contracts continue to pass, along with the new focused tests.