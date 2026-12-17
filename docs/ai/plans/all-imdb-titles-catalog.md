# All IMDb Titles Catalog: Remaining Work

## Current State

The canonical catalog, personal-state projection and writes, and browse/details UI are implemented. Their current contracts are in [catalogs and awards](../API_CATALOGS_AND_AWARDS.md), [identity and personal data](../API_IDENTITY_AND_PERSONAL_DATA.md), and [data contracts](../DATA_CONTRACTS.md).

The shared catalog already has a synchronous forced OMDb refresh and details-view control. It uses the shared catalog access policy, not the administrator-only background-job contract originally proposed here. See the [current API contract](../API_CATALOGS_AND_AWARDS.md) and revalidate the source before changing it.

## Deferred Scope

- Add administrator-authorized candidate search, exact-ID lookup, and add operations for shared metadata, with UI and tests. Adding must not create a personal favorite, ignored row, or rating. Preserve the existing owner-scoped `/api/imdb-titles/manual-*` workflow.
- Decide whether the existing synchronous refresh is sufficient or should become the proposed administrator-only background job. A job would need an explicit API/access decision, per-ID active-job deduplication and migration, provider outcome handling, and UI status/polling. Do not silently change the current access policy or response contract.
- For any refresh change, retain exact-ID cache bypass, shared provider budgets, returned-ID validation, and non-destructive merging when provider fields are absent. Test authorization, cache behavior, failures, duplicate requests, and preservation of stored fields.
- Keep canonical IMDb identity and owner-scoped personal state; do not widen movie/series-only recommendation eligibility or change source-specific matching and network boundaries.

## Verification Gap

The 2026-11-05 checkpoint recorded focused catalog tests before admin UI was removed, not after. It also recorded an unsuccessful browser mount; desktop/mobile visual verification remained open. Revalidate the current tree and run relevant server integration tests with Docker through the [repository runner](../TESTING.md); obtain approval before frontend tests or browser checks. Test any new admin operations and their UI as part of the future change.