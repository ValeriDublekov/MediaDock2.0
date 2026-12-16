# Development and Test Strategy

This guide covers testing for the standalone application in this repository. See the [AI documentation index](README.md), [development tools](DEVELOPMENT_TOOLS.md), [architecture](ARCHITECTURE.md), and [local runbook](../../README.md).

## Prerequisites

Use the repository's required runner for every test: `python -B scripts/run_tests.py <suite>`. Direct `dotnet test`, Vitest, or `unittest` invocation bypasses the repository's failure-summary and artifact handling.

- .NET 10 SDK for the server solution and its `net10.0` projects.
- Node.js and npm for the React/Vite project; `npm ci` uses the committed [package lock](../../web/package-lock.json).
- Docker Engine for integration tests. Testcontainers starts disposable PostgreSQL 17 containers; no existing database or Compose stack is needed.

Unit, web, deploy-control, and runner tests need no Docker, PostgreSQL, RSS sources, or OMDb credentials.

## Compact Test Runner

Run from the repository root. The runner supports `server-unit`, `server-integration`, `web`, `deploy`, `runner`, and `all` (`all` runs each suite). .NET restore is skipped unless `--restore` is supplied.

```powershell
python -B scripts/run_tests.py all
python -B scripts/run_tests.py server-unit --filter "Category=Parsing"
python -B scripts/run_tests.py server-integration --filter "Category=Api"
python -B scripts/run_tests.py web --filter CatalogView
python -B scripts/run_tests.py deploy
python -B scripts/run_tests.py runner
```

`--filter` applies to one suite: VSTest expression for .NET, a Vitest file-path filter for web, or Python unittest's `-k` pattern for `deploy` and `runner`. Each run captures logs in a unique `.test-tmp/mediadock-tests-*` directory; .NET and web runs also write structured reports. .NET test builds use project-specific output directories under that run directory, leaving normal `bin/Debug` outputs available to a running local API. Use `--artifacts-dir <path>` to select another base directory. The runner prints bounded failure summaries, retains full artifacts, and exits nonzero if any selected suite fails.

## Restore and Build

Run server commands from the repository root. The [solution](../../server/MediaDock.sln) includes the API, Application, Infrastructure, and both test projects.

```powershell
dotnet restore server/MediaDock.sln
dotnet build server/MediaDock.sln --no-restore
```

Run web commands from `web`:

```powershell
npm ci
npm run lint
npm run build
```

The [web package scripts](../../web/package.json) define `lint` as Oxlint and `build` as TypeScript project build followed by Vite build. Run web tests through the standard runner.

The host deployment-control bridge uses only Python's standard library and can
be checked without systemd or Docker:

```powershell
python -B scripts/run_tests.py deploy
```

## .NET Unit Tests

The [unit-test project](../../server/tests/MediaDock.UnitTests/MediaDock.UnitTests.csproj) uses xUnit. Current categories are `Parsing`, `RssTransport`, `Matching`, and `GoldenGlobes`; other tests can be selected by fully qualified test name.

## PostgreSQL Integration Tests

The [integration-test project](../../server/tests/MediaDock.IntegrationTests/MediaDock.IntegrationTests.csproj) uses xUnit categories `Persistence`, `Ingestion`, `Infrastructure`, and `Api`. These tests require Docker and use disposable PostgreSQL containers rather than the Compose database.

Integration tests share a loopback-bound PostgreSQL container per test process. A current-schema template is migrated once, and each ordinary test receives a uniquely named clone. The xUnit test framework disposes the shared container; each test disposes its own database after its contexts, connections, and hosted workers. Pooling is disabled and the container allows up to 300 connections so parallel tests do not accumulate idle pools. Lifecycle regression tests also create separate short-lived containers to exercise initialization and failure cleanup.

Use `await using var database = await SharedPostgreSql.CreateDatabaseAsync("test_name");` for an ordinary database. Its schema is already migrated; do not call `MigrateAsync` again for ordinary setup. For migration, rollback, migration precondition, or initial-schema tests, pass `empty: true` and perform the migrations under test explicitly, even when such a scenario lives in an otherwise ordinary test class. API tests can use `CatalogApiTestHost.CreateAsync`, which owns its cloned database and disposes its host before dropping it. Do not connect to or modify the template from a test.

Independent background-job execution classes run in parallel with separate databases and retain real hosted dispatchers where their behavior is under test. The default IMDb staging path is derived from the database identity; tests specifying a staging path must use a unique directory. Do not group these classes into a serialized collection or increase global parallelism merely to share infrastructure. Infrastructure tests cover concurrent initialization, clone isolation, failures, and cleanup of open connections.

Three local full integration runs on 2026-12-16 passed 254/254 in 55.8-57.4 seconds wall-clock (56.5 seconds median), including build and startup. These figures are environment-dependent and do not represent the deployment gate. See the [performance plan](plans/integration-test-performance.md) for phase timings, TRX execution and remaining critical paths.

```powershell
python -B scripts/run_tests.py server-unit --filter "Category=Parsing"
python -B scripts/run_tests.py server-integration --filter "Category=Api"
python -B scripts/run_tests.py web --filter CatalogView
python -B scripts/run_tests.py deploy
python -B scripts/run_tests.py runner
```

## External Services

Do not test ingestion with live RSS feeds or OMDb. Automated tests use local fixtures, stubbed provider responses, and disposable databases; a manual API scan is an operational action, not a test.
