# Integration Test Performance

## December 17 Follow-up

Persistence and personal ratings scenarios now run in independent xUnit
classes without changing their databases, assertions, or migration paths.
Personal ratings delete, list, and enrichment scenarios reuse one API host
per scenario with separate client identities and cookies. Import keeps
separate hosts because sharing them also shares the rate limiter and changed
an expected successful response to HTTP 429.

Three local full runs passed 254/254 in 54.2, 51.9, and 58.9 seconds
(54.2 s median versus 56.5 s previously). The ranges overlap, so this is not
a confirmed speedup. TRX intervals were 47.5, 44.3, and 51.1 seconds; in each
run `RecoveryPilotApiTests.FixtureJobProposalSurvivesReloadAndRequiresManualConfirmation`
finished last.

The [deployment gate](../../../deploy/test.sh) now overlaps the web and .NET
checks, waits for both even on failure, and builds the API validation image
only if both pass. It reuses npm and NuGet download caches, not installed web
dependencies, build outputs, or test results. Builds, restores and all
validation steps still run. The separate deployment lock is unchanged.

Deployment-host timings remain unverified: the journal needs interactive
sudo access, and no deployment was started. From the existing SSH session,
use `sudo journalctl -u mediadock-next-deploy.service --no-pager -n 900` to
compare recent `staging-gate` and `dotnet-integration` durations by commit.
Compare several deployments with similar host load, marking the first run
with cold dependency caches separately. Sum neither the overlapping web
and .NET step durations nor individual integration test durations.

## Follow-up Results

On 2026-12-16, the background job execution scenarios were split into eight
independent xUnit classes, sharing their existing test support. Every scenario
still creates its own cloned database; no global parallelism or collection
settings were changed. IMDb staging directories are unique to the database or
explicitly unique per test. Hosted dispatchers and assertions remain in place.
The TRX scenario names, ignoring their containing class, match the baseline:
254 tests before and after, including all 22 background job cases.

The standard runner was used on Windows with Docker 29.9.1, no restore, warm
caches, and other containers running. Wall-clock values include build and
startup; execution is the TRX start-to-finish interval. These are local
measurements, not deployment-host results:

| Change | Passing tests | Wall-clock | TRX execution |
| --- | ---: | ---: | ---: |
| Baseline | 254/254 | 109.5 s | 84.1 s |
| Split background job classes | 254/254 | 63.1 s | 55.7 s |
| Remove redundant clone migrations | 254/254 | 56.9 s | 49.2 s |
| Final run 1 | 254/254 | 56.5 s | 49.1 s |
| Final run 2 | 254/254 | 55.8 s | 46.2 s |
| Final run 3 | 254/254 | 57.4 s | 49.7 s |

The final wall-clock median is 56.5 s. The previous comparable full reports
finished in about 74 s including build; their TRX execution was 66.3 and
67.0 s. The baseline above was slower, with 25.4 s outside TRX execution versus
7.4-9.6 s in the final runs, so phase differences are not controlled
benchmarks. No flaky tests or resource conflicts appeared in these runs.

At baseline the original background class had 81.5 s summed test duration and
finished at 83.9 s of the TRX timeline. In the final runs its 22 scenarios
finished at 32.5, 32.3, and 39.4 s, respectively, while their summed durations
were 113.7, 115.3, and 140.0 s because tests overlapped under contention.
The final critical classes were `PersonalRatingsApiTests` (27.0 s summed,
ending at 48.9 s), a near tie between it and `PersistenceTests` (both ending
at 46.0 s), and `PersistenceTests` (47.0 s summed, ending at 49.6 s).
Summed individual durations must not be interpreted as wall-clock time.

The 124 redundant parameterless migration calls removed were in ordinary
template-clone scenarios; empty-database, migration, preflight and rollback
tests, including the historical ingestion migration, retain their migrations.
The shared initialization test now exercises the actual shared initialization
task. Infrastructure tests verify concurrent clone isolation, failed setup,
forced cleanup with open connections, and no remaining database sessions.
No Testcontainers containers remained after the final runs.

The approved full local `all` run also passed: 261 server unit, 254 server
integration, 282 web, 7 deploy, and 46 runner tests. Its integration step took
54.8 s as reported by the runner. This local suite is not identical to the
Linux deployment gate and does not establish deployment-host timings.

The 250 ms polling intervals were retained: the real hosted dispatcher has a
two-second processing timer, and its tests are no longer the critical path.
Reducing observation intervals alone has no demonstrated wall-clock benefit and
would increase query traffic; timeouts and integration behavior remain intact.
For further work, profile the current persistence and personal-rating critical
classes using repeated comparable runs, and investigate build/startup variance
before changing concurrency or migration coverage. Do not extrapolate these
local timings to the deployment gate without measuring that environment.

## Implementation Status

The shared PostgreSQL infrastructure is implemented: one loopback-bound container and one migrated template serve isolated cloned databases, while migration and rollback tests use empty databases. The xUnit framework owns container cleanup without placing test classes in a single collection. Focused infrastructure tests cover concurrent initialization and cloning, isolation, empty databases, open connections, and initialization and host setup failures. See the [testing guide](../TESTING.md) for usage.

Local Windows measurements on 2026-12-16 used the same Docker daemon, the standard runner without restore, its isolated build outputs, and unchanged xUnit parallelism. Docker and build caches were not cleared; other containers were running. Times include build and startup, and are not deployment-host measurements:

| Suite | Before | After |
| --- | ---: | ---: |
| EPG import pilot | 19/19, 69.6 s | 19/19, 22.9 s |
| Full server integration | 248/248, 198.0 s | 254/254, 74.0 s |

The six additional integration tests exercise the shared infrastructure. These are single local runs, not a production performance guarantee. The deployment gate was not changed; its timing requires a later approved deployment.

## Historical Findings

On 2026-12-16, deployment commit `d328e65` matched the local checkout. The
systemd journal recorded these sequential validation steps:

| Step | Duration |
| --- | ---: |
| Web dependency installation | 5 s |
| Web lint | 2 s |
| Web tests | 29 s |
| Web build | 13 s |
| .NET unit test step | 32 s |
| .NET integration test step | 448 s |
| API validation image build | 50 s |
| Total | 579 s |

The integration step passed 248 tests and took about 77% of the gate. The
previous three recorded integration steps took 414 s, 437 s, and 395 s. The
unit step passed 261 tests; the test runner reported 3 s for test execution,
so the remainder includes restore, build, and startup overhead. The production
image build immediately following the gate was cached in that deployment.
Times vary with the host and cache state.

The gate covers web lint, tests and build, server unit and PostgreSQL
integration tests, and an API image build. Integration coverage includes
persistence and migrations, ingestion, background jobs, EPG, authentication,
recommendations, provider error handling, and award imports. These protections
should not be removed to improve deployment time.

Source inspection at that commit found 163 static calls to
`PostgreSqlTestContainerBuilder.Create`, 40 calls to
`CatalogApiTestHost.CreateAsync`, 162 parameterless `MigrateAsync` calls,
25 calls targeting a migration, and 66 migration files. These are source
occurrences, not runtime counts; parametrized tests may execute a call several
times, and calls through a helper must not be added as independent starts.
[The container builder](../../../server/tests/MediaDock.IntegrationTests/PostgreSqlTestContainerBuilder.cs)
creates a PostgreSQL 17 container; [the catalog host](../../../server/tests/MediaDock.IntegrationTests/CatalogApiTestHost.cs)
starts one and migrates its database each time it is created.

A local TRX from 2026-12-11 recorded 224 passing integration tests in 169 s.
Some expensive classes by summed individual test time were background jobs
(147 s), ingestion (112 s), recovery (111 s), and EPG import (101 s). Those
individual durations overlap under parallel execution and are not additive
wall-clock times or directly comparable to the deployment host.

The [background job tests](../../../server/tests/MediaDock.IntegrationTests/BackgroundJobExecutionTests.cs)
also contain many 250 ms polling intervals. The
[recovery tests](../../../server/tests/MediaDock.IntegrationTests/RecoveryPilotApiTests.cs)
repeat host setup across provider scenarios, and the
[Gemini prompt tests](../../../server/tests/MediaDock.IntegrationTests/GeminiPromptApiTests.cs)
repeat setup for distinct error cases. These are potential follow-ups, not
evidence that their assertions are redundant. EPG tests for one versus
multiple imports, normalized descriptions, and different channels cover
distinct behaviors. No test removal is recommended without further evidence.

## Original Shared PostgreSQL Proposal

The main hypothesis is that repeated PostgreSQL startup and schema migration
account for much of the integration step. Test it with measurements; neither
the savings nor a sub-five-minute deployment are guaranteed.

Share one PostgreSQL test container across the integration test process and
initialize a fully migrated template database once. Give each ordinary test a
uniquely named database cloned from the template, then dispose its connections
and database. Tests exercising historical migrations, rollback, migration
preconditions, or an initially empty schema need a separate empty database in
the same container, not the current-schema template. Preserve each test's
existing behavior and database-name-dependent scenarios.

The project currently uses xUnit 2.9.3; its fixture lifetime and concurrency
must be designed and verified rather than assuming a native assembly fixture.
Do not put all classes in one serialized collection merely to share a
fixture. Ensure concurrent clones do not leave connections to the template,
database names are unique and quoted safely, pools and background workers
are disposed before cleanup, initialization is concurrency-safe, and failures
do not leak databases or the container. Account for PostgreSQL connection
limits and verify compatibility with the Linux deployment gate, Testcontainers,
and the local runner. Preserve loopback-only exposure.

## Original Implementation And Verification

1. Recheck the current worktree, test code, Docker availability, and timing
   baseline. Map direct container users, host helpers, and migration tests.
2. Implement the shared lifecycle and isolated current-schema and empty
   databases. Start with a coherent pilot such as EPG import tests and add
   focused coverage for concurrent isolation, failures, and cleanup.
3. Run the pilot through `python -B scripts/run_tests.py server-integration`
   with an appropriate `--filter`, then migrate the remaining applicable
   integration tests without reducing coverage. Preserve special migration
   and database-name-dependent cases.
4. Run all affected integration tests using
   `python -B scripts/run_tests.py server-integration`, plus the relevant
   unit suite if shared code changes. Check Docker first and report if it is
   unavailable. Record test counts and elapsed time before and after, using
   comparable environments and noting parallelism and cache conditions.
5. Update [the testing guide](../TESTING.md). Do not alter the deployment gate
   or unrelated tests in this task. After focused verification, ask whether
   to run the full local suite: it includes web checks and is not identical to
   the Linux deployment gate. Production timing requires a later approved
   deployment; do not claim a production improvement before measuring it.

## Original Next Session Prompt

```text
Implement shared PostgreSQL test infrastructure for MediaDock integration
tests. First read docs/ai/plans/integration-test-performance.md, the repository
instructions, docs/ai/README.md, and docs/ai/TESTING.md; inspect the worktree.

Use one shared PostgreSQL container per integration test process where
practical, a schema migrated once and cloned into an isolated database per
ordinary test, and separate empty databases for migration/rollback scenarios.
Design lifecycle and concurrency for xUnit 2.9.3, retaining parallelism and
test isolation. Handle pooled connections, running workers, cleanup on failure,
safe unique database names, and existing database-name-dependent tests. Keep
loopback-only binding and compatibility with the Linux deployment gate.

Pilot a coherent slice, measure it, then migrate all applicable integration
tests and their helpers. Do not remove tests, weaken assertions, change the
deployment gate, or make unrelated optimizations. Add focused regression tests
for isolation, concurrent use, initialization and cleanup. Update testing
documentation. Follow repository test-runner and Docker requirements, run the
full affected integration suite, compare baseline and new timings in the same
environment, and report test counts, residual risks, and any blockers. Ask
before running the optional full local suite, which includes frontend tests.
Do not deploy, commit, stage, or push without explicit authorization.
```