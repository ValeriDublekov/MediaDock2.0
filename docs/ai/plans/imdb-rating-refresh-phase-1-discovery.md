# IMDb Rating Refresh: Phase 1

## Goal

Measure the official dataset and test the proposed current-year plus previous-year selection without changing the database.

## Tasks

1. Use a full local copy of the official `title.ratings.tsv.gz` as diagnostic input. Obtaining the file is a prerequisite, not a Phase 1 deliverable. A short sample can validate headers and row shape, but cannot establish full row counts, ID ordering, matching results, or performance. Note source or freshness information only when it is available; do not assume the file has a snapshot date.
2. Verify gzip integrity, TSV structure, `tconst` ordering, and the fields available in the ratings file. Confirm that year must come from the canonical database for this refresh.
3. Build a non-mutating .NET diagnostic path or temporary harness that selects existing database IDs for the current and previous `Europe/Sofia` calendar years, then measures decompression/parse-match wall time and database-read/prefetch time. Do not report this as including download time; the production download path is implemented and measured in Phase 2. Python can assist with inspection but must not become a production prerequisite.
4. Record counts for selected IDs, matching dataset rows, changed versus unchanged values, selected database IDs absent from the snapshot, null/out-of-window years, malformed rows, and peak memory or other practical resource measurements.
5. Measure how well sorted `tconst` values correlate with the selected years using canonical ID/year pairs, and whether sorted-ID matching or a year checkpoint materially improves on a full scan. Treat the correlation as a heuristic, not a year boundary: the ratings file has no year, and title IDs generally reflect when titles were added rather than a guaranteed release-year sequence. Any checkpoint must be proven complete for the snapshot; an early-stop parser must still consume the rest of the gzip stream to validate it.

## Checks

- The diagnostic performs no database writes; verify representative rows before and after the run.
- Compare candidate matching strategies with a complete scan of the same snapshot. Treat any mismatch as a failed optimization hypothesis.
- Confirm that a snapshot with an invalid gzip trailer, missing required columns, or malformed row shape is reported as failed, not partially accepted.

## Exit Criteria

- Dataset schema and sort order are documented; source freshness is recorded only if explicitly available.
- A complete non-mutating run produces byte counts, clearly defined elapsed timings, resource measurements, and row counts.
- The team can choose a safe initial parser/database strategy from measured results. Use the full sequential scan unless an alternative is materially faster and demonstrably complete; record the limits of any ID/year heuristic.
- Record the processing baseline for later comparison. Assess end-to-end runtime, including download, after the Phase 2 acquisition path exists; around ten minutes remains acceptable for the initial weekly job.