import { useEffect, useRef, useState } from 'react'
import {
  ApiError,
  enqueueFailedEntryRecheck,
  enqueueManualScan,
  enqueueOscarEnrichment,
  enqueueGoldenGlobeEnrichment,
  enqueueOscarImport,
  enqueueGoldenGlobeImport,
  enqueueImdbTitleImport,
  enqueueImdbRatingRefresh,
  enqueueImdbDatasetImport,
  getActiveBackgroundJob,
  getBackgroundJob,
  getBackgroundJobEvents,
  getLatestImdbRatingRefresh,
  getLatestImdbDatasetImport,
} from '../../api/client'
import type { BackgroundJob, BackgroundJobEvent } from '../../api/types'
import { formatDate, formatWords } from '../../shared/format'

const maximumUploadBytes = 10 * 1024 * 1024

interface BackgroundIngestionPanelProps {
  mode: 'torrent' | 'awards'
  onOpenHistory?: (scanRunId: number | null) => void
}

function isActive(job: BackgroundJob | null): boolean {
  return job?.status === 'queued' || job?.status === 'running'
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function progressSummary(job: BackgroundJob): Record<string, unknown> {
  const rss = job.resultSummary?.rss
  if (isRecord(rss)) return rss
  const enrichment = job.resultSummary?.summary
  if (isRecord(enrichment)) return enrichment
  const imported = job.resultSummary?.import
  return isRecord(imported) ? imported : job.resultSummary ?? {}
}

function imdbEnrichmentJobId(job: BackgroundJob | null): number | null {
  if (job?.jobType !== 'imdb_title_import') return null
  const id = job.resultSummary?.enrichmentJobId
  return typeof id === 'number' && Number.isSafeInteger(id) && id > 0 ? id : null
}

function jobLabel(job: BackgroundJob): string {
  if (job.jobType === 'rss_scan') {
    const isRecheck = job.currentStage?.startsWith('recheck')
      || job.resultSummary?.operation === 'failed_recheck'
      || isRecord(job.resultSummary?.recheck)
    return isRecheck ? 'Failed torrent recheck' : 'RSS scan'
  }
  if (job.jobType === 'oscar_enrichment') return 'Oscar film metadata'
  if (job.jobType === 'golden_globe_import') return 'Golden Globes dataset import'
  if (job.jobType === 'golden_globe_enrichment') return 'Golden Globes film metadata'
  if (job.jobType === 'golden_globe_manual_refresh') return 'Manual Golden Globes metadata refresh'
  if (job.jobType === 'imdb_title_import') return 'IMDb title dataset import'
  if (job.jobType === 'imdb_rating_refresh') return 'IMDb ratings refresh'
  if (job.jobType === 'imdb_dataset_import') return 'IMDb dataset import'
  if (job.jobType === 'imdb_catalog_enrichment') return 'IMDb catalog enrichment'
  return 'Oscar dataset import'
}

function counter(summary: Record<string, unknown>, camelName: string, pascalName: string): string {
  const value = summary[camelName] ?? summary[pascalName]
  return typeof value === 'number' ? String(value) : '0'
}

function jobError(job: BackgroundJob): string | null {
  const value = job.resultSummary?.error ?? job.resultSummary?.message
  return typeof value === 'string' && value.trim() ? value : null
}

export function BackgroundIngestionPanel({ mode, onOpenHistory }: BackgroundIngestionPanelProps) {
  const [job, setJob] = useState<BackgroundJob | null>(null)
  const [events, setEvents] = useState<BackgroundJobEvent[]>([])
  const [loading, setLoading] = useState(true)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [retry, setRetry] = useState(0)
  const [yearAfter, setYearAfter] = useState('1980')
  const [uploadError, setUploadError] = useState<string | null>(null)
  const [imdbUploadError, setImdbUploadError] = useState<string | null>(null)
  const [relatedJob, setRelatedJob] = useState<BackgroundJob | null>(null)
  const [relatedJobError, setRelatedJobError] = useState<string | null>(null)
  const [fromYear, setFromYear] = useState('')
  const [toYear, setToYear] = useState('')
  const [minimumRating, setMinimumRating] = useState('')
  const [minimumVotes, setMinimumVotes] = useState('')
  const [dryRun, setDryRun] = useState(true)
  const [datasetError, setDatasetError] = useState<string | null>(null)
  const [now, setNow] = useState<number | null>(null)
  const eventsCursor = useRef(0)
  const fileInput = useRef<HTMLInputElement>(null)
  const goldenGlobeFileInput = useRef<HTMLInputElement>(null)
  const imdbFileInput = useRef<HTMLInputElement>(null)

  useEffect(() => {
    let current = true
    getActiveBackgroundJob()
      .then(async (activeJob) => {
        if (!activeJob && mode === 'awards') activeJob = await getLatestImdbDatasetImport()
        if (!current) return
        setJob(activeJob)
        setNow(Date.now())
        setEvents([])
        eventsCursor.current = 0
        setError(null)
        if (activeJob) {
          const page = await getBackgroundJobEvents(activeJob.id, { afterId: 0, pageSize: 50 })
          if (!current) return
          setEvents(page.items)
          eventsCursor.current = page.nextAfterId
        }
      })
      .catch((requestError: unknown) => {
        if (current) setError(requestError instanceof Error ? requestError.message : 'Could not load ingestion status.')
      })
      .finally(() => { if (current) setLoading(false) })
    return () => { current = false }
  }, [retry, mode])

  const activeJobId = job?.id
  const activeJob = isActive(job)
  const enrichmentJobId = imdbEnrichmentJobId(job)
  const relatedJobIsActive = relatedJob?.id === enrichmentJobId && isActive(relatedJob)

  useEffect(() => {
    if (!dialogOpen || job?.jobType !== 'imdb_dataset_import' || !activeJob) return
    const interval = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(interval)
  }, [dialogOpen, job?.jobType, activeJob])

  useEffect(() => {
    if ((!dialogOpen && job?.jobType !== 'imdb_dataset_import') || activeJobId === undefined || !activeJob) return
    let current = true
    const poll = async () => {
      try {
        const [latest, page] = await Promise.all([
          getBackgroundJob(activeJobId),
          getBackgroundJobEvents(activeJobId, { afterId: eventsCursor.current, pageSize: 50 }),
        ])
        if (!current) return
        setJob(latest)
        setEvents((existing) => [...existing, ...page.items])
        eventsCursor.current = page.nextAfterId
        setError(null)
      } catch (requestError: unknown) {
        if (current) setError(requestError instanceof Error ? requestError.message : 'Could not refresh ingestion status.')
      }
    }
    const interval = window.setInterval(() => { void poll() }, 2000)
    return () => {
      current = false
      window.clearInterval(interval)
    }
  }, [dialogOpen, activeJobId, activeJob, job?.jobType])

  useEffect(() => {
    if (!dialogOpen || enrichmentJobId === null) return
    let current = true
    const poll = async () => {
      try {
        const latest = await getBackgroundJob(enrichmentJobId)
        if (!current) return
        setRelatedJob(latest)
        setRelatedJobError(null)
      } catch (requestError: unknown) {
        if (current) setRelatedJobError(requestError instanceof Error ? requestError.message : 'Could not refresh IMDb enrichment status.')
      }
    }
    void poll()
    if (!relatedJobIsActive) return () => { current = false }
    const interval = window.setInterval(() => { void poll() }, 2000)
    return () => {
      current = false
      window.clearInterval(interval)
    }
  }, [dialogOpen, enrichmentJobId, relatedJobIsActive])

  async function showJob(jobId: number) {
    try {
      const latest = await getBackgroundJob(jobId)
      const page = await getBackgroundJobEvents(jobId, { afterId: 0, pageSize: 50 })
      setJob(latest)
      setNow(Date.now())
      setEvents(page.items)
      eventsCursor.current = page.nextAfterId
      setDialogOpen(true)
      setError(null)
      setRelatedJobError(null)
    } catch (requestError: unknown) {
      setError(requestError instanceof Error ? requestError.message : 'Could not load ingestion status.')
    }
  }

  function refreshActiveJob() {
    setLoading(true)
    setRetry((current) => current + 1)
  }

  async function startScan() {
    if (!window.confirm('Start a scan? It reads configured feeds and may send OMDb requests within the saved limits.')) return
    setBusy(true)
    setError(null)
    try {
      const accepted = await enqueueManualScan()
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      if (requestError instanceof ApiError && requestError.status === 409) {
        const activeJob = await getActiveBackgroundJob().catch(() => null)
        if (activeJob) await showJob(activeJob.id)
      }
      setError(requestError instanceof Error ? requestError.message : 'Could not queue the scan.')
    } finally {
      setBusy(false)
    }
  }

  async function startFailedRecheck() {
    if (!window.confirm('Retry failed torrent entries using stored data or a unique match in the current feeds? This may send OMDb requests within the saved limits.')) return
    setBusy(true)
    setError(null)
    try {
      const accepted = await enqueueFailedEntryRecheck()
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      if (requestError instanceof ApiError && requestError.status === 409) {
        const activeJob = await getActiveBackgroundJob().catch(() => null)
        if (activeJob?.jobType === 'rss_scan') await showJob(activeJob.id)
      }
      setError(requestError instanceof Error ? requestError.message : 'Could not queue the failed-entry recheck.')
    } finally {
      setBusy(false)
    }
  }

  async function startImport() {
    const file = fileInput.current?.files?.[0]
    setUploadError(null)
    if (!file) {
      setUploadError('Choose a CSV or TSV file.')
      return
    }
    if (file.size === 0 || file.size > maximumUploadBytes) {
      setUploadError('The file must be non-empty and no larger than 10 MiB.')
      return
    }
    const parsedYearAfter = Number(yearAfter)
    if (!Number.isInteger(parsedYearAfter) || parsedYearAfter < 0 || parsedYearAfter >= 9999) {
      setUploadError('Enter a year between 0 and 9998.')
      return
    }

    setBusy(true)
    try {
      const accepted = await enqueueOscarImport(file, parsedYearAfter)
      if (fileInput.current) fileInput.current.value = ''
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      setUploadError(requestError instanceof Error ? requestError.message : 'Could not queue the Oscar import.')
    } finally {
      setBusy(false)
    }
  }

  async function startImdbImport() {
    const file = imdbFileInput.current?.files?.[0]
    setImdbUploadError(null)
    if (!file) {
      setImdbUploadError('Choose an IMDb TSV file.')
      return
    }
    if (!file.name.toLowerCase().endsWith('.tsv')) {
      setImdbUploadError('Choose a file with the .tsv extension.')
      return
    }
    if (file.size === 0) {
      setImdbUploadError('The TSV file must be non-empty.')
      return
    }
    if (file.size > maximumUploadBytes) {
      setImdbUploadError('The TSV file must be no larger than 10 MiB.')
      return
    }

    setBusy(true)
    try {
      const accepted = await enqueueImdbTitleImport(file)
      if (imdbFileInput.current) imdbFileInput.current.value = ''
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      setImdbUploadError(requestError instanceof Error ? requestError.message : 'Could not queue the IMDb title import.')
    } finally {
      setBusy(false)
    }
  }

  async function startImdbRatingRefresh() {
    setBusy(true)
    setError(null)
    try {
      const accepted = await enqueueImdbRatingRefresh()
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      setError(requestError instanceof Error ? requestError.message : 'Could not queue the IMDb ratings refresh.')
    } finally {
      setBusy(false)
    }
  }

  async function startImdbDatasetImport() {
    const validYear = (value: string) => /^\d+$/.test(value) && Number(value) >= 1 && Number(value) <= 9999
    if (!validYear(fromYear) || !validYear(toYear) || Number(fromYear) > Number(toYear)) {
      setDatasetError('Enter valid years from 1 to 9999, with From year no later than To year.')
      return
    }
    if (!/^(?:\d+(?:\.\d*)?|\.\d+)$/.test(minimumRating) || Number(minimumRating) > 10) {
      setDatasetError('Enter a minimum IMDb rating from 0 to 10.')
      return
    }
    if (!/^\d+$/.test(minimumVotes) || Number(minimumVotes) > 2147483647) {
      setDatasetError('Enter a nonnegative minimum vote count no greater than 2147483647.')
      return
    }
    if (!dryRun && !window.confirm('Import matching new IMDb titles into the catalog? Existing titles will not be changed.')) return
    setBusy(true)
    setDatasetError(null)
    try {
      const accepted = await enqueueImdbDatasetImport({ fromYear: Number(fromYear), toYear: Number(toYear), minimumRating: Number(minimumRating), minimumVotes: Number(minimumVotes), dryRun })
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      if (requestError instanceof ApiError && requestError.status === 409) {
        const latest = await getLatestImdbDatasetImport().catch(() => null)
        if (latest) await showJob(latest.id)
      }
      setDatasetError(requestError instanceof Error ? requestError.message : 'Could not queue the IMDb dataset import.')
    } finally { setBusy(false) }
  }

  async function showLatestImdbDatasetImport() {
    setBusy(true)
    setDatasetError(null)
    try {
      const latest = await getLatestImdbDatasetImport()
      if (latest) await showJob(latest.id)
      else setDatasetError('No IMDb dataset import has been recorded.')
    } catch (requestError: unknown) {
      setDatasetError(requestError instanceof Error ? requestError.message : 'Could not load the IMDb dataset import.')
    } finally { setBusy(false) }
  }

  async function showLatestImdbRatingRefresh() {
    setBusy(true)
    setError(null)
    try {
      const latest = await getLatestImdbRatingRefresh()
      if (latest) await showJob(latest.id)
      else setError('No IMDb ratings refresh has been recorded.')
    } catch (requestError: unknown) {
      setError(requestError instanceof Error ? requestError.message : 'Could not load the IMDb ratings refresh.')
    } finally {
      setBusy(false)
    }
  }

  async function startOscarEnrichment() {
    if (!window.confirm('Start Oscar film metadata extraction? It may send OMDb requests within the saved limits.')) return
    setBusy(true)
    setError(null)
    try {
      const accepted = await enqueueOscarEnrichment()
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      if (requestError instanceof ApiError && requestError.status === 409) {
        const activeJob = await getActiveBackgroundJob().catch(() => null)
        if (activeJob?.jobType === 'oscar_enrichment') await showJob(activeJob.id)
      }
      setError(requestError instanceof Error ? requestError.message : 'Could not queue Oscar enrichment.')
    } finally {
      setBusy(false)
    }
  }

  async function startGoldenGlobeEnrichment() {
    if (!window.confirm('Start Golden Globes film metadata extraction? It may send OMDb requests within the saved limits.')) return
    setBusy(true); setError(null)
    try { const accepted = await enqueueGoldenGlobeEnrichment(); await showJob(accepted.id) }
    catch (requestError: unknown) { setError(requestError instanceof Error ? requestError.message : 'Could not queue Golden Globes enrichment.') }
    finally { setBusy(false) }
  }

  async function startGoldenGlobeImport() {
    const file = goldenGlobeFileInput.current?.files?.[0]
    setUploadError(null)
    if (!file) { setUploadError('Choose a Golden Globes CSV or TSV file.'); return }
    const parsedYearAfter = Number(yearAfter)
    if (!Number.isInteger(parsedYearAfter) || parsedYearAfter < 0 || parsedYearAfter >= 9999) { setUploadError('Enter a year between 0 and 9998.'); return }
    setBusy(true)
    try {
      const accepted = await enqueueGoldenGlobeImport(file, parsedYearAfter)
      if (goldenGlobeFileInput.current) goldenGlobeFileInput.current.value = ''
      await showJob(accepted.id)
    } catch (requestError: unknown) {
      setUploadError(requestError instanceof Error ? requestError.message : 'Could not queue the Golden Globes import.')
    } finally { setBusy(false) }
  }

  const summary = job ? progressSummary(job) : {}
  const active = isActive(job)
  const staging = isRecord(job?.resultSummary?.staging) ? job.resultSummary.staging : null
  const catalog = isRecord(job?.resultSummary?.catalog) ? job.resultSummary.catalog : null
  const breakdown = isRecord(catalog?.WouldInsertBySourceType) ? catalog.WouldInsertBySourceType : isRecord(catalog?.wouldInsertBySourceType) ? catalog.wouldInsertBySourceType : null
  const elapsedStart = job?.startedAt ? Date.parse(job.startedAt) : null
  const elapsedEnd = job?.finishedAt ? Date.parse(job.finishedAt) : now
  const elapsedSeconds = elapsedStart === null || elapsedEnd === null ? null : Math.max(0, Math.floor((elapsedEnd - elapsedStart) / 1000))

  return (
    <section aria-labelledby="ingestion-heading" className="management-section ingestion-section">
      <div className="section-title-row">
        <div>
          <h2 id="ingestion-heading">{mode === 'torrent' ? 'RSS scan' : 'Awards ingestion'}</h2>
          <p>{mode === 'torrent' ? 'Scan the configured RSS profiles.' : 'Import award datasets and enrich their films.'}</p>
        </div>
        <div className="form-actions">
          {mode === 'torrent' && (
            <>
              <button className="button" disabled={busy || (job?.jobType === 'rss_scan' && active)} onClick={() => { void startScan() }} type="button">
                {busy ? 'Working...' : 'Start scan'}
              </button>
              <button className="button button-secondary" disabled={busy || (job?.jobType === 'rss_scan' && active)} onClick={() => { void startFailedRecheck() }} type="button">
                Recheck failed
              </button>
            </>
          )}
          {mode === 'awards' && <>
            <button className="button button-secondary" disabled={busy || (job?.jobType === 'oscar_enrichment' && active)} onClick={() => { void startOscarEnrichment() }} type="button">
              Enrich Oscar films
            </button>
            <button className="button button-secondary" disabled={busy || (job?.jobType === 'golden_globe_enrichment' && active)} onClick={() => { void startGoldenGlobeEnrichment() }} type="button">
              Enrich Golden Globes films
            </button>
            <button className="button button-secondary" disabled={busy || (job?.jobType === 'imdb_rating_refresh' && active)} onClick={() => { void startImdbRatingRefresh() }} type="button">
              Refresh IMDb ratings
            </button>
            <button className="button button-secondary" disabled={busy} onClick={() => { void showLatestImdbRatingRefresh() }} type="button">
              View latest IMDb refresh
            </button>
          </>}
          {job && <button className="button button-secondary" onClick={() => { void showJob(job.id) }} type="button">View job</button>}
        </div>
      </div>

      {loading && <p className="section-caption" role="status">Loading ingestion status...</p>}
      {!loading && !job && !error && <p className="section-caption">No active ingestion job.</p>}
      {job && (
        <div className="ingestion-current">
          <span className={`state-pill is-${job.status}`}>{formatWords(job.status)}</span>
          <span>{job.jobType === 'oscar_import' || job.jobType === 'imdb_title_import' ? job.inputFileName ?? jobLabel(job) : jobLabel(job)}</span>
          <span className="section-caption">{job.currentStage ? formatWords(job.currentStage) : formatWords(job.trigger)}</span>
          {job.currentSource && <span className="section-caption">{job.currentSource}</span>}
          {job.errorCode && <span className="form-error">{formatWords(job.errorCode)}</span>}
        </div>
      )}
      {error && <div className="ingestion-error" role="alert"><span>{error}</span><button className="text-button" onClick={() => { void refreshActiveJob() }} type="button">Retry</button></div>}

      {mode === 'awards' && <>
        <form className="ingestion-upload imdb-dataset-form" noValidate onSubmit={(event) => { event.preventDefault(); void startImdbDatasetImport() }}>
          <div className="field"><label htmlFor="imdb-from-year">From year</label><input id="imdb-from-year" inputMode="numeric" onChange={(event) => setFromYear(event.target.value)} required type="number" min="1" max="9999" step="1" value={fromYear} /></div>
          <div className="field"><label htmlFor="imdb-to-year">To year</label><input id="imdb-to-year" inputMode="numeric" onChange={(event) => setToYear(event.target.value)} required type="number" min="1" max="9999" step="1" value={toYear} /></div>
          <div className="field"><label htmlFor="imdb-min-rating">Minimum IMDb rating</label><input id="imdb-min-rating" onChange={(event) => setMinimumRating(event.target.value)} required type="number" min="0" max="10" step="any" value={minimumRating} /></div>
          <div className="field"><label htmlFor="imdb-min-votes">Minimum votes</label><input id="imdb-min-votes" inputMode="numeric" onChange={(event) => setMinimumVotes(event.target.value)} required type="number" min="0" max="2147483647" step="1" value={minimumVotes} /></div>
          <label className="imdb-dataset-mode"><input checked={dryRun} onChange={(event) => setDryRun(event.target.checked)} type="checkbox" /> Dry run</label>
          <div className="form-actions"><button className="button" disabled={busy || (job?.jobType === 'imdb_dataset_import' && active)} type="submit">Start IMDb dataset import</button><button className="button button-secondary" disabled={busy} onClick={() => { void showLatestImdbDatasetImport() }} type="button">View latest IMDb dataset import</button></div>
          {datasetError && <p className="form-error" role="alert">{datasetError}</p>}
        </form>
        <form className="ingestion-upload" onSubmit={(event) => { event.preventDefault(); void startImport() }}>
          <div className="field">
            <label htmlFor="oscar-dataset-file">Oscar dataset</label>
            <input accept=".csv,.tsv,text/csv,text/tab-separated-values" id="oscar-dataset-file" ref={fileInput} type="file" />
          </div>
          <div className="field ingestion-year-field">
            <label htmlFor="oscar-year-after">Film year after</label>
            <input id="oscar-year-after" max="9998" min="0" onChange={(event) => setYearAfter(event.target.value)} type="number" value={yearAfter} />
          </div>
          <button className="button button-secondary" disabled={busy} type="submit">Queue import</button>
          {uploadError && <p className="form-error" role="alert">{uploadError}</p>}
        </form>
        <form className="ingestion-upload" onSubmit={(event) => { event.preventDefault(); void startGoldenGlobeImport() }}>
          <div className="field"><label htmlFor="golden-globe-dataset-file">Golden Globes dataset</label><input accept=".csv,.tsv,text/csv,text/tab-separated-values" id="golden-globe-dataset-file" ref={goldenGlobeFileInput} type="file" /></div>
          <button className="button button-secondary" disabled={busy} type="submit">Queue Golden Globes import</button>
        </form>
        <form className="ingestion-upload" onSubmit={(event) => { event.preventDefault(); void startImdbImport() }}>
          <div className="field">
            <label htmlFor="imdb-title-dataset-file">IMDb title ratings TSV</label>
            <input accept=".tsv,text/tab-separated-values" id="imdb-title-dataset-file" ref={imdbFileInput} type="file" />
          </div>
          <button className="button button-secondary" disabled={busy} type="submit">Queue IMDb import</button>
          {imdbUploadError && <p className="form-error" role="alert">{imdbUploadError}</p>}
        </form>
      </>}

      {dialogOpen && job && (
        <div className="detail-backdrop" onClick={(event) => { if (event.target === event.currentTarget) setDialogOpen(false) }}>
          <section aria-labelledby="background-job-title" aria-modal="true" className="detail-dialog background-job-dialog" onKeyDown={(event) => { if (event.key === 'Escape') setDialogOpen(false) }} role="dialog" tabIndex={-1}>
            <header className="detail-header">
              <div>
                <h2 id="background-job-title">{jobLabel(job)}</h2>
                <p className="detail-meta"><a href={`/api/background-jobs/${job.id}`}>Job #{job.id}</a> · {formatWords(job.trigger)}</p>
              </div>
              <button aria-label="Close job details" className="button button-secondary" onClick={() => setDialogOpen(false)} type="button">Close</button>
            </header>
            <div className="detail-body">
              <div className="background-job-state">
                <span className={`state-pill is-${job.status}`}>{formatWords(job.status)}</span>
                <span>{job.currentStage ? formatWords(job.currentStage) : 'Waiting for execution'}</span>
                {job.currentSource && <strong>{job.currentSource}</strong>}
              </div>
              <dl className="detail-facts">
                <div><dt>QUEUED</dt><dd>{formatDate(job.enqueuedAt)}</dd></div>
                <div><dt>STARTED</dt><dd>{formatDate(job.startedAt)}</dd></div>
                <div><dt>FINISHED</dt><dd>{formatDate(job.finishedAt)}</dd></div>
                {job.jobType === 'imdb_dataset_import' && <>
                  <div><dt>MODE</dt><dd>{job.input ? job.input.dryRun ? 'Dry run' : 'Live import' : 'Unavailable'}</dd></div>
                  {job.input && <>
                    <div><dt>YEARS</dt><dd>{job.input.fromYear} - {job.input.toYear}</dd></div>
                    <div><dt>MINIMUM IMDb RATING</dt><dd>{job.input.minimumRating}</dd></div>
                    <div><dt>MINIMUM VOTES</dt><dd>{job.input.minimumVotes}</dd></div>
                  </>}
                  <div><dt>ELAPSED</dt><dd>{elapsedSeconds === null || !Number.isFinite(elapsedSeconds) ? 'Not started' : `${elapsedSeconds} s`}</dd></div>
                  {staging && <>
                    <div><dt>RATINGS ROWS SCANNED</dt><dd>{counter(staging, 'ratingsRows', 'RatingsRows')}</dd></div>
                    <div><dt>BASICS ROWS SCANNED</dt><dd>{counter(staging, 'basicsRows', 'BasicsRows')}</dd></div>
                    <div><dt>RATINGS MATCHED</dt><dd>{counter(staging, 'ratingsMatched', 'RatingsMatched')}</dd></div>
                    <div><dt>FILTER MATCHES</dt><dd>{counter(staging, 'candidates', 'Candidates')}</dd></div>
                  </>}
                  {catalog && <>
                    <div><dt>EXISTING OR SKIPPED</dt><dd>{counter(catalog, 'existingOrSkipped', 'ExistingOrSkipped')}</dd></div>
                    <div><dt>{job.input?.dryRun ? 'WOULD INSERT' : 'INSERTED'}</dt><dd>{job.input?.dryRun ? counter(catalog, 'wouldInsert', 'WouldInsert') : counter(catalog, 'inserted', 'Inserted')}</dd></div>
                    {job.input?.dryRun && breakdown && <>
                      <div><dt>MOVIE</dt><dd>{counter(breakdown, 'movie', 'movie')}</dd></div>
                      <div><dt>TV MOVIE</dt><dd>{counter(breakdown, 'tvMovie', 'tvMovie')}</dd></div>
                      <div><dt>TV SERIES</dt><dd>{counter(breakdown, 'tvSeries', 'tvSeries')}</dd></div>
                      <div><dt>TV MINI SERIES</dt><dd>{counter(breakdown, 'tvMiniSeries', 'tvMiniSeries')}</dd></div>
                    </>}
                  </>}
                  {typeof job.resultSummary?.stage === 'string' && <div><dt>FAILED STAGE</dt><dd>{formatWords(job.resultSummary.stage)}</dd></div>}
                  {typeof job.resultSummary?.dataset === 'string' && <div><dt>DATASET</dt><dd>{job.resultSummary.dataset}</dd></div>}
                </>}
                {job.jobType === 'rss_scan' && <>
                  <div><dt>FEEDS</dt><dd>{counter(summary, 'feedsProcessed', 'FeedsProcessed')}</dd></div>
                  <div><dt>ENTRIES</dt><dd>{counter(summary, 'entriesSeen', 'EntriesSeen')}</dd></div>
                  <div><dt>KNOWN SKIPPED</dt><dd>{counter(summary, 'knownEntriesSkipped', 'KnownEntriesSkipped')}</dd></div>
                  <div><dt>OMDb REQUESTS</dt><dd>{counter(summary, 'omdbRequests', 'OmdbRequests')}</dd></div>
                  <div><dt>CACHE HITS</dt><dd>{counter(summary, 'cacheHits', 'CacheHits')}</dd></div>
                  <div><dt>ADDED TITLES</dt><dd>{counter(summary, 'titlesCreated', 'TitlesCreated')}</dd></div>
                  <div><dt>OBSERVATIONS</dt><dd>{counter(summary, 'occurrencesCreated', 'OccurrencesCreated')}</dd></div>
                  {isRecord(job.resultSummary?.recheck) && <>
                    <div><dt>RECHECK ITEMS</dt><dd>{counter(job.resultSummary.recheck, 'retryableEntriesSelected', 'RetryableEntriesSelected')}</dd></div>
                    <div><dt>UNAVAILABLE</dt><dd>{counter(job.resultSummary.recheck, 'entriesUnavailable', 'EntriesUnavailable')}</dd></div>
                  </>}
                </>}
                {job.jobType === 'oscar_enrichment' && <>
                  <div><dt>ELIGIBLE FILMS</dt><dd>{counter(summary, 'eligibleFilms', 'EligibleFilms')}</dd></div>
                  <div><dt>ATTEMPTED FILMS</dt><dd>{counter(summary, 'attemptedFilms', 'AttemptedFilms')}</dd></div>
                  <div><dt>ENRICHED</dt><dd>{counter(summary, 'enrichedFilms', 'EnrichedFilms')}</dd></div>
                  <div><dt>OMDb REQUESTS</dt><dd>{counter(summary, 'httpAttempts', 'HttpAttempts')}</dd></div>
                  <div><dt>CACHE HITS</dt><dd>{counter(summary, 'cacheHits', 'CacheHits')}</dd></div>
                </>}
                {job.jobType === 'imdb_title_import' && <>
                  <div><dt>ROWS READ</dt><dd>{counter(summary, 'rowsRead', 'RowsRead')}</dd></div>
                  <div><dt>ROWS SKIPPED BY TYPE</dt><dd>{counter(summary, 'rowsSkippedByType', 'RowsSkippedByType')}</dd></div>
                  <div><dt>ROWS INSERTED</dt><dd>{counter(summary, 'rowsInserted', 'RowsInserted')}</dd></div>
                  <div><dt>ROWS UPDATED</dt><dd>{counter(summary, 'rowsUpdated', 'RowsUpdated')}</dd></div>
                  <div><dt>ROWS IGNORED</dt><dd>{counter(summary, 'rowsIgnored', 'RowsIgnored')}</dd></div>
                </>}
                {job.jobType === 'imdb_rating_refresh' && job.status === 'succeeded' && <>
                  <div><dt>SELECTED TITLES</dt><dd>{counter(summary, 'selectedTitles', 'SelectedTitles')}</dd></div>
                  <div><dt>ROWS SCANNED</dt><dd>{counter(summary, 'rowsScanned', 'RowsScanned')}</dd></div>
                  <div><dt>MATCHED</dt><dd>{counter(summary, 'matchedRows', 'MatchedRows')}</dd></div>
                  <div><dt>UPDATED</dt><dd>{counter(summary, 'updatedRows', 'UpdatedRows')}</dd></div>
                  <div><dt>UNCHANGED</dt><dd>{counter(summary, 'unchangedRows', 'UnchangedRows')}</dd></div>
                  <div><dt>ABSENT</dt><dd>{counter(summary, 'absentFromSnapshot', 'AbsentFromSnapshot')}</dd></div>
                  <div><dt>CONFLICTS</dt><dd>{counter(summary, 'concurrentConflicts', 'ConcurrentConflicts')}</dd></div>
                  <div><dt>COMPRESSED BYTES</dt><dd>{counter(summary, 'compressedBytes', 'CompressedBytes')}</dd></div>
                  <div><dt>DECOMPRESSED BYTES</dt><dd>{counter(summary, 'decompressedBytes', 'DecompressedBytes')}</dd></div>
                  <div><dt>RETRIEVED</dt><dd>{formatDate(typeof summary.RetrievedAt === 'string' ? summary.RetrievedAt : typeof summary.retrievedAt === 'string' ? summary.retrievedAt : null)}</dd></div>
                  <div><dt>LAST MODIFIED</dt><dd>{formatDate(typeof summary.PublishedLastModified === 'string' ? summary.PublishedLastModified : typeof summary.publishedLastModified === 'string' ? summary.publishedLastModified : null)}</dd></div>
                  <div><dt>DATABASE READ</dt><dd>{counter(summary, 'databaseReadMilliseconds', 'DatabaseReadMilliseconds')} ms</dd></div>
                  <div><dt>DATASET PROCESSING</dt><dd>{counter(summary, 'processingMilliseconds', 'ProcessingMilliseconds')} ms</dd></div>
                  <div><dt>DATABASE APPLY</dt><dd>{counter(summary, 'databaseApplyMilliseconds', 'DatabaseApplyMilliseconds')} ms</dd></div>
                  <div><dt>FINALIZATION</dt><dd>{counter(summary, 'finalizationMilliseconds', 'FinalizationMilliseconds')} ms</dd></div>
                  <div><dt>JOB TOTAL</dt><dd>{counter(summary, 'jobTotalMilliseconds', 'JobTotalMilliseconds')} ms</dd></div>
                </>}
                {job.errorCode && <div><dt>ERROR</dt><dd>{formatWords(job.errorCode)}</dd></div>}
              </dl>
              {job.jobType === 'imdb_rating_refresh' && job.status === 'succeeded' && typeof (summary.Message ?? summary.message) === 'string'
                && <p>{String(summary.Message ?? summary.message)}</p>}
              {job.jobType === 'imdb_dataset_import' && job.status === 'succeeded' && job.input?.dryRun && <p className="section-caption">Preview only. The catalog may change before an import.</p>}
              {enrichmentJobId !== null && (
                <section aria-label="IMDb catalog enrichment job" className="background-job-state">
                  <strong>IMDb catalog enrichment</strong>
                  {relatedJob?.id === enrichmentJobId ? <>
                    <span className={`state-pill is-${relatedJob.status}`}>{formatWords(relatedJob.status)}</span>
                    <span>{relatedJob.currentStage ? formatWords(relatedJob.currentStage) : 'Waiting for execution'}</span>
                    <button className="text-button" onClick={() => { void showJob(enrichmentJobId) }} type="button">View enrichment job</button>
                  </> : <span role="status">{relatedJobError ?? 'Loading enrichment status...'}</span>}
                </section>
              )}
              {(job.errorCode || jobError(job)) && (
                <div className="ingestion-error" role="alert">
                  <strong>{job.errorCode ? formatWords(job.errorCode) : 'Job failed'}</strong>
                  {jobError(job) && <span>{jobError(job)}</span>}
                </div>
              )}
              {job.resultSummary && job.jobType !== 'imdb_dataset_import' && <pre className="background-job-summary">{JSON.stringify(job.resultSummary, null, 2)}</pre>}
              <div>
                <h3 className="background-job-events-title">Recent events</h3>
                {events.length === 0 ? <p className="section-caption">No events recorded.</p> : (
                  <ol className="background-job-events">
                    {events.slice(-30).map((item) => (
                      <li key={item.id}>
                        <time dateTime={item.occurredAt}>{formatDate(item.occurredAt)}</time>
                        <span>{item.message}</span>
                        {item.data && <small>{Object.entries(item.data).filter(([, value]) => value !== null).map(([key, value]) => `${formatWords(key)}: ${String(value)}`).join(' · ')}</small>}
                      </li>
                    ))}
                  </ol>
                )}
              </div>
              <div className="form-actions">
                {mode === 'torrent' && job.scanRunId && onOpenHistory && <button className="text-button" onClick={() => { setDialogOpen(false); onOpenHistory(job.scanRunId) }} type="button">Open scan and parse history</button>}
                {mode === 'torrent' && !job.scanRunId && onOpenHistory && <button className="text-button" onClick={() => { setDialogOpen(false); onOpenHistory(null) }} type="button">Open scan history</button>}
                {error && <button className="text-button" onClick={() => { void refreshActiveJob() }} type="button">Retry status</button>}
              </div>
            </div>
          </section>
        </div>
      )}
    </section>
  )
}
