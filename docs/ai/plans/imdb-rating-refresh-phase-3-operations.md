# IMDb Rating Refresh: Phase 3

## Goal

Expose the same refresh operation to administrators and the scheduler, with observable progress and safe retry/concurrency behavior.

## Tasks

1. Add an administrator-only manual trigger that queues a new `imdb_rating_refresh` background-job type; it must not require uploading a dataset file. Update the EF configuration and migration for the job-type/trigger/input constraints, and add a filtered unique index that permits at most one queued or running refresh. Reuse existing background-job status and event patterns.
2. Schedule the weekly run for Wednesday at 03:00 `Europe/Sofia`. Persist its due-slot checkpoint separately from unrelated schedules, and atomically enqueue the job with its checkpoint so duplicate scheduler ticks cannot enqueue the same slot. After downtime, enqueue at most the latest missed slot rather than replaying every missed week.
3. Prevent a manual trigger from adding a second active refresh. The active-job database constraint must cover both `manual` and `schedule` triggers. Do not add a manual-run cooldown. The existing dispatcher advisory lock serializes execution with other background jobs.
4. Report retrieval timestamp, published freshness metadata when available, actual compressed/decompressed byte counts, row counts, and concise failure details without credentials or unbounded raw dataset content. Report download/decompression/parse as one elapsed dataset-processing stage when they run as a streaming pipeline; also report database-apply, finalization, and total durations. Include concurrent-conflict counts from the update-only pipeline.
5. Include IMDb's required source acknowledgment in the application's existing data-source attribution surface, or add a small visible attribution surface if none exists: "Information courtesy of IMDb (https://www.imdb.com). Used with permission."
6. Surface stage timing and final summary in the existing administrator background-job view. Keep the operation asynchronous so a ten-minute run does not occupy an HTTP request.
7. Retry only bounded transient network failures before persistence; restart the whole download rather than resuming a partial snapshot. If the API stops during a running job, follow the dispatcher's existing interrupted-job failure behavior. The atomic update makes a later manual rerun safe; do not automatically retry an interrupted run. A restart before a due slot is enqueued is handled by the single-slot catch-up rule above.
8. Document how to trigger a manual run, inspect its progress/failure, and verify that the scheduled slot is enabled in the deployed application. Source configuration alone is not deployment evidence.
9. Emit structured server logs correlated with the background-job ID for schedule-checkpoint initialization, pending-slot deferral, successful scheduled enqueue, refresh start, HTTP response and retry attempts, the validated-snapshot/apply boundary, and completion counts, bytes, and timings. Persist the scheduled slot in the enqueue event. Keep dataset content and credentials out of logs; terminal exception logs and the persisted job failure summary must retain enough safe detail to distinguish timeout, network, invalid-snapshot, and database failures.

## Checks

- After all three phases and the diagnostic logging are complete, run the focused server commands in the parent plan and ensure the filter includes the new scheduler, handler, and API tests.
- Cover admin authorization, manual enqueue, schedule/timezone and missed-slot behavior, duplicate enqueue prevention, absence of a manual cooldown, job-stage timing, concurrent-conflict reporting, cancellation, bounded network retry, interrupted-job failure, and successful completion summaries.
- If the administrator UI changes, request approval before running `python -B scripts/run_tests.py web --filter <focused-file>` or any browser-driven check.

## Exit Criteria

- Administrators can start and monitor a refresh, and the scheduler queues it every Wednesday at 03:00 `Europe/Sofia`, with durable slot tracking and bounded catch-up after downtime.
- The admin view exposes stage and total durations plus actionable counts and failure status.
- Manual and scheduled triggers share one implementation, cannot have multiple active refresh jobs, and follow the documented retry/restart policy.
- The required IMDb source acknowledgment is visible in the application.
- Focused required tests pass. Deployment configuration and the first production run are verified separately by an operator.