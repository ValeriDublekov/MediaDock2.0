# Recommendation Algorithm Selection

## Status and Goal

Proposed implementation plan, not an approved change to runtime behavior. Add a user-selectable recommendation algorithm for movies and series while retaining the existing algorithm as the default and rollback path. Evaluate whether the alternative is better; a different ranking alone does not establish improved quality.

Keep this as one master plan. Create phase detail files only when implementation needs independently maintained tasks or exit criteria; do not create an execution progress file for this planning-only task.

## Current Behavior and Local Hypothesis

The authoritative decision owners are [MovieRecommendationsApiService.cs](../../../server/src/MediaDock.Api/Recommendations/MovieRecommendationsApiService.cs) for eligibility, input loading, ordering, and watched writes, and [MovieRecommendationScorer.cs](../../../server/src/MediaDock.Application/Recommendations/MovieRecommendationScorer.cs) for scoring. The [engine reference](../MOVIE_RECOMMENDATION_ENGINE.md) describes the current formulas.

- Current candidates require enriched, titled canonical IMDb movie/series metadata, an IMDb rating, and a qualifying Oscar/Golden Globes nomination. Personalization adjusts award-category points using the active user's ratings.
- Requests require three coefficients totaling one. Movie popularity weights are persisted; series weights are computed at request time. Results sort by score descending and IMDb ID ascending before paging.
- Ratings are excluded by default, ignored titles are always excluded, and favorite exclusion is implemented through `ImdbFavoriteMovies`. Verify that mapping and the watchlist/download distinctions against current fixtures before extracting the query; do not change them incidentally.
- [ImdbTitle.cs](../../../server/src/MediaDock.Infrastructure/Persistence/Entities/ImdbTitle.cs) has genres, director text, and countries, but no structured cast, embeddings, or person identities.
- [RecommendationsView.tsx](../../../web/src/features/recommendations/RecommendationsView.tsx) keeps filters and coefficients in component/request state. No algorithm selector or server-side personal algorithm preference exists.

**Falsifiable hypothesis:** a content profile learned from high and low personal ratings will rank unseen titles more usefully than award-category personalization for users with sufficient metadata-backed ratings. The cheapest discriminating check is a deterministic fixture where two otherwise equivalent candidates differ only in affinity to positively/negatively rated genres; the alternative must separate them while the legacy scorer remains unchanged. A held-out evaluation must then test usefulness on real available data.

## Recommendation Experiments

These are design options, not runtime behavior or additional commitments for the first release. Keep the original Awards & Ratings selectable and unchanged by default. Compare one change at a time.

### Movie selection and feedback

The reported movie preference has two distinct thresholds. Neither should become a global default for other users or be assumed to apply to series.

| Signal | Interpretation | Proposed use |
| --- | --- | --- |
| Public IMDb rating before viewing | The viewer usually skips movies below a chosen minimum. No fixed minimum was specified. | Offer an optional inclusive filter on the raw IMDb rating before ranking and paging, independent of the algorithm. Keep it off for legacy requests. Never infer an IMDb minimum of 7 from personal ratings. |
| Personal rating of 7 | Usually liked. | Positive evidence, even when the viewer's average is higher than 7. |
| Personal rating of 8 to 10 | Stronger positive evidence. | Rank stronger matches higher without treating 7 as a failure. |
| Personal rating of 1 to 6 | Negative evidence; the viewer may not have finished the movie. | Learn from these examples. Do not infer completion, change watched exclusions or record an abandonment event from a rating alone. |
| No personal rating | Unknown, possibly never considered because of the IMDb minimum. | Do not train as a dislike. |

Apply the IMDb minimum to candidates, not to the viewer's training history. A previously rated movie remains informative even if its public rating now falls below the filter. Do not silently relax the minimum when the result set is empty.

The mean-centered profile below can reverse the intended signal: with a personal mean of 8, a liked 7 contributes negatively. Compare it with a separate threshold-aware profile. One simple experiment uses signal strengths of -1 for 1-6, +1 for 7, +2 for 8 and +3 for 9-10. Test the sign at 6 and 7 regardless of the user's mean. These strengths are hypotheses, not a claim that every low rating means the same thing.

### Switchable strategies

Start with the existing baseline and Personal Taste. The next two independent options to try are Similar to My Favorites and Hidden Gems. Keep later experiments separately selectable rather than changing a released scorer in place.

| Strategy | Question and experiment |
| --- | --- |
| Awards & Ratings V2 | Can we reduce popularity bias and preserve award differences above the current cap? Test a media-specific empirical Bayesian prior, rolling vote windows, popularity percentiles and gradual award saturation. Compare separate movie/series rating means and category confidence `n / (n + 10)` instead of a hard three-title cutoff. For series, discount repeated nominations across years. |
| Personal Taste | Which features predict enjoyment? Start with the genre/director profile below. Compare threshold-aware feedback, confidence per feature, genre pairs, country, decade and runtime separately. A preference for sci-fi mysteries need not imply a preference for sci-fi comedies. |
| Similar to My Favorites | Which rated titles resemble this candidate? Use content-based nearest neighbors across genres, director, year, country, runtime and optionally plot. Weight by similarity, include disliked neighbors and explain the strongest matches. This preserves distinct clusters of taste. |
| Hidden Gems | Which less-known titles still look reliable? Try 45% Bayesian quality, 35% taste and 20% relative obscurity within the period. Reduce the obscurity bonus when votes are too sparse. |
| Predicted Personal Rating | How would the viewer rate it? Start with regularized regression predicting personal rating minus IMDb rating, then add the predicted difference back to IMDb. Compare with directly estimating the probability of a personal rating of at least 7. Test more complex models only if enough history supports them. |
| Semantic Match | Which stories share themes beyond genre labels? Compare local plot TF-IDF similarity with local sentence embeddings later. Missing plots are not negative evidence. |
| Series Quality & Consistency | Is quality sustained across seasons? Combine series taste and overall quality with episode averages, season variation and ending quality only after obtaining episode data. Keep completion status and time commitment as separate filters. |
| Hybrid Ensemble | Which titles rank well across independent strategies? Try weighted reciprocal rank fusion, summing `weight / (k + rank)` across lists rather than equating incompatible scores. |

### Independent controls and evaluation

- **Candidate pool:** keep award nominees for the first comparison. Later compare winners, all eligible enriched IMDb titles and titles without qualifying nominations. Setting award weight to zero does not expand the current pool. Keep the optional IMDb minimum independent of pool and strategy.
- **Discovery:** optionally rerank for diversity using maximal marginal relevance, balancing relevance against similarity to already selected titles. Compare off, low, balanced and high diversity on the same ranked pool before paging. A separate discovery experiment could mix 12 close matches, 5 adjacent interests and 3 surprises per 20 results.
- **Movie outcomes:** alongside the [evaluation protocol](#evaluation-different-versus-better), report Recall@20 for personal ratings of 7+ and retain 8+ as a stronger preference metric. Define Regret@10 as the fraction of judged top-ten recommendations rated 6 or below. Report judged counts and coverage; no judgments means unavailable, not zero regret. This is not an abandonment rate. Track mean absolute error only for models predicting ratings.
- **Selection bias:** hold the IMDb minimum fixed across algorithms and count only eligible held-out titles for recall. Report how many were filtered out. History concentrated above the viewer's usual minimum cannot establish how much they would enjoy movies below it. Test filter-off, exactly-at-minimum and just-below-minimum cases independently of personal ratings.

## Recommended Scope

1. Name the unchanged current implementation `awards-v1` (UI: `Awards & ratings`). Add `content-profile-v1` (UI: `Personal taste`). Both support movie and series requests.
2. Initially use exactly the same eligible candidates, owner exclusions, year/genre filters, and watched/favorite actions for both. This isolates the ranking change and avoids hiding a candidate-policy change inside algorithm selection.
3. Use only locally stored metadata and the active user's ratings. No Gemini/LLM calls, external embeddings, cross-user collaborative filtering, paid service, new ingestion, or production-data mutation for evaluation.
4. Preserve old clients: missing `algorithm` selects `awards-v1`; its required coefficients, score values, validation, sorting, and response fields remain unchanged.
5. Keep algorithm choice in view/request state, independently for movie and series views. Reopening starts with the existing default. Account-synchronized preferences and a database migration are out of scope for the first release.
6. Treat expansion to all locally known enriched movie/series titles as a separate, optional candidate-scope feature after the ranking comparison. It requires explicit approval and consistent changes to read and action eligibility.

Content-based ranking fits the existing data and single-user boundary. Collaborative filtering needs sufficient overlapping users; semantic embeddings need a separate model, lifecycle, and data-processing decision. Neither is necessary to test this hypothesis.

## Alternative Scoring Proposal

All constants below are initial versioned proposals, to be frozen after evaluation and before rollout. Do not silently tune `content-profile-v1` after release; behavior changes require a new version or explicit versioned configuration.

### Feature and Taste Profile

- Train only on the active user's rated canonical titles of the requested media type with usable metadata. Do not borrow movie tastes for series or use other users' history.
- Build separate sparse feature vectors for genres and directors. Normalize genre names case-insensitively. Split director text on the provider's established delimiter, trim and case-fold names, ignore empty/`N/A` values, and deduplicate. Treat name matching as a heuristic, not person identity. Confirm parsing against nearby metadata fixtures before implementation.
- Normalize each nonempty feature vector to unit length so titles with many labels do not dominate. Use no plot text, countries, actors, or recency weighting in v1; they can be evaluated separately later.
- Let the centered rating signal be `(rating - userMean) / 9`, where `userMean` uses the training ratings of this media type. For each feature family, sum title vectors multiplied by that signal. Positive and negative ratings therefore push the profile in opposite directions.
- For a candidate with that feature family, compute cosine similarity against the signed profile and map `[-1, 1]` to `[0, 10]` as `5 * (1 + similarity)`. A zero-length profile, absent family, or no feature overlap gives neutral affinity `5`, never `NaN` or an implicit dislike.
- Combine genre affinity at `0.8` and director affinity at `0.2`. Missing information stays neutral rather than reallocating weight and inflating a sparse match. Explanations include actual matching features and their positive/negative contributions; do not expose another user's titles or claim a missing signal was evidence.

### Confidence and Final Score

Use the existing Bayesian rating formula and configured prior as `quality`, in `0..10`. Do not reuse stale persisted movie popularity weights in this algorithm: popularity and award points are not direct score terms.

Let `usableCount` be the number of training titles contributing at least one usable feature, and `confidence = min(1, usableCount / 20)`. If the centered profile has no nonzero genre or director signal, set confidence to zero even with many ratings. The initial score is:

```text
personalWeight = 0.70 * confidence
finalScore = personalWeight * contentAffinity + (1 - personalWeight) * quality
```

This smoothly falls back to Bayesian quality for no history, missing enrichment, or uniform ratings. Return `profileRatingCount`, `confidence`, and a stable fallback reason such as `no-history`, `insufficient-metadata`, or `no-preference-signal`; do not silently report that `awards-v1` ran instead. Popularity still informs Bayesian confidence through raw votes, but does not receive a separate popularity bonus.

Sort by the unrounded final score descending, then IMDb ID ascending. Round only for display. Do not add random exploration or diversity reranking to v1: stable pagination and attribution are more important for the initial comparison.

## Impact Map and Contracts

| Boundary | Decision owner and direct consumers | Planned change |
| --- | --- | --- |
| Algorithm scoring | Application recommendation scorer; API orchestration | Keep the legacy scorer intact; add a pure content-profile scorer and a small explicit algorithm dispatcher. Avoid a plugin framework for two implementations. |
| Inputs and eligibility | API `GetEligibleCandidatesQuery`, personal ratings, canonical metadata, award readers | Extract shared eligibility only as needed; load rated-title genre/director metadata for the active owner and requested type. Do not change import, ingestion, or canonical ownership. |
| Request validation | [RecommendationContracts.cs](../../../server/src/MediaDock.Api/Recommendations/RecommendationContracts.cs), [MovieRecommendationsEndpoints.cs](../../../server/src/MediaDock.Api/Recommendations/MovieRecommendationsEndpoints.cs) | Add optional allowlisted `algorithm`; unknown IDs return the normal validation error. Move coefficient-required validation to the algorithm boundary rather than unconditional attributes. |
| Response and browser client | Recommendation contracts, [types.ts](../../../web/src/api/types.ts), [client.ts](../../../web/src/api/client.ts) | Preserve legacy responses; add algorithm identity/version and typed algorithm-specific explanations without pretending content affinity is award points. |
| Browse and actions | Recommendation view; watched endpoint; [FavoriteApiService.cs](../../../server/src/MediaDock.Api/Favorites/FavoriteApiService.cs); ignored-title controls | Add selector and algorithm-specific breakdown; preserve owner checks, anti-forgery, favorite provenance, watched validation, and exclusions. Do not accept client scores as eligibility proof. |
| Administration | Existing recommendation settings view, settings API, vote recalculation | No new global setting or migration for v1. Existing award/popularity settings still apply only where used; Bayesian prior affects both algorithms. |
| Verification | [MovieRecommendationScorerTests.cs](../../../server/tests/MediaDock.UnitTests/MovieRecommendationScorerTests.cs), [MovieRecommendationsApiTests.cs](../../../server/tests/MediaDock.IntegrationTests/MovieRecommendationsApiTests.cs), [RecommendationViews.test.tsx](../../../web/src/features/recommendations/RecommendationViews.test.tsx) | Extend existing tests for compatibility, dispatch, owner isolation, explanations, and selector behavior. |

### API Details

- Keep `GET /api/recommendations` and the existing page envelope. Add `algorithm=awards-v1|content-profile-v1`.
- Legacy requests still require all three legacy weights. Content requests omit them; reject supplied legacy weights for the content algorithm with a field validation error rather than silently ignoring controls. No editable content weights in the first release.
- Preserve every legacy item field and meaning for `awards-v1`; additive metadata identifies the effective algorithm. For explicit content requests, return the common title fields and `finalScore` plus a discriminated `scoring` object containing quality, feature affinities, confidence, effective weights, profile count, fallback reason, and bounded explanation features. Legacy-only coefficient/award-component fields are not fabricated for content items. Model this as a TypeScript discriminated union, with client normalization of older responses lacking an algorithm tag to `awards-v1`.
- Return effective algorithm/fallback metadata even for empty pages using additive recommendation-specific page metadata; do not change shared page contracts for unrelated catalogs. Keep existing year-bound semantics and genre endpoint behavior.
- Shared candidate scope means watched actions need no algorithm-specific request field in v1. Recheck that a content result can be added to watchlist, ignored, or marked watched and disappears under the same rules as a legacy result.
- Retain the current consistent read transaction. Load bounded explanation data, avoid per-candidate database calls, propagate cancellation, and log algorithm/version plus existing stage timings without personal rating histories.

### UI Details

- Add one labeled select next to recommendation filters, shared by the movie and series view implementation. Changing it resets page to one, preserves filters, and cancels/ignores stale requests.
- Show the three existing sliders only for `Awards & ratings`. Keep their draft values when switching algorithms within the view, but never send them for `Personal taste`.
- Render the appropriate score breakdown and existing loading/error/empty states. Use compact status only when history/metadata makes personalization unavailable; do not add a tutorial or promotional copy.
- Keep metadata dialogs, award display, watchlist, ignore, and watched controls working. The browser never rescales or reorders server results. Check keyboard access and desktop/mobile layout after approval for UI checks.

## Evaluation: Different Versus Better

Plan an offline, read-only comparison before broad release. Store generated reports and de-identified fixtures under repository-root `.test-tmp/`; do not commit personal histories. Do not claim a production benchmark from historical local timings.

1. Use the same candidate pool, media type, filters, and exclusions for both algorithms. Compare the default legacy weights (`0.50/0.25/0.25`) and record any additional manually chosen baseline separately.
2. Split eligible personal ratings into training/validation/test data. Prefer chronological splits where history permits; tied date-only ratings stay in one partition. Small histories use a documented deterministic split or are reported as unevaluable, not as evidence of improvement.
3. Hide validation/test ratings from every training input: the content profile, legacy global/category taste averages, and watched exclusions. Holdout titles must be eligible to reappear as candidates. Tune constants on validation only and report final test results once.
4. Report NDCG@10 with relevance derived from held-out scores, Recall@20 for held-out ratings of at least `8`, and the number of evaluable users/titles per media type. Denominators include only held-out titles eligible under the common scope. Unrated candidates are unjudged, not proven dislikes; disclose that offline metrics are a biased proxy for discovery quality.
5. Report top-20 overlap, genre coverage, average raw vote count, and candidate coverage alongside relevance. A lower overlap proves difference only, not superiority. Include Bayesian-quality-only as a sanity baseline for low-confidence profiles.
6. Record missing-metadata rates, neutral/fallback frequency, and empty/no-history outcomes. With current metadata, recommend more enrichment only as a separate approved task, not a hidden network call during scoring.
7. Measure p50/p95 request time, query count, allocations or peak memory where practical, and cancellation behavior on representative movie/series catalogs. Initial performance budget: no more than twice measured legacy p95 on the same environment and scope; investigate any regression before rollout. Do not add caches, indexes, or candidate truncation without evidence.
8. Perform a manual side-by-side relevance review with the user after permission for browser checks. Avoid adding impression/click tracking or an A/B testing subsystem in this release.

Proposed quality gate: at least `5%` relative NDCG@10 improvement and no more than `5%` relative Recall@20 regression on evaluable test data, reported separately for movies and series. Zero baseline metrics or small samples require absolute values and an explicit inconclusive result, not a percentage claim. The user must approve these thresholds before implementation acceptance. If evidence is weak or mixed, keep the alternative labeled experimental and opt-in; do not replace the default.

Temporal splits prevent rating leakage, not historical metadata leakage: the current canonical catalog has present-day ratings/votes/awards rather than snapshots. Record this limitation for both engines.

## Delivery Sequence

| Phase | Coherent slice and checks | Exit criterion |
| --- | --- | --- |
| 1: Compatibility boundary | Add `awards-v1` dispatch, conditional validation, additive identity metadata, and regression fixtures without introducing content ranking. Run focused server unit/API checks. | Omitted and explicit legacy IDs return identical order, numeric scores, filters, pagination, and action behavior; unknown IDs fail cleanly. |
| 2: Alternative engine | Add pure feature/profile/scoring logic, owner-scoped metadata loading, content response DTOs, and matching API fixtures together. Run focused unit and Docker-backed integration checks immediately. | Hand-calculated positive/negative examples, sparse/uniform/no-history fallbacks, owner isolation, and movie/series separation pass; both algorithms use identical eligible IDs before ranking. |
| 3: Selection UI | Add typed client union/normalization, selector, conditional controls, explanations, and regression tests in the existing view test file. Ask before web tests/browser checks. | Switching works without stale results, retains filters and legacy slider values, resets paging, and all existing actions remain usable for both algorithms. |
| 4: Evaluation and release decision | Run the approved read-only evaluation and performance comparison, document limitations/results, update engine/API references, and request the optional full local suite. | Publish an evidence-based experimental/accepted decision; retain `awards-v1` as default unless separately approved otherwise. |

Dependencies: phase 2 depends on phase 1; phase 3 consumes the phase 2 contract; phase 4 assesses the complete slice. Each first substantive implementation patch must be compileable and immediately followed by its narrowest available check, not deferred until the end of a phase.

## Regression Scenarios and Verification

- Preserve legacy coefficient validation, duplicate award collapse, Bayesian fallback, vote freshness behavior, deterministic ties, empty/out-of-range pages, year bounds, and genre filtering.
- Test signed taste: likes, dislikes, mixed/missing metadata, duplicate genre/director tokens, neutral features, same-mean ratings, profile cancellation, and confidence at zero/partial/full support. Scores remain finite in `0..10` and explanations reconcile with effective weights.
- Verify a different user's ratings cannot affect scores or appear in explanations. No caller-supplied owner ID is introduced. Changing active user/media type cannot reuse another profile or stale response.
- Test candidate/action parity for ignored, already-rated, watchlist, download-only, and non-nominated titles under existing policy. With `excludeWatched=false`, document and retain existing self-influence for displayed training titles; offline evaluation must still remove all held-out ratings from training.
- Test selector loading/error/empty states, request payloads, latest-request wins, page resets, legacy response compatibility, and watched/favorite/ignore flows.

Use the [testing guide](../TESTING.md). Planned focused commands, adjusted only to actual test names when implemented:

```powershell
python -B scripts/run_tests.py server-unit --filter "FullyQualifiedName~MovieRecommendationScorerTests|FullyQualifiedName~ContentProfileRecommendationScorerTests|FullyQualifiedName~MovieVoteNormalizerTests"
docker info --format '{{.ServerVersion}}'
python -B scripts/run_tests.py server-integration --filter "FullyQualifiedName~MovieRecommendationsApiTests|FullyQualifiedName~RecommendationSettingsApiTests|FullyQualifiedName~FavoritesApiTests"
python -B scripts/run_tests.py web --filter RecommendationViews.test.tsx
python -B scripts/check_markdown_links.py
```

Check Docker availability and run affected integration tests; report unavailable Docker as a blocker. Ask and wait before web tests or any Playwright/browser UI verification. After focused implementation checks, ask whether to run `python -B scripts/run_tests.py all`; do not run it automatically. Explain that the post-push server deployment gate includes web lint/tests/build, server unit/integration tests, and an API image build; local `all` catches failures earlier but is not identical to that Linux gate.

For this documentation-only task, run only the Markdown link checker. Do not change application code, start services, call providers, apply migrations, stage, commit, or deploy.

## Acceptance and Deferred Decisions

- Two explicitly versioned algorithms can be selected for both media types, and old requests retain old behavior.
- The new algorithm learns from positive and negative personal ratings, provides truthful explanations/fallbacks, and has no external runtime dependency or schema migration.
- Eligibility, owner isolation, actions, and network/access boundaries remain unchanged. Global settings stay administrator-owned; selection is not a global switch.
- Evaluation separates ranking quality from candidate expansion and diversity. Record inconclusive evidence honestly; algorithm selection remains useful even without proof of a universal winner.
- Confirm before implementation: feature/scoring constants, proposed quality/performance gates, and whether view-local algorithm selection is sufficient. Persistent per-account selection is a separate scope decision, not a prerequisite.
- Optional later candidate expansion must introduce an explicit scope independent of algorithm, align read/watchlist/watched eligibility, preserve all owner exclusions, test non-award canonical titles, and benchmark the larger pool. It is not included in the initial acceptance criteria.