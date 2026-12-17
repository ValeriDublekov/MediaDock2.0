# Technical Follow-Ups

These are unresolved candidates, not approved delivery commitments. Revalidate source-level items against the current code; verify production data and query plans on the host where required.

## Database model

Assessment: [Database model review](DATABASE_MODEL_REVIEW.md), dated 2026-10-19.

| Finding | Tracked next step | Status |
| --- | --- | --- |
| `titles` and `imdb_titles` overlap | Apply metadata ownership, source-owned transfer, and `RemoveLegacyTitleIdentity` through the staged migration process; inspect fallback/favorite counts and preserve a validated backup. | Source and tests complete; deployment pending |
| Oscar film identity is duplicated | Audit and resolve non-null source-ID mismatches in staging, then apply the source-owned migration chain; preflights abort on mismatches. | Source and tests complete; deployment pending |
| Search and array-filter indexes are unmeasured | Collect representative query plans; consider indexes only if measurements justify their read and write costs. | Measurement pending |

## Source refactoring

Revalidate these candidates against the current source before scheduling work.

| Candidate follow-up | Status |
| --- | --- |
| Add focused Golden Globes resolver coverage before considering extraction from `MetadataResolver`. | Candidate |
| Review the [source complexity and file-size backlog](plans/source-complexity-refactoring.md); split only where responsibility and behavior boundaries are clear. | Candidate |

## IMDb dataset workflows

- The manual dataset import is implemented, but its catalog-aware full-snapshot dry run remains pending until a development database is approved; manual UI verification is also pending. A staging-only scan on 2026-12-04 did not compare against a catalog and is not a would-insert preview. Country counts remain deferred because the datasets do not provide production country.
- Consider refreshing older years on a configurable schedule after operational measurements of the weekly ratings refresh. Decide separately whether future rating/vote filters only update known titles or also add titles; new titles require the basics dataset as well as ratings.
- Review IMDb's [non-commercial dataset terms](https://data.imdb.com/non-commercial-datasets/) before deployment or broader access; repository functionality does not establish redistribution or commercial-use rights.