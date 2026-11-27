import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Check, Info } from 'lucide-react'
import { cancelRecommendationRequest, getRecommendationGenres, getRecommendations, markRecommendationWatched } from '../../api/client'
import type { PageResponse, Recommendation, RecommendationCoefficients, RecommendationMediaType, RecommendationQuery } from '../../api/types'
import { CategoryMultiSelect } from '../../components/CategoryMultiSelect'
import { EmptyState, ErrorState, LoadingState } from '../../components/Feedback'
import { MoviePosterCard } from '../../components/MoviePresentation'
import { Pagination } from '../../components/Pagination'
import { Poster } from '../../components/Poster'
import { MovieMetadataDetailsDialog } from '../../components/MovieMetadataDetailsDialog'
import { ViewModeControl, type ViewMode } from '../../components/ViewModeControl'
import { YearRangeFilter } from '../../components/YearRangeFilter'
import { formatWords } from '../../shared/format'
import { titlePageSize } from '../../shared/titlePagination'
import { removePageItems } from '../../shared/removePageItems'
import { combineMovieAwards, movieAwardsRequestKey } from '../../shared/movieAwards'
import { useMovieAwards } from '../../shared/useMovieAwards'
import { RecommendationWatchlistControl } from '../favorites/FavoriteControls'
import { IgnoredMovieControl } from '../ignored-movies/IgnoredMovieControl'

type CoefficientKey = keyof RecommendationCoefficients
type SliderPercentages = Record<CoefficientKey, number>

export interface RecommendationResultCount {
  mediaType: RecommendationMediaType
  totalCount: number
}

const coefficientControls: Array<{ key: CoefficientKey; id: string; label: string }> = [
  { key: 'ratingWeight', id: 'recommendation-rating-weight', label: 'IMDb rating' },
  { key: 'votesWeight', id: 'recommendation-votes-weight', label: 'Vote popularity' },
  { key: 'awardsWeight', id: 'recommendation-awards-weight', label: 'Award points' },
]

const initialSliderPercentages: SliderPercentages = {
  ratingWeight: 50,
  votesWeight: 25,
  awardsWeight: 25,
}
const recommendationSliderDebounceMilliseconds = 200
const emptyYearFilter = { from: '', to: '' }

function toCoefficients(percentages: SliderPercentages): RecommendationCoefficients {
  return {
    ratingWeight: percentages.ratingWeight / 100,
    votesWeight: percentages.votesWeight / 100,
    awardsWeight: percentages.awardsWeight / 100,
  }
}

function changeSliderPercentages(
  current: SliderPercentages,
  changedKey: CoefficientKey,
  rawValue: string,
): SliderPercentages {
  const changedValue = Math.min(100, Math.max(0, Math.round(Number(rawValue))))
  const otherKeys = (Object.keys(current) as CoefficientKey[]).filter((key) => key !== changedKey)
  const [firstKey, secondKey] = otherKeys
  const remaining = 100 - changedValue
  const previousOtherTotal = current[firstKey] + current[secondKey]
  const firstValue = previousOtherTotal === 0
    ? Math.floor(remaining / 2)
    : Math.round(remaining * current[firstKey] / previousOtherTotal)

  return {
    ...current,
    [changedKey]: changedValue,
    [firstKey]: firstValue,
    [secondKey]: remaining - firstValue,
  }
}

function coefficientLabel(value: number): string {
  return `${Math.round(value * 100)}%`
}

function scoreValue(value: number): string {
  return value.toFixed(2)
}

function sourceLabel(source: Recommendation['awardEvents'][number]['awardSource']): string {
  return source === 'oscar' ? 'Oscar' : 'Golden Globes'
}

function eventOccasion(event: Recommendation['awardEvents'][number]): string | null {
  if (event.awardSource === 'oscar' && event.ceremony !== null) return `Ceremony ${event.ceremony}`
  if (event.awardSource === 'golden_globes' && event.ceremonyYear !== null) return String(event.ceremonyYear)
  return null
}

export function RecommendationsView({
  mediaType,
  onResultCountChange,
}: {
  mediaType: RecommendationMediaType
  onResultCountChange?: (count: RecommendationResultCount | null) => void
}) {
  const titleTypeHeading = mediaType === 'movie' ? 'Movie' : 'Series'
  const titleType = mediaType === 'movie' ? 'movie' : 'series'
  const titleTypes = mediaType === 'movie' ? 'movies' : 'series'
  const [viewMode, setViewMode] = useState<ViewMode>('posters')
  const [scoreGuideOpen, setScoreGuideOpen] = useState(false)
  const [sliderPercentages, setSliderPercentages] = useState(initialSliderPercentages)
  const [requestSliderPercentages, setRequestSliderPercentages] = useState(initialSliderPercentages)
  const sliderQueryDebounceHandle = useRef<number | null>(null)
  const sliderInteractionRef = useRef(false)
  const [pageNumber, setPageNumber] = useState(1)
  const [draftYearFilter, setDraftYearFilter] = useState(emptyYearFilter)
  const [appliedYearFilter, setAppliedYearFilter] = useState(emptyYearFilter)
  const [selectedGenres, setSelectedGenres] = useState<string[] | null>(null)
  const [excludeWatched, setExcludeWatched] = useState(true)
  const [genreOptions, setGenreOptions] = useState<string[]>([])
  const [genresLoading, setGenresLoading] = useState(true)
  const [genresError, setGenresError] = useState<string | null>(null)
  const [result, setResult] = useState<PageResponse<Recommendation> | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [attempt, setAttempt] = useState(0)
  const [selectedRecommendation, setSelectedRecommendation] = useState<Recommendation | null>(null)
  const [watchDialogItem, setWatchDialogItem] = useState<Recommendation | null>(null)
  const [watchRating, setWatchRating] = useState('')
  const [savingWatched, setSavingWatched] = useState(false)
  const [watchError, setWatchError] = useState<string | null>(null)
  const awardsRequestKey = movieAwardsRequestKey(result?.items.map((item) => item.imdbId) ?? [])
  const { awards: pageAwards, error: awardsError } = useMovieAwards(awardsRequestKey)
  function removeRecommendation(imdbId: string) {
    setResult((current) => removePageItems(current, (item) => item.imdbId === imdbId))
  }

  useEffect(() => () => {
    if (sliderQueryDebounceHandle.current !== null) {
      window.clearTimeout(sliderQueryDebounceHandle.current)
    }
  }, [])

  useEffect(() => {
    function finishSliderInteraction() {
      if (!sliderInteractionRef.current) return
      sliderInteractionRef.current = false
      if (sliderQueryDebounceHandle.current !== null) {
        window.clearTimeout(sliderQueryDebounceHandle.current)
        sliderQueryDebounceHandle.current = null
      }
      setRequestSliderPercentages(sliderPercentages)
    }

    window.addEventListener('pointerup', finishSliderInteraction)
    window.addEventListener('pointercancel', finishSliderInteraction)
    window.addEventListener('keyup', finishSliderInteraction)
    window.addEventListener('blur', finishSliderInteraction)
    return () => {
      window.removeEventListener('pointerup', finishSliderInteraction)
      window.removeEventListener('pointercancel', finishSliderInteraction)
      window.removeEventListener('keyup', finishSliderInteraction)
      window.removeEventListener('blur', finishSliderInteraction)
    }
  }, [sliderPercentages])

  useEffect(() => {
    let active = true
    getRecommendationGenres(mediaType)
      .then((options) => { if (active) setGenreOptions(options) })
      .catch((requestError: unknown) => {
        if (active) setGenresError(requestError instanceof Error ? requestError.message : 'Could not load genres.')
      })
      .finally(() => { if (active) setGenresLoading(false) })

    return () => { active = false }
  }, [mediaType])

  useEffect(() => {
    let active = true
    setLoading(true)
    setError(null)
    onResultCountChange?.(null)
    const query: RecommendationQuery = {
      mediaType,
      page: pageNumber,
      pageSize: titlePageSize,
      ...toCoefficients(requestSliderPercentages),
      ...(excludeWatched ? {} : { excludeWatched: false }),
      ...(appliedYearFilter.from ? { yearFrom: Number(appliedYearFilter.from) } : {}),
      ...(appliedYearFilter.to ? { yearTo: Number(appliedYearFilter.to) } : {}),
      ...(selectedGenres?.length ? { genres: selectedGenres } : {}),
    }
    getRecommendations(query)
      .then((response) => {
        if (active) {
          setResult(response)
          setSelectedRecommendation((current) => current
            ? response.items.find((item) => item.imdbId === current.imdbId) ?? current
            : null)
          onResultCountChange?.({ mediaType, totalCount: response.totalCount })
        }
      })
      .catch((requestError: unknown) => {
        if (active) setError(requestError instanceof Error ? requestError.message : 'Could not load recommendations.')
      })
      .finally(() => { if (active) setLoading(false) })

    return () => {
      active = false
      cancelRecommendationRequest(mediaType)
    }
  }, [appliedYearFilter, attempt, excludeWatched, mediaType, onResultCountChange, pageNumber, requestSliderPercentages, selectedGenres])

  function updateSlider(key: CoefficientKey, value: string) {
    const nextPercentages = changeSliderPercentages(sliderPercentages, key, value)
    setSliderPercentages(nextPercentages)
    if (sliderQueryDebounceHandle.current !== null) {
      window.clearTimeout(sliderQueryDebounceHandle.current)
    }
    if (!sliderInteractionRef.current) {
      sliderQueryDebounceHandle.current = window.setTimeout(() => {
        setRequestSliderPercentages(nextPercentages)
        sliderQueryDebounceHandle.current = null
      }, recommendationSliderDebounceMilliseconds)
    }
    setPageNumber(1)
    setLoading(true)
    setError(null)
  }

  function beginSliderInteraction() {
    sliderInteractionRef.current = true
    if (sliderQueryDebounceHandle.current !== null) {
      window.clearTimeout(sliderQueryDebounceHandle.current)
      sliderQueryDebounceHandle.current = null
    }
  }

  function changePage(page: number) {
    setPageNumber(page)
    setLoading(true)
    setError(null)
  }

  function updateYearRange(from: number, to: number, apply: boolean) {
    const bounds = result?.yearBounds
    if (!bounds) return
    const years = {
      from: from === bounds.minYear ? '' : String(from),
      to: to === bounds.maxYear ? '' : String(to),
    }
    setDraftYearFilter(years)
    if (!apply) return
    setAppliedYearFilter(years)
    setPageNumber(1)
    setLoading(true)
    setError(null)
  }

  function updateGenres(values: string[] | null) {
    setSelectedGenres(values)
    setPageNumber(1)
    setLoading(true)
    setError(null)
  }

  function updateExcludeWatched(value: boolean) {
    setExcludeWatched(value)
    setPageNumber(1)
    setLoading(true)
    setError(null)
  }

  function clearFilters() {
    setDraftYearFilter({ from: '', to: '' })
    setAppliedYearFilter({ from: '', to: '' })
    setSelectedGenres(null)
    setExcludeWatched(true)
    setPageNumber(1)
    setLoading(true)
    setError(null)
  }

  function retry() {
    setLoading(true)
    setError(null)
    setAttempt((value) => value + 1)
  }

  function openWatchDialog(item: Recommendation) {
    setSelectedRecommendation(null)
    setWatchDialogItem(item)
    setWatchRating('')
    setWatchError(null)
  }

  function closeWatchDialog() {
    if (savingWatched) return
    setWatchDialogItem(null)
    setWatchRating('')
    setWatchError(null)
  }

  async function submitWatchRating(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!watchDialogItem || !watchRating) return

    const rating = Number(watchRating)
    if (!Number.isInteger(rating) || rating < 1 || rating > 10) {
      setWatchError('Enter a whole-number rating from 1 to 10.')
      return
    }

    setSavingWatched(true)
    setWatchError(null)
    try {
      await markRecommendationWatched(watchDialogItem.imdbId, rating, mediaType)
      if (excludeWatched) {
        removeRecommendation(watchDialogItem.imdbId)
      } else {
        setResult((current) => current ? {
          ...current,
          items: current.items.map((item) => item.imdbId === watchDialogItem.imdbId ? { ...item, isWatched: true } : item),
        } : current)
      }
      setWatchDialogItem(null)
      setWatchRating('')
    } catch (requestError: unknown) {
      setWatchError(requestError instanceof Error ? requestError.message : `Could not mark this ${titleType} as watched.`)
    } finally {
      setSavingWatched(false)
    }
  }

  function renderPosterActions(item: Recommendation) {
    if (item.isWatched) return null
    const label = `Mark ${item.title} as watched`
    return <>
      <button aria-label={label} className="tile-icon-action" data-tooltip={label} onClick={() => openWatchDialog(item)} type="button">
        <Check aria-hidden="true" size={16} />
      </button>
      <RecommendationWatchlistControl imdbId={item.imdbId} onAdded={() => removeRecommendation(item.imdbId)} placement="poster" title={item.title} />
      <IgnoredMovieControl imdbId={item.imdbId} mediaType={item.mediaType} onIgnored={() => removeRecommendation(item.imdbId)} placement="poster" />
    </>
  }

  function renderTableActions(item: Recommendation) {
    if (item.isWatched) return null
    return <div className="recommendation-actions">
      <button aria-label={`Mark ${item.title} as watched`} className="button button-secondary" onClick={() => openWatchDialog(item)} type="button">Mark watched</button>
      <RecommendationWatchlistControl imdbId={item.imdbId} onAdded={() => removeRecommendation(item.imdbId)} title={item.title} />
      <IgnoredMovieControl imdbId={item.imdbId} mediaType={item.mediaType} onIgnored={() => removeRecommendation(item.imdbId)} />
    </div>
  }

  return <section aria-label={`${titleTypeHeading} recommendations`} className="management-section recommendations-view">
    <div className="recommendation-filter-controls">
      {result?.yearBounds && <YearRangeFilter
        bounds={result.yearBounds}
        id="recommendation-year-range"
        label={`${titleTypeHeading} year`}
        onCommit={(from, to) => updateYearRange(from, to, true)}
        onPreview={(from, to) => updateYearRange(from, to, false)}
        valueFrom={draftYearFilter.from ? Number(draftYearFilter.from) : result.yearBounds.minYear}
        valueTo={draftYearFilter.to ? Number(draftYearFilter.to) : result.yearBounds.maxYear}
      />}
      <CategoryMultiSelect
        error={genresError}
        label="Genres"
        loading={genresLoading}
        onChange={updateGenres}
        options={genreOptions}
        optionsLabel="genres"
        selectedValues={selectedGenres}
      />
      <label className="recommendation-filter-toggle">
        <input checked={excludeWatched} onChange={(event) => updateExcludeWatched(event.currentTarget.checked)} type="checkbox" />
        Exclude already watched {titleTypes}
      </label>
      <button className="button button-secondary" disabled={!appliedYearFilter.from && !appliedYearFilter.to && (selectedGenres === null || selectedGenres.length === 0) && excludeWatched} onClick={clearFilters} type="button">Clear filters</button>
      <div className="recommendation-toolbar-actions">
        <ViewModeControl onChange={setViewMode} value={viewMode} />
        <button
          aria-label="How recommendation scores are calculated"
          className="button button-secondary recommendation-score-guide-trigger"
          onClick={() => setScoreGuideOpen(true)}
          title="View how recommendation scores are calculated"
          type="button"
        >
          <Info aria-hidden="true" size={17} />
        </button>
      </div>
    </div>

    <fieldset aria-label="Recommendation score weights" className="recommendation-controls">
      <legend>Score balance</legend>
      <div className="recommendation-sliders">
        {coefficientControls.map(({ key, id, label }) => <label className="recommendation-slider" htmlFor={id} key={key}>
          <span className="recommendation-slider-label">{label}<output htmlFor={id}>{sliderPercentages[key]}%</output></span>
          <input
            id={id}
            max="100"
            onKeyDown={beginSliderInteraction}
            onPointerDown={beginSliderInteraction}
            min="0"
            onChange={(event) => updateSlider(key, event.currentTarget.value)}
            step="1"
            type="range"
            value={sliderPercentages[key]}
          />
        </label>)}
      </div>
      <p aria-live="polite" className="recommendation-weight-total">Total weight: {Object.values(sliderPercentages).reduce((total, value) => total + value, 0)}%</p>
    </fieldset>

    {loading && <LoadingState label="Loading recommendations" />}
    {!loading && error && <ErrorState message={error} onRetry={retry} />}
    {!loading && !error && result?.items.length === 0 && <EmptyState title="No recommendations available" message={`No eligible award-nominated ${titleTypes} are available for this account yet.`} />}
    {!loading && !error && result && result.items.length > 0 && <>
      {awardsError && <p className="movie-awards-warning" role="status">Combined awards are temporarily unavailable.</p>}
      {viewMode === 'posters' ? <div className="poster-grid recommendation-poster-grid">
        {result.items.map((item) => <MoviePosterCard
          awards={combineMovieAwards([], pageAwards, item.imdbId)}
          genres={item.genres}
          imdbId={item.imdbId}
          imdbRating={item.imdbRating}
          key={item.imdbId}
          metadata={{ director: item.director, plot: item.plot }}
          mediaType={item.mediaType}
          onOpen={() => setSelectedRecommendation(item)}
          openLabel={`View ${item.title} details`}
          posterActions={renderPosterActions(item)}
          posterLabel={item.mediaType.slice(0, 3).toUpperCase()}
          posterUrl={item.posterUrl}
          title={item.title}
          year={item.year}
          yearLabel={`${titleTypeHeading} year`}
        >
          <div className="recommendation-card-score"><span>Recommendation score</span><strong>{scoreValue(item.finalScore)} / 10</strong></div>
        </MoviePosterCard>)}
      </div> : <div className="table-wrap">
        <table className="data-table recommendations-table">
          <thead><tr><th scope="col">{titleTypeHeading.toUpperCase()}</th><th scope="col">FINAL SCORE</th><th scope="col">RATING</th><th scope="col">POPULARITY</th><th scope="col">AWARD POINTS</th><th scope="col">AWARD EVENTS</th><th scope="col">ACTIONS</th></tr></thead>
          <tbody>{result.items.map((item) => <tr key={item.imdbId}>
            <td>
              <div className="recommendation-title-cell">
                <Poster className="poster-small recommendation-poster" src={item.posterUrl} title={item.title} />
                <div>
                  <a className="title-link" href={`https://www.imdb.com/title/${encodeURIComponent(item.imdbId)}/`} rel="noreferrer" target="_blank">{item.title}</a>
                  <span className="subtle-line">{item.year ?? 'Year unknown'} <span aria-hidden="true">·</span> IMDb {item.imdbRating.toFixed(1)} <span aria-hidden="true">·</span> {item.imdbVotes?.toLocaleString() ?? 'Votes unavailable'} votes</span>
                  {item.genres.length > 0 && <span className="subtle-line">{item.genres.join(', ')}</span>}
                </div>
              </div>
            </td>
            <td><strong className="recommendation-final-score">{scoreValue(item.finalScore)} / 10</strong></td>
            <td><span className="recommendation-component-score">{scoreValue(item.ratingComponent)}</span><span className="subtle-line">× {coefficientLabel(item.ratingWeight)}</span></td>
            <td><span className="recommendation-component-score">{scoreValue(item.popularityComponent)}</span><span className="subtle-line">× {coefficientLabel(item.votesWeight)}</span></td>
            <td><span className="recommendation-component-score">{scoreValue(item.awardComponent)}</span><span className="subtle-line">× {coefficientLabel(item.awardsWeight)}</span></td>
            <td>
              <details className="recommendation-award-details">
                <summary>{item.awardEvents.length} {item.awardEvents.length === 1 ? 'event' : 'events'}</summary>
                {item.awardEvents.length === 0 ? <p>No award points were applied.</p> : <ul className="recommendation-award-events">
                  {item.awardEvents.map((event, index) => <li key={`${event.awardSource}/${event.categoryKey}/${event.ceremony ?? event.ceremonyYear ?? index}`}>
                    <strong>{event.categoryName}</strong>
                    <span>{sourceLabel(event.awardSource)} · {formatWords(event.outcome)}{eventOccasion(event) ? ` · ${eventOccasion(event)}` : ''}</span>
                    <span>{scoreValue(event.basePoints)} base × {scoreValue(event.tasteMultiplier)} taste = {scoreValue(event.adjustedPoints)}</span>
                  </li>)}
                </ul>}
              </details>
            </td>
            <td>{renderTableActions(item)}</td>
          </tr>)}</tbody>
        </table>
      </div>}
      <Pagination page={result} onPageChange={changePage} />
    </>}

    {scoreGuideOpen && <div className="detail-backdrop" onMouseDown={(event) => {
      if (event.target === event.currentTarget) setScoreGuideOpen(false)
    }}>
      <section
        aria-labelledby="recommendation-score-guide-heading"
        aria-modal="true"
        className="detail-dialog recommendation-score-guide-dialog"
        onKeyDown={(event) => { if (event.key === 'Escape') setScoreGuideOpen(false) }}
        role="dialog"
        tabIndex={-1}
      >
        <header className="detail-header">
          <div>
            <p className="eyebrow">SCORING</p>
            <h2 id="recommendation-score-guide-heading">How recommendation scores are calculated</h2>
          </div>
          <button aria-label="Close recommendation scoring explanation" className="button button-secondary" onClick={() => setScoreGuideOpen(false)} type="button">Close</button>
        </header>
        <div className="detail-body">
          <p className="detail-description">The API combines a Bayesian IMDb rating, capped time-normalized vote popularity, and capped points from distinct award events. Award points use the configured win or nomination value multiplied by your winner-derived category taste. The sliders set the three request coefficients; candidate eligibility and all score calculations remain server-side.</p>
        </div>
      </section>
    </div>}
    {watchDialogItem && <div className="detail-backdrop" onMouseDown={(event) => {
      if (event.target === event.currentTarget) closeWatchDialog()
    }}>
      <section
        aria-labelledby="recommendation-watch-heading"
        aria-modal="true"
        className="detail-dialog recommendation-watch-dialog"
        onKeyDown={(event) => { if (event.key === 'Escape') closeWatchDialog() }}
        role="dialog"
        tabIndex={-1}
      >
        <header className="detail-header">
          <div>
            <p className="eyebrow">PERSONAL RATING</p>
            <h2 id="recommendation-watch-heading">Mark {watchDialogItem.title} as watched</h2>
          </div>
          <button aria-label="Close rating dialog" className="button button-secondary" disabled={savingWatched} onClick={closeWatchDialog} type="button">Close</button>
        </header>
        <div className="detail-body">
          <form className="recommendation-watch-form" onSubmit={(event) => void submitWatchRating(event)}>
            <label className="field" htmlFor="recommendation-watch-rating">
              Your rating (1-10)
              <input
                autoFocus
                id="recommendation-watch-rating"
                max="10"
                min="1"
                onChange={(event) => setWatchRating(event.currentTarget.value)}
                required
                step="1"
                type="number"
                value={watchRating}
              />
            </label>
            {watchError && <p className="form-error" role="alert">{watchError}</p>}
            <div className="form-actions">
              <button className="button button-primary" disabled={!watchRating || savingWatched} type="submit">Save rating and mark watched</button>
              <button className="button button-secondary" disabled={savingWatched} onClick={closeWatchDialog} type="button">Cancel</button>
            </div>
            {savingWatched && <p role="status">Saving rating…</p>}
          </form>
        </div>
      </section>
    </div>}
    {selectedRecommendation && <MovieMetadataDetailsDialog
      actions={renderTableActions(selectedRecommendation)}
      actionsBeforeFacts
      details={<RecommendationScoreDetails item={selectedRecommendation} />}
      eyebrow="RECOMMENDATION"
      onClose={() => setSelectedRecommendation(null)}
      onMetadataRefreshed={retry}
      title={selectedRecommendation}
    />}
  </section>
}

function RecommendationScoreDetails({ item }: { item: Recommendation }) {
  return <section aria-label="Recommendation score details" className="recommendation-detail-score">
    <details className="recommendation-score-disclosure">
      <summary><span>Recommendation score</span><strong>{scoreValue(item.finalScore)} / 10</strong></summary>
      <div className="recommendation-score-content">
        <dl className="recommendation-detail-breakdown">
          <div><dt>IMDb rating</dt><dd>{scoreValue(item.ratingComponent)} × {coefficientLabel(item.ratingWeight)}</dd></div>
          <div><dt>Popularity</dt><dd>{scoreValue(item.popularityComponent)} × {coefficientLabel(item.votesWeight)}</dd></div>
          <div><dt>Award points</dt><dd>{scoreValue(item.awardComponent)} × {coefficientLabel(item.awardsWeight)}</dd></div>
        </dl>
        <h4>Award scoring events</h4>
        {item.awardEvents.length === 0 ? <p>No award points were applied.</p> : <ul className="recommendation-award-events">
          {item.awardEvents.map((event, index) => <li key={`${event.awardSource}/${event.categoryKey}/${event.ceremony ?? event.ceremonyYear ?? index}`}>
            <strong>{event.categoryName}</strong>
            <span>{sourceLabel(event.awardSource)} · {formatWords(event.outcome)}{eventOccasion(event) ? ` · ${eventOccasion(event)}` : ''}</span>
            <span>{scoreValue(event.basePoints)} base × {scoreValue(event.tasteMultiplier)} taste = {scoreValue(event.adjustedPoints)}</span>
          </li>)}
        </ul>}
      </div>
    </details>
  </section>
}