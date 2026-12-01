import { useEffect, useState, type FormEvent } from 'react'
import { deleteOldOperationalHistory, getBackgroundJobEvents, getParseLogRecovery, getParseLogs, getScanRuns, retryParseLogRecovery, startParseLogRecovery } from '../../api/client'
import type { BackgroundJobEvent, PageResponse, ParseLog, RecoveryPilot, ScanRun } from '../../api/types'
import { EmptyState, ErrorState, LoadingState } from '../../components/Feedback'
import { Pagination } from '../../components/Pagination'
import { ImdbCandidatePicker, type ImdbCandidateTarget } from '../../components/ImdbCandidatePicker'
import { formatDate, formatWords } from '../../shared/format'
import { isHttpUrl } from '../../shared/urls'

type HistoryTab = 'scans' | 'parses'
type ParseLogOutcome = 'success' | 'failed' | 'all'

export function HistoryView({ scanRunId = null, onClearScanRun, showCleanupControls = true }: {
  scanRunId?: number | null
  onClearScanRun?: () => void
  showCleanupControls?: boolean
} = {}) {
  const [tab, setTab] = useState<HistoryTab>('parses')
  const [page, setPage] = useState(1)
  const [scanStatus, setScanStatus] = useState('')
  const [scanTrigger, setScanTrigger] = useState('')
  const [parseLogOutcome, setParseLogOutcome] = useState<ParseLogOutcome>('failed')
  const [searchDraft, setSearchDraft] = useState('')
  const [search, setSearch] = useState('')
  const [scanResult, setScanResult] = useState<PageResponse<ScanRun> | null>(null)
  const [parseResult, setParseResult] = useState<PageResponse<ParseLog> | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [attempt, setAttempt] = useState(0)
  const [imdbMatchTarget, setImdbMatchTarget] = useState<ImdbCandidateTarget | null>(null)
  const [retentionDays, setRetentionDays] = useState('90')
  const [deletingHistory, setDeletingHistory] = useState(false)
  const [retentionMessage, setRetentionMessage] = useState<string | null>(null)
  const [retentionError, setRetentionError] = useState<string | null>(null)

  useEffect(() => {
    let current = true
    setLoading(true)
    setError(null)
    const request = tab === 'scans'
      ? getScanRuns({
        page,
        pageSize: 20,
        ...(scanStatus ? { status: scanStatus as ScanRun['status'] } : {}),
        ...(scanTrigger ? { trigger: scanTrigger as ScanRun['trigger'] } : {}),
      })
      : getParseLogs({
        page,
        pageSize: 20,
        ...(parseLogOutcome === 'all' ? {} : { ignored: parseLogOutcome === 'failed' }),
        ...(search ? { search } : {}),
        ...(scanRunId === null ? {} : { scanRunId }),
      })

    request
      .then((result) => {
        if (!current) return
        if (tab === 'scans') setScanResult(result as PageResponse<ScanRun>)
        else setParseResult(result as PageResponse<ParseLog>)
      })
      .catch((requestError: unknown) => {
        if (current) setError(requestError instanceof Error ? requestError.message : 'Could not load operation history.')
      })
      .finally(() => { if (current) setLoading(false) })
    return () => { current = false }
  }, [tab, page, scanStatus, scanTrigger, parseLogOutcome, search, scanRunId, attempt])

  function changeTab(nextTab: HistoryTab) {
    setTab(nextTab)
    setPage(1)
  }

  function applySearch(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setPage(1)
    setSearch(searchDraft.trim())
  }

  async function deleteOldHistory() {
    const days = Number(retentionDays)
    if (!Number.isInteger(days) || days < 1 || days > 36_500) return
    if (!window.confirm(`Delete scan and parse history older than ${days} days? This cannot be undone.`)) return

    setDeletingHistory(true)
    setRetentionMessage(null)
    setRetentionError(null)
    try {
      const result = await deleteOldOperationalHistory(days)
      setRetentionMessage(`Deleted ${result.deletedScanRuns} scan runs and ${result.deletedParseLogs} parse logs older than ${days} days.`)
      setAttempt((current) => current + 1)
    } catch (requestError: unknown) {
      setRetentionError(requestError instanceof Error ? requestError.message : 'Could not delete old operation history.')
    } finally {
      setDeletingHistory(false)
    }
  }

  const activeResult = tab === 'scans' ? scanResult : parseResult
  const validRetentionDays = Number.isInteger(Number(retentionDays)) && Number(retentionDays) >= 1 && Number(retentionDays) <= 36_500

  return (
    <section aria-label="Operation history">
      <div className="history-toolbar">
        <div aria-label="History type" className="segment-control" role="group">
          <button aria-pressed={tab === 'scans'} onClick={() => changeTab('scans')} type="button">Scan runs</button>
          <button aria-pressed={tab === 'parses'} onClick={() => changeTab('parses')} type="button">Parse log</button>
        </div>
        {tab === 'scans' ? (
          <div className="history-filters">
            <div className="field"><label htmlFor="scan-status-filter">Status</label><select id="scan-status-filter" onChange={(event) => { setPage(1); setScanStatus(event.target.value) }} value={scanStatus}><option value="">All statuses</option><option value="running">Running</option><option value="succeeded">Succeeded</option><option value="partial">Partial</option><option value="failed">Failed</option></select></div>
            <div className="field"><label htmlFor="scan-trigger-filter">Trigger</label><select id="scan-trigger-filter" onChange={(event) => { setPage(1); setScanTrigger(event.target.value) }} value={scanTrigger}><option value="">All triggers</option><option value="schedule">Schedule</option><option value="manual">Manual</option><option value="local">Local</option></select></div>
            {showCleanupControls && <>
              <div className="field"><label htmlFor="history-retention-days">Delete older than (days)</label><input id="history-retention-days" max="36500" min="1" onChange={(event) => setRetentionDays(event.target.value)} type="number" value={retentionDays} /></div>
              <button className="button button-secondary" disabled={deletingHistory || !validRetentionDays} onClick={() => void deleteOldHistory()} type="button">{deletingHistory ? 'Deleting…' : 'Delete old logs'}</button>
            </>}
          </div>
        ) : (
          <form className="history-filters" onSubmit={applySearch}>
            <div className="field"><label htmlFor="parse-outcome-filter">Outcome</label><select id="parse-outcome-filter" onChange={(event) => { setPage(1); setParseLogOutcome(event.target.value as ParseLogOutcome) }} value={parseLogOutcome}><option value="failed">Failed</option><option value="success">Success</option><option value="all">All</option></select></div>
            <div className="field field-search"><label htmlFor="parse-search">Search entries</label><input id="parse-search" onChange={(event) => setSearchDraft(event.target.value)} placeholder="Title or feed" value={searchDraft} /></div>
            <button className="button" type="submit">Search</button>
          </form>
        )}
      </div>

      {retentionError && <p className="history-retention-feedback" role="alert">{retentionError}</p>}
      {retentionMessage && <p className="history-retention-feedback" role="status">{retentionMessage}</p>}

      {scanRunId !== null && <p className="history-scan-scope">Parse entries for scan #{scanRunId}<button className="text-button" onClick={onClearScanRun} type="button">Show all parse entries</button></p>}

      {loading && <LoadingState label={tab === 'scans' ? 'Loading scan history' : 'Loading parse history'} />}
      {!loading && error && <ErrorState message={error} onRetry={() => setAttempt((current) => current + 1)} />}
      {!loading && !error && activeResult && activeResult.items.length === 0 && (
        <EmptyState title={tab === 'scans' ? 'No scan runs found' : 'No parse entries found'} message="History will appear here after the worker processes configured feeds." />
      )}
      {!loading && !error && activeResult && activeResult.items.length > 0 && (
        <>
          {tab === 'scans' && <ScanRunTable items={scanResult?.items ?? []} />}
          {tab === 'parses' && <ParseLogTable
            items={parseResult?.items ?? []}
            onProposal={(entry, recovery) => {
              if (!recovery.candidate || !recovery.operationId) return
              setImdbMatchTarget({ source: 'parse-log', id: entry.id, title: entry.parsedTitle ?? entry.rawTitle,
                rawTitle: entry.rawTitle, parsedTitle: entry.parsedTitle, parsedYear: entry.parsedYear, feedType: entry.feedType,
                proposal: { candidate: recovery.candidate, operationId: recovery.operationId,
                  query: recovery.query ?? '', reason: `${formatWords(entry.ignoreReason ?? 'unknown failure')}. ${recovery.reason ?? ''}` } })
            }}
            onRetry={(entry) => setImdbMatchTarget({
              source: 'parse-log',
              id: entry.id,
              title: entry.parsedTitle ?? entry.rawTitle,
              rawTitle: entry.rawTitle,
              parsedTitle: entry.parsedTitle,
              parsedYear: entry.parsedYear,
              feedType: entry.feedType,
            })}
          />}
          <Pagination onPageChange={setPage} page={activeResult} />
        </>
      )}
      {imdbMatchTarget && <ImdbCandidatePicker
        onApplied={() => {
          setImdbMatchTarget(null)
          setAttempt((current) => current + 1)
        }}
        onClose={() => setImdbMatchTarget(null)}
        target={imdbMatchTarget}
      />}
    </section>
  )
}

function ScanRunTable({ items }: { items: ScanRun[] }) {
  return (
    <div className="table-wrap">
      <table className="data-table">
        <thead><tr><th>STARTED</th><th>STATUS</th><th>TRIGGER</th><th>FEEDS</th><th>ENTRIES</th><th>KNOWN SKIPPED</th><th>ADDED</th><th>ISSUES</th></tr></thead>
        <tbody>{items.map((run) => (
          <tr key={run.id}>
            <td>{formatDate(run.startedAt)}<span className="subtle-line">Finished {formatDate(run.finishedAt)}</span></td>
            <td><span className={`state-pill${run.status === 'failed' || run.status === 'partial' ? ' is-muted' : ''}`}>{formatWords(run.status)}</span></td>
            <td>{formatWords(run.trigger)}</td><td>{run.feedsProcessed}</td><td>{run.entriesSeen}</td><td>{run.knownEntriesSkipped}</td>
            <td>{run.titlesCreated} titles<span className="subtle-line">{run.occurrencesCreated} observations</span></td>
            <td>{run.errorCount ? run.errorSummary.join('; ') || `${run.errorCount} issues` : 'None'}</td>
          </tr>
        ))}</tbody>
      </table>
    </div>
  )
}

function ParseLogTable({ items, onRetry, onProposal }: { items: ParseLog[]; onRetry: (entry: ParseLog) => void; onProposal: (entry: ParseLog, recovery: RecoveryPilot) => void }) {
  const [expandedEntries, setExpandedEntries] = useState<Set<number>>(() => new Set())

  function toggleDetails(entryId: number) {
    setExpandedEntries((current) => {
      const nextExpanded = new Set(current)
      if (nextExpanded.has(entryId)) nextExpanded.delete(entryId)
      else nextExpanded.add(entryId)
      return nextExpanded
    })
  }

  return (
    <div className="table-wrap">
      <table className="data-table parse-log-table">
        <colgroup>
          <col className="parse-log-col-raw" />
          <col className="parse-log-col-parsed" />
          <col className="parse-log-col-year" />
          <col className="parse-log-col-feed" />
          <col className="parse-log-col-result" />
          <col className="parse-log-col-type" />
          <col className="parse-log-col-processed" />
          <col className="parse-log-col-action" />
        </colgroup>
        <thead><tr><th>RAW TITLE</th><th>PARSED TITLE</th><th>YEAR</th><th>FEED</th><th>RESULT</th><th>TYPE</th><th>PROCESSED</th><th>ACTION</th></tr></thead>
        <tbody>{items.map((entry) => (
          <tr className={expandedEntries.has(entry.id) ? 'parse-log-row is-expanded' : 'parse-log-row'} key={entry.id}>
            <td className="parse-log-raw-title-cell">
              <button
                aria-expanded={expandedEntries.has(entry.id)}
                aria-label={`${expandedEntries.has(entry.id) ? 'Hide' : 'Show'} details for ${entry.parsedTitle || entry.rawTitle || entry.feedName} (log ${entry.id})`}
                className="parse-log-details-toggle text-button"
                onClick={() => toggleDetails(entry.id)}
                type="button"
              >{expandedEntries.has(entry.id) ? 'Hide' : 'Details'}</button>
              {expandedEntries.has(entry.id) && <div className="parse-log-entry-detail">{entry.rawTitle && isHttpUrl(entry.torrentUrl)
                ? <a href={entry.torrentUrl!} rel="noopener noreferrer" target="_blank">{entry.rawTitle}</a>
                : entry.rawTitle || '—'}</div>}
            </td>
            <td>{entry.parsedTitle ?? 'No normalized title'}</td>
            <td>{entry.parsedYear ?? '—'}</td>
            <td>{entry.sourceName ?? entry.feedName}<span className="subtle-line">{entry.feedType ?? 'Unknown feed type'}</span></td>
            <td>
              <span className="state-pill">{getParseLogDiagnosis(entry)}</span>
              {expandedEntries.has(entry.id) && <div className="parse-log-entry-detail">
                <span className={`subtle-line${entry.parsedSuccessfully ? '' : ' is-muted'}`}>{getParseLogStatus(entry)}</span>
                {entry.lookupTitles.length > 0 && <span className="subtle-line">Lookup names: {entry.lookupTitles.join(' → ')}</span>}
                {entry.ignoreReason && <span className="subtle-line">Reason: {formatWords(entry.ignoreReason)}</span>}
                {entry.errorMessage && <span className="subtle-line">Error: {entry.errorMessage}</span>}
                {entry.decision && <span className="subtle-line">Decision: {entry.decision === 'known_torrent_url' ? 'Known torrent URL' : formatWords(entry.decision)}</span>}
              </div>}
            </td>
            <td className="parse-log-type-cell">{formatWords(entry.retryState)} · {entry.attemptCount} {entry.attemptCount === 1 ? 'attempt' : 'attempts'}</td>
            <td className="parse-log-processed-cell"><time dateTime={entry.processedAt}>{formatDate(entry.processedAt)}</time></td>
            <td>{entry.canRetryMatch && <button
              aria-label={`Retry IMDb match for ${entry.parsedTitle ?? entry.rawTitle}`}
              className="button button-secondary"
              onClick={() => onRetry(entry)}
              type="button"
            >Retry match</button>}
              {entry.canRetryMatch && entry.retryState === 'terminal' && ['metadata_not_found', 'ambiguous_title_match', 'movie_release_year_mismatch'].includes(entry.ignoreReason ?? '') &&
                <RecoveryAction entry={entry} onProposal={onProposal} />}</td>
          </tr>
        ))}</tbody>
      </table>
    </div>
  )
}

function getParseLogStatus(entry: Pick<ParseLog, 'parsedSuccessfully' | 'decision'>) {
  if (entry.decision === 'known_torrent_url') return 'Skipped'
  return entry.parsedSuccessfully ? 'Parsed' : 'Rejected'
}

function getParseLogDiagnosis(entry: Pick<ParseLog, 'parsedSuccessfully' | 'omdbStatus' | 'ignored' | 'ignoreReason' | 'decision'>) {
  if (entry.ignoreReason === 'feed_error') return 'RSS feed error'
  if (entry.ignoreReason === 'malformed_entry') return 'Invalid RSS entry'
  if (entry.decision === 'known_torrent_url') return 'Already in catalog'
  if (!entry.parsedSuccessfully) return 'Parsing failed'
  if (entry.omdbStatus === 'confirmed_not_found') return 'OMDb found no result'
  if (entry.omdbStatus === 'found') return entry.ignored ? 'OMDb match rejected' : 'Resolved'
  if (entry.omdbStatus === 'not_requested') return 'Lookup not attempted'
  return 'OMDb request failed'
}

function RecoveryAction({ entry, onProposal }: { entry: ParseLog; onProposal: (entry: ParseLog, recovery: RecoveryPilot) => void }) {
  const [recovery, setRecovery] = useState<RecoveryPilot | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [starting, setStarting] = useState(false)
  const [refresh, setRefresh] = useState(0)
  const [showResult, setShowResult] = useState(false)
  const [events, setEvents] = useState<BackgroundJobEvent[]>([])
  const [eventsError, setEventsError] = useState<string | null>(null)
  const [loadingEvents, setLoadingEvents] = useState(false)
  useEffect(() => {
    let active = true
    getParseLogRecovery(entry.id).then((result) => { if (active) setRecovery(result) })
      .catch((failure: unknown) => { if (active) setError(failure instanceof Error ? failure.message : 'Recovery unavailable.') })
    return () => { active = false }
  }, [entry.id, refresh])
  useEffect(() => {
    if (recovery?.status !== 'queued' && recovery?.status !== 'running') return
    const timer = window.setTimeout(() => setRefresh((value) => value + 1), 2000)
    return () => window.clearTimeout(timer)
  }, [recovery])
  useEffect(() => {
    if (!showResult || !recovery?.jobId) return
    let active = true
    const jobId = recovery.jobId
    async function loadEvents() {
      setLoadingEvents(true)
      setEventsError(null)
      try {
        const allEvents: BackgroundJobEvent[] = []
        let afterId = 0
        for (;;) {
          const page = await getBackgroundJobEvents(jobId, { afterId, pageSize: 100 })
          allEvents.push(...page.items)
          if (page.items.length < 100) break
          if (page.nextAfterId <= afterId) throw new Error('Invalid event cursor.')
          afterId = page.nextAfterId
        }
        if (active) setEvents(allEvents)
      } catch (failure) {
        if (active) setEventsError(failure instanceof Error ? failure.message : 'Could not load recovery log.')
      } finally {
        if (active) setLoadingEvents(false)
      }
    }
    void loadEvents()
    return () => { active = false }
  }, [showResult, recovery?.jobId, recovery?.status, refresh])
  async function start() {
    setStarting(true)
    setError(null)
    try { setRecovery(await startParseLogRecovery(entry.id)) }
    catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Could not start recovery.') }
    finally { setStarting(false) }
  }
  async function retry() {
    setStarting(true)
    setError(null)
    try { setRecovery(await retryParseLogRecovery(entry.id)); setRefresh((value) => value + 1) }
    catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Could not retry recovery.') }
    finally { setStarting(false) }
  }
  return <div className="recovery-action">
    {recovery?.status === 'eligible' && <button className="button button-secondary" disabled={starting} onClick={() => void start()} type="button">{starting ? 'Queuing' : 'AI fix'}</button>}
    {recovery?.status === 'proposal' && <button className="button button-secondary" onClick={() => onProposal(entry, recovery)} type="button">Review proposal</button>}
    {recovery?.jobId && <button className="button button-secondary" onClick={() => setShowResult(true)} type="button">AI fix result</button>}
    {recovery && recovery.status !== 'eligible' && <span className="subtle-line">{formatWords(recovery.status)}{recovery.reason ? `: ${recovery.reason}` : ''}</span>}
    {error && <span className="subtle-line" role="alert">{error}</span>}
    {showResult && recovery && <div className="detail-backdrop" onMouseDown={(event) => { if (event.target === event.currentTarget) setShowResult(false) }}>
      <section aria-labelledby={`recovery-result-${entry.id}`} aria-modal="true" className="detail-dialog recovery-dialog" role="dialog">
        <header className="detail-header"><div><p className="eyebrow">AI FIX</p><h2 id={`recovery-result-${entry.id}`}>Recovery result</h2></div>
          <button className="button button-secondary" onClick={() => setShowResult(false)} type="button">Close</button></header>
        <div className="detail-body">
          <div className="imdb-match-raw"><strong>TITLE</strong><p>{entry.rawTitle}</p></div>
          <div><strong>{formatWords(recovery.status)}</strong>{recovery.reason && <p>{recovery.reason}</p>}</div>
          <div className="recovery-dialog-actions">
            {recovery.status === 'proposal' && <button className="button" onClick={() => { setShowResult(false); onProposal(entry, recovery) }} type="button">Review proposal</button>}
            {recovery.canRetry && <button className="button" disabled={starting} onClick={() => void retry()} type="button">{starting ? 'Queuing' : 'Retry AI fix'}</button>}
          </div>
          <div><strong>Operation log</strong><p className="subtle-line">Earlier runs may have only partial details.</p>
            {loadingEvents && events.length === 0 && <p>Loading log...</p>}
            {eventsError && <p role="alert">{eventsError}</p>}
            {!loadingEvents && !eventsError && events.length === 0 && <p>No log entries available.</p>}
            <ol className="recovery-log">{events.map((event) => <li key={event.id}>
              <div><time dateTime={event.occurredAt}>{formatDate(event.occurredAt)}</time> <strong>{event.message}</strong></div>
              {event.data && <pre>{formatRecoveryEventData(event.data)}</pre>}
            </li>)}</ol>
          </div>
        </div>
      </section>
    </div>}
  </div>
}

function formatRecoveryEventData(data: Record<string, unknown>) {
  if (typeof data.detail === 'string') {
    try { return JSON.stringify(JSON.parse(data.detail), null, 2) }
    catch { return data.detail }
  }
  return JSON.stringify(data, null, 2)
}