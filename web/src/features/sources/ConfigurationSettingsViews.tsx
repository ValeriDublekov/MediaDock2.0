import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Plus, Trash2 } from 'lucide-react'
import { addPersonalRating, enqueuePersonalRatingsEnrichment, getGeminiDailyUsage, getGeminiSettings, getOmdbDailyUsage, getPersonalRatings, getPersonalRatingsEnrichmentJob, getProviderSettings, getVersion, removePersonalRating, testOmdbApi, updateGeminiSettings, updateProviderSettings } from '../../api/client'
import type { BackgroundJob, GeminiDailyUsage, GeminiSettings, OmdbDailyUsage, OmdbDiagnostic, PageResponse, PersonalRating, PersonalRatingsSort, ProviderSettings, ProviderSettingsInput, SystemVersion } from '../../api/types'
import { ErrorState, LoadingState } from '../../components/Feedback'
import { EmptyState } from '../../components/Feedback'
import { ImdbCandidatePicker } from '../../components/ImdbCandidatePicker'
import { MoviePosterCard } from '../../components/MoviePresentation'
import { Pagination } from '../../components/Pagination'
import { ViewModeControl, type ViewMode } from '../../components/ViewModeControl'
import { formatDate, formatWords } from '../../shared/format'
import { titlePageSize } from '../../shared/titlePagination'
import { FavoriteControls } from '../favorites/FavoriteControls'
import { IgnoredMovieControl } from '../ignored-movies/IgnoredMovieControl'
import { BackgroundIngestionPanel } from './BackgroundIngestionPanel'
import { DeploymentControlPanel } from './DeploymentControlPanel'

interface ProviderSettingsDraft {
  omdbApiKey: string
  clearOmdbApiKey: boolean
  omdbDailyRequestLimit: string
}

const emptyProviderSettings: ProviderSettingsDraft = {
  omdbApiKey: '',
  clearOmdbApiKey: false,
  omdbDailyRequestLimit: '0',
}

function providerSettingsToDraft(settings: ProviderSettings): ProviderSettingsDraft {
  return {
    ...emptyProviderSettings,
    omdbDailyRequestLimit: String(settings.omdbDailyRequestLimit),
  }
}

export function IngestionSettingsView() {
  return <BackgroundIngestionPanel mode="awards" />
}

export function PersonalRatingsView() {
  const [viewMode, setViewMode] = useState<ViewMode>('posters')
  const [ratings, setRatings] = useState<PageResponse<PersonalRating> | null>(null)
  const [page, setPage] = useState(1)
  const [sort, setSort] = useState<PersonalRatingsSort>('desc')
  const [manuallyAddedOnly, setManuallyAddedOnly] = useState(false)
  const [loadingRatings, setLoadingRatings] = useState(true)
  const [ratingsError, setRatingsError] = useState<string | null>(null)
  const [ratingsAttempt, setRatingsAttempt] = useState(0)
  const [deletingRatingId, setDeletingRatingId] = useState<string | null>(null)
  const [addRatingOpen, setAddRatingOpen] = useState(false)
  const [deleteRatingError, setDeleteRatingError] = useState<string | null>(null)
  const [enrichmentError, setEnrichmentError] = useState<string | null>(null)
  const [enrichmentJob, setEnrichmentJob] = useState<BackgroundJob | null>(null)
  const requestedEnrichment = useRef(new Set<string>())

  useEffect(() => {
    let active = true

    getPersonalRatings({
      page,
      pageSize: titlePageSize,
      sort,
      ...(manuallyAddedOnly ? { manuallyAddedOnly: true } : {}),
    })
      .then((response) => { if (active) setRatings(response) })
      .catch((requestError: unknown) => {
        if (active) setRatingsError(requestError instanceof Error ? requestError.message : 'Could not load personal IMDb ratings.')
      })
      .finally(() => { if (active) setLoadingRatings(false) })

    return () => { active = false }
  }, [manuallyAddedOnly, page, sort, ratingsAttempt])

  useEffect(() => {
    const queryKey = `${page}:${sort}:${manuallyAddedOnly}`
    if (loadingRatings || ratingsError || !ratings || ratings.page !== page || !ratings.items.some((rating) => rating.metadataStatus === 'pending')) return
    if (requestedEnrichment.current.has(queryKey)) return

    requestedEnrichment.current.add(queryKey)
    enqueuePersonalRatingsEnrichment()
      .then(async (accepted) => {
        if (!accepted) return
        const job = await getPersonalRatingsEnrichmentJob(accepted.jobId)
        setEnrichmentJob(job)
        setEnrichmentError(null)
        if (job.status !== 'queued' && job.status !== 'running') {
          setLoadingRatings(true)
          setRatingsAttempt((current) => current + 1)
        }
      })
      .catch((requestError: unknown) => {
        requestedEnrichment.current.delete(queryKey)
        setEnrichmentError(requestError instanceof Error ? requestError.message : 'Could not queue metadata enrichment.')
      })
  }, [loadingRatings, manuallyAddedOnly, page, ratings, ratingsError, sort])

  useEffect(() => {
    if (!enrichmentJob || (enrichmentJob.status !== 'queued' && enrichmentJob.status !== 'running')) return

    let current = true
    const poll = async () => {
      try {
        const latest = await getPersonalRatingsEnrichmentJob(enrichmentJob.id)
        if (!current) return
        setEnrichmentJob(latest)
        setEnrichmentError(null)
        if (latest.status !== 'queued' && latest.status !== 'running') {
          setLoadingRatings(true)
          setRatingsAttempt((attempt) => attempt + 1)
        }
      } catch (requestError: unknown) {
        if (current) setEnrichmentError(requestError instanceof Error ? requestError.message : 'Could not refresh metadata enrichment status.')
      }
    }
    const interval = window.setInterval(() => { void poll() }, 2000)
    return () => {
      current = false
      window.clearInterval(interval)
    }
  }, [enrichmentJob?.id, enrichmentJob?.status])

  async function deleteManualRating(rating: PersonalRating) {
    if (!window.confirm(`Delete your manually added rating for ${rating.title}? This cannot be undone.`)) return

    setDeletingRatingId(rating.imdbId)
    setDeleteRatingError(null)
    try {
      await removePersonalRating(rating.imdbId)
      setLoadingRatings(true)
      setRatingsError(null)
      if (page > 1 && ratings?.items.length === 1) {
        setPage((current) => current - 1)
      } else {
        setRatingsAttempt((current) => current + 1)
      }
    } catch (requestError) {
      setDeleteRatingError(requestError instanceof Error ? requestError.message : 'Could not delete the personal rating.')
    } finally {
      setDeletingRatingId(null)
    }
  }

  function changeRatingsSort(nextSort: PersonalRatingsSort) {
    if (sort === nextSort) return
    setSort(nextSort)
    setPage(1)
    setLoadingRatings(true)
    setRatingsError(null)
  }

  return (
    <section aria-labelledby="personal-ratings-heading" className="management-section">
      <h2 id="personal-ratings-heading">Personal IMDb ratings</h2>
      <div className="ratings-toolbar">
        <h3>Your ratings</h3>
        <div className="ratings-sort-controls">
          <div aria-label="Sort personal ratings by your score" className="favorite-filters" role="group">
            <button aria-pressed={sort === 'asc'} className={`button ${sort === 'asc' ? '' : 'button-secondary'}`} onClick={() => changeRatingsSort('asc')} type="button">Lowest first</button>
            <button aria-pressed={sort === 'desc'} className={`button ${sort === 'desc' ? '' : 'button-secondary'}`} onClick={() => changeRatingsSort('desc')} type="button">Highest first</button>
          </div>
          <div aria-label="Sort personal ratings by vote date" className="favorite-filters" role="group">
            <button aria-pressed={sort === 'vote_date_asc'} className={`button ${sort === 'vote_date_asc' ? '' : 'button-secondary'}`} onClick={() => changeRatingsSort('vote_date_asc')} type="button">Oldest first</button>
            <button aria-pressed={sort === 'vote_date_desc'} className={`button ${sort === 'vote_date_desc' ? '' : 'button-secondary'}`} onClick={() => changeRatingsSort('vote_date_desc')} type="button">Newest first</button>
          </div>
          <label className="checkbox-field">
            <input checked={manuallyAddedOnly} onChange={(event) => {
              setManuallyAddedOnly(event.currentTarget.checked)
              setPage(1)
              setLoadingRatings(true)
              setRatingsError(null)
            }} type="checkbox" />
            Only show ratings added in MediaDock
          </label>
        </div>
      </div>
      <div className="section-toolbar">
        <span className="result-count">{ratings?.totalCount.toLocaleString() ?? '—'} ratings</span>
        <div className="toolbar-actions"><button className="button button-secondary" onClick={() => setAddRatingOpen(true)} type="button"><Plus aria-hidden="true" size={16} />Add title</button><ViewModeControl onChange={setViewMode} value={viewMode} /></div>
      </div>
      {enrichmentJob && <div aria-label="Personal ratings enrichment status" className="ingestion-current" role="status">
        <span className={`state-pill is-${enrichmentJob.status}`}>{formatWords(enrichmentJob.status)}</span>
        <span>Personal ratings metadata</span>
        <span className="section-caption">{enrichmentJob.currentStage ? formatWords(enrichmentJob.currentStage) : enrichmentJob.status === 'queued' ? 'Waiting for execution' : 'Processing metadata'}</span>
        {enrichmentJob.errorCode && <span className="form-error">{formatWords(enrichmentJob.errorCode)}</span>}
      </div>}
      {enrichmentError && <p className="form-error" role="alert">Metadata enrichment could not be queued: {enrichmentError}</p>}
      {deleteRatingError && <p className="form-error" role="alert">{deleteRatingError}</p>}
      {loadingRatings && <LoadingState label="Loading personal IMDb ratings" />}
      {!loadingRatings && ratingsError && <ErrorState message={ratingsError} onRetry={() => {
        setRatingsError(null)
        setLoadingRatings(true)
        setRatingsAttempt((current) => current + 1)
      }} />}
      {!loadingRatings && !ratingsError && ratings?.items.length === 0 && <EmptyState
        title={manuallyAddedOnly ? 'No ratings added in MediaDock yet' : 'No personal ratings yet'}
        message={manuallyAddedOnly ? 'Add a rating from a movie or series recommendation to see it here.' : 'Import an IMDb ratings export to see your titles here.'}
      />}
      {!loadingRatings && !ratingsError && ratings && ratings.items.length > 0 && <>
        {viewMode === 'posters' ? <div className="poster-grid personal-ratings-grid">
          {ratings.items.map((rating) => <MoviePosterCard
            awards={[]}
            genres={rating.genres}
            imdbId={rating.imdbId}
            imdbRating={rating.imdbRating}
            key={rating.imdbId}
            mediaType={rating.mediaType}
            metadata={{ director: rating.director, plot: rating.plot }}
            posterActions={<>
              <FavoriteControls from="manual" imdbId={rating.imdbId} metadataStatus={rating.metadataStatus} mediaType={rating.mediaType ?? ''} occurrenceCount={0} placement="poster" />
              <IgnoredMovieControl imdbId={rating.imdbId} mediaType={rating.mediaType} placement="poster" />
              {rating.isManuallyAdded && <button
                aria-label={`Delete ${rating.title} personal rating`}
                className="tile-icon-action"
                data-tooltip={deletingRatingId === rating.imdbId ? 'Deleting rating' : 'Delete rating'}
                disabled={deletingRatingId !== null}
                onClick={() => void deleteManualRating(rating)}
                type="button"
              ><Trash2 aria-hidden="true" size={16} /></button>}
            </>}
            posterBadge={<span className="personal-rating-badge">Your rating {rating.rating} / 10</span>}
            posterLabel={rating.mediaType?.slice(0, 3).toUpperCase() ?? 'IMDb'}
            posterUrl={rating.posterUrl}
            showAwards={false}
            title={rating.title}
            titleHref={`https://www.imdb.com/title/${encodeURIComponent(rating.imdbId)}/`}
            year={rating.year}
          >
            <div className="tile-observations">
              <time dateTime={rating.dateRated ?? undefined}>{rating.dateRated ? `Voted ${rating.dateRated}` : 'Vote date unknown'}</time>
            </div>
          </MoviePosterCard>)}
        </div> : <div className="table-wrap">
          <table className="data-table personal-ratings-table">
            <thead><tr><th>TITLE</th><th>YOUR RATING</th><th>IMDb RATING</th><th>VOTED</th><th>METADATA</th><th>ACTIONS</th></tr></thead>
            <tbody>{ratings.items.map((rating) => <tr key={rating.imdbId}>
              <td>
                <a className="title-link" href={`https://www.imdb.com/title/${encodeURIComponent(rating.imdbId)}/`} rel="noreferrer" target="_blank">{rating.title}</a>
                <span className="subtle-line">{rating.year ?? 'Year unknown'}</span>
              </td>
              <td><span className="rating-value">{rating.rating} / 10</span></td>
              <td>{rating.imdbRating === null ? 'Not rated' : rating.imdbRating.toFixed(1)}</td>
              <td>{rating.dateRated ? <time dateTime={rating.dateRated}>{rating.dateRated}</time> : 'Unknown'}</td>
              <td><span className="type-label">{rating.metadataStatus.replaceAll('_', ' ')}</span></td>
              <td>{rating.isManuallyAdded && <button
                aria-label={`Delete ${rating.title} personal rating`}
                className="button button-secondary"
                disabled={deletingRatingId !== null}
                onClick={() => void deleteManualRating(rating)}
                type="button"
              >{deletingRatingId === rating.imdbId ? 'Deleting...' : 'Delete'}</button>}</td>
            </tr>)}</tbody>
          </table>
        </div>}
        <Pagination page={ratings} onPageChange={(next) => {
          setPage(next)
          setLoadingRatings(true)
          setRatingsError(null)
        }} />
      </>}
      {addRatingOpen && <ImdbCandidatePicker
        onApplied={async (candidate, rating) => {
          if (!candidate?.imdbId || rating === undefined) return
          await addPersonalRating(candidate.imdbId, rating)
          setPage(1)
          setLoadingRatings(true)
          setRatingsError(null)
          setRatingsAttempt((current) => current + 1)
          setAddRatingOpen(false)
        }}
        onClose={() => setAddRatingOpen(false)}
        target={{ source: 'manual', list: 'personal-ratings' }}
      />}
    </section>
  )
}

export function GeminiProviderView() {
  const [settings, setSettings] = useState<GeminiSettings | null>(null)
  const [usage, setUsage] = useState<GeminiDailyUsage[]>([])
  const [apiKey, setApiKey] = useState('')
  const [clearApiKey, setClearApiKey] = useState(false)
  const [requestsPerMinute, setRequestsPerMinute] = useState('')
  const [inputTokensPerMinute, setInputTokensPerMinute] = useState('')
  const [requestsPerDay, setRequestsPerDay] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState(false)
  const [loadAttempt, setLoadAttempt] = useState(0)

  useEffect(() => {
    let active = true
    Promise.all([getGeminiSettings(), getGeminiDailyUsage()]).then(([value, dailyUsage]) => {
      if (!active) return
      setSettings(value)
      setUsage(dailyUsage)
      setRequestsPerMinute(value.requestsPerMinute?.toString() ?? '')
      setInputTokensPerMinute(value.inputTokensPerMinute?.toString() ?? '')
      setRequestsPerDay(value.requestsPerDay?.toString() ?? '')
    }).catch((failure: unknown) => {
      if (active) setError(failure instanceof Error ? failure.message : 'Could not load Gemini settings.')
    })
    return () => { active = false }
  }, [loadAttempt])

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSaving(true)
    setSaved(false)
    setError(null)
    try {
      const result = await updateGeminiSettings({
        apiKey: apiKey || null,
        clearApiKey,
        requestsPerMinute: requestsPerMinute ? Number(requestsPerMinute) : null,
        inputTokensPerMinute: inputTokensPerMinute ? Number(inputTokensPerMinute) : null,
        requestsPerDay: requestsPerDay ? Number(requestsPerDay) : null,
      })
      setSettings(result)
      setApiKey('')
      setClearApiKey(false)
      setSaved(true)
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not save Gemini settings.')
    } finally {
      setSaving(false)
    }
  }

  if (!settings && error) return <ErrorState message={error} onRetry={() => { setError(null); setLoadAttempt((attempt) => attempt + 1) }} />
  if (!settings) return <LoadingState label="Loading Gemini settings" />

  return (
    <section aria-labelledby="gemini-heading" className="management-section">
      <h2 id="gemini-heading">Gemini provider</h2>
      <form className="settings-form" onSubmit={save}>
        <div className="field">
          <label htmlFor="gemini-api-key">Gemini API key</label>
          <input autoComplete="new-password" id="gemini-api-key" maxLength={512} onChange={(event) => { setApiKey(event.target.value); setClearApiKey(false) }} placeholder={settings.apiKeyConfigured ? 'Leave blank to keep saved key' : 'Enter API key'} type="password" value={apiKey} />
          {settings.apiKeyConfigured && <span className="state-pill is-enriched">Key configured</span>}
        </div>
        <label className="checkbox-field"><input checked={clearApiKey} disabled={!settings.apiKeyConfigured} onChange={(event) => { setApiKey(''); setClearApiKey(event.target.checked) }} type="checkbox" /> Clear saved key</label>
        <div className="field"><label htmlFor="gemini-rpm">Requests per minute</label><input id="gemini-rpm" min="1" max="1000000" onChange={(event) => setRequestsPerMinute(event.target.value)} type="number" value={requestsPerMinute} /></div>
        <div className="field"><label htmlFor="gemini-tpm">Input tokens per minute</label><input id="gemini-tpm" min="1" max="1000000000" onChange={(event) => setInputTokensPerMinute(event.target.value)} type="number" value={inputTokensPerMinute} /></div>
        <div className="field"><label htmlFor="gemini-rpd">Requests per day</label><input id="gemini-rpd" min="1" max="1000000000" onChange={(event) => setRequestsPerDay(event.target.value)} type="number" value={requestsPerDay} /></div>
        {error && <p className="form-error" role="alert">{error}</p>}
        {saved && <p className="form-message" role="status">Gemini settings saved.</p>}
        <div className="form-actions"><button className="button" disabled={saving} type="submit">{saving ? 'Saving...' : 'Save Gemini settings'}</button></div>
      </form>
      <div aria-label="Gemini daily request history" className="usage-history">
        <h3>Daily request history</h3>
        <p className="section-caption">Pacific time. Reserved requests can include an interrupted request and exclude usage outside MediaDock.</p>
        <div className="table-wrap">
          <table className="data-table">
            <thead><tr><th scope="col">Date (Pacific)</th><th scope="col">Reserved requests</th></tr></thead>
            <tbody>{usage.map((day) => <tr key={day.pacificDate}><td>{day.pacificDate}</td><td>{day.reservedRequests}</td></tr>)}</tbody>
          </table>
        </div>
      </div>
    </section>
  )
}

export function OmdbProviderView() {
  const [providerSettings, setProviderSettings] = useState<ProviderSettings | null>(null)
  const [providerDraft, setProviderDraft] = useState<ProviderSettingsDraft>(emptyProviderSettings)
  const [omdbUsage, setOmdbUsage] = useState<OmdbDailyUsage[]>([])
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loadAttempt, setLoadAttempt] = useState(0)
  const [providerError, setProviderError] = useState<string | null>(null)
  const [savingProvider, setSavingProvider] = useState(false)
  const [providerSaved, setProviderSaved] = useState(false)
  const [testingProvider, setTestingProvider] = useState(false)
  const [diagnosticResult, setDiagnosticResult] = useState<OmdbDiagnostic | null>(null)
  const [diagnosticError, setDiagnosticError] = useState<string | null>(null)

  useEffect(() => {
    let current = true
    Promise.all([getProviderSettings(), getOmdbDailyUsage()])
      .then(([settings, usage]) => {
        if (!current) return
        setProviderSettings(settings)
        setProviderDraft(providerSettingsToDraft(settings))
        setOmdbUsage(usage)
      })
      .catch((requestError: unknown) => {
        if (current) setLoadError(requestError instanceof Error ? requestError.message : 'Could not load OMDb settings.')
      })
      .finally(() => { if (current) setLoading(false) })
    return () => { current = false }
  }, [loadAttempt])

  async function saveProviderSettings(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSavingProvider(true)
    setProviderError(null)
    setProviderSaved(false)
    const payload: ProviderSettingsInput = {
      omdbApiKey: providerDraft.omdbApiKey.trim() || null,
      clearOmdbApiKey: providerDraft.clearOmdbApiKey,
      omdbDailyRequestLimit: Number(providerDraft.omdbDailyRequestLimit),
    }
    try {
      const saved = await updateProviderSettings(payload)
      setProviderSettings(saved)
      setProviderDraft(providerSettingsToDraft(saved))
      setProviderSaved(true)
    } catch (requestError) {
      setProviderError(requestError instanceof Error ? requestError.message : 'Could not save provider settings.')
    } finally {
      setSavingProvider(false)
    }
  }

  async function testProvider() {
    setTestingProvider(true)
    setDiagnosticResult(null)
    setDiagnosticError(null)
    try {
      const result = await testOmdbApi()
      setDiagnosticResult(result)
      setOmdbUsage(await getOmdbDailyUsage())
    } catch (requestError) {
      setDiagnosticError(requestError instanceof Error ? requestError.message : 'Could not run the OMDb diagnostic request.')
    } finally {
      setTestingProvider(false)
    }
  }

  if (loading) return <LoadingState label="Loading OMDb provider settings" />
  if (loadError) return <ErrorState message={loadError} onRetry={() => {
    setLoadError(null)
    setLoading(true)
    setLoadAttempt((current) => current + 1)
  }} />

  return (
    <section aria-labelledby="provider-settings-heading" className="management-section">
      <h2 id="provider-settings-heading">OMDb provider</h2>
      <p className="section-caption">Credentials and request limits used by API-hosted ingestion jobs.</p>
      <form className="settings-form" onSubmit={saveProviderSettings}>
        <div className="field">
          <label htmlFor="omdb-api-key">OMDb API key</label>
          <input
            autoComplete="new-password"
            id="omdb-api-key"
            maxLength={512}
            onChange={(event) => setProviderDraft((current) => ({
              ...current,
              omdbApiKey: event.target.value,
              clearOmdbApiKey: false,
            }))}
            placeholder={providerSettings?.omdbApiKeyConfigured ? 'Leave blank to keep saved key' : 'Enter API key'}
            type="password"
            value={providerDraft.omdbApiKey}
          />
          {providerSettings?.omdbApiKeyConfigured && <span className="state-pill is-enriched">Key configured</span>}
        </div>
        <label className="checkbox-field">
          <input
            checked={providerDraft.clearOmdbApiKey}
            disabled={!providerSettings?.omdbApiKeyConfigured}
            onChange={(event) => setProviderDraft((current) => ({
              ...current,
              omdbApiKey: '',
              clearOmdbApiKey: event.target.checked,
            }))}
            type="checkbox"
          />
          Clear saved key
        </label>
        <div className="field">
          <label htmlFor="omdb-daily-limit">Shared daily HTTP request limit</label>
          <input id="omdb-daily-limit" max="1000" min="0" onChange={(event) => setProviderDraft((current) => ({ ...current, omdbDailyRequestLimit: event.target.value }))} required type="number" value={providerDraft.omdbDailyRequestLimit} />
        </div>
        <p className="section-caption">The total cap is 1,000 requests per UTC day. Non-torrent enrichment is capped at 900, preserving up to 100 requests for RSS and torrent matching. Manual IMDb lookups count toward enrichment. The diagnostic test bypasses local caps and clears the current UTC day's counters only after a valid OMDb response.</p>
        {providerSettings?.updatedAt && <p className="section-caption">Last updated {formatDate(providerSettings.updatedAt)}</p>}
        {providerError && <p className="form-error" role="alert">{providerError}</p>}
        {providerSaved && <p className="form-message" role="status">Provider settings saved.</p>}
        <div className="form-actions">
          <button className="button" disabled={savingProvider} type="submit">{savingProvider ? 'Saving...' : 'Save provider settings'}</button>
          <button className="button button-secondary" disabled={savingProvider || testingProvider || !providerSettings?.omdbApiKeyConfigured} onClick={testProvider} type="button">
            {testingProvider ? 'Testing...' : 'Test OMDb with tt16311594'}
          </button>
        </div>
        {diagnosticResult && (
          <div className={diagnosticResult.isSuccessful ? 'form-message' : 'form-error'} role={diagnosticResult.isSuccessful ? 'status' : 'alert'}>
            <strong>{diagnosticResult.isSuccessful ? 'OMDb responded' : 'OMDb test failed'}:</strong> {diagnosticResult.message}
            {diagnosticResult.title && ` ${diagnosticResult.title}${diagnosticResult.year ? ` (${diagnosticResult.year})` : ''}.`}
          </div>
        )}
        {diagnosticError && <p className="form-error" role="alert">{diagnosticError}</p>}
      </form>
      <div aria-label="OMDb daily request history" className="usage-history">
        <h3>Daily request history</h3>
        <p className="section-caption">Last 30 UTC days. Counts are reserved HTTP attempts and may include a request interrupted before sending.</p>
        {omdbUsage.length === 0 ? (
          <p className="section-caption">No requests recorded in the last 30 days.</p>
        ) : (
          <div className="table-wrap">
            <table className="data-table">
              <thead><tr><th scope="col">Date (UTC)</th><th scope="col">Total / 1,000</th><th scope="col">Enrichment / 900</th><th scope="col">Torrent</th><th scope="col">Oscar</th><th scope="col">Status</th></tr></thead>
              <tbody>
                {omdbUsage.map((usage) => {
                  const status = usage.providerQuotaExceeded
                    ? 'OMDb quota exceeded; blocked for day'
                    : usage.dailyRequestLimitReached
                      ? 'Total daily limit reached; blocked for day'
                      : usage.enrichmentRequestLimitReached
                        ? 'Enrichment cap reached; torrent budget remains'
                        : usage.lastErrorCode
                          ? `Last error: ${usage.lastErrorCode.replaceAll('_', ' ')}`
                          : 'No error'
                  return (
                    <tr key={usage.utcDate}>
                      <td>{usage.utcDate}</td>
                      <td>{usage.totalRequests}</td>
                      <td>{usage.enrichmentRequests}</td>
                      <td>{usage.torrentRequests}</td>
                      <td>{usage.oscarRequests}</td>
                      <td>{status}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </section>
  )
}

export function SystemSettingsView() {
  const [systemVersion, setSystemVersion] = useState<SystemVersion | null>(null)
  const [loading, setLoading] = useState(true)

  useEffect(() => {
    let current = true
    getVersion().then((version) => {
      if (current) setSystemVersion(version)
    }).catch(() => {
      if (current) setSystemVersion(null)
    }).finally(() => {
      if (current) setLoading(false)
    })
    return () => { current = false }
  }, [])

  return (
    <>
      <section aria-labelledby="system-version-heading" className="management-section">
        <h2 id="system-version-heading">System version</h2>
        {loading ? <p className="section-caption">Loading version...</p> : systemVersion ? (
          <>
            <p className="section-caption">Version {systemVersion.version}</p>
            <p className="section-caption">Commit {systemVersion.commitSha.slice(0, 12)}</p>
            {systemVersion.commitDateUtc && <p className="section-caption">Commit date (UTC) {systemVersion.commitDateUtc.slice(0, 19).replace('T', ' ')}</p>}
          </>
        ) : <p className="section-caption">Version unavailable</p>}
      </section>
      <DeploymentControlPanel />
      <p className="trust-note">The API key is stored in the local database and never returned by the API. Settings writes are unauthenticated and use the local HTTP connection, so keep MediaDock on a trusted LAN and protect database backups.</p>
    </>
  )
}
