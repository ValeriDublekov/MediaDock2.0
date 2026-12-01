import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { applyParseLogImdbCandidate, deleteOldOperationalHistory, getBackgroundJobEvents, getParseLogRecovery, getParseLogs, getScanRuns, retryParseLogRecovery, searchParseLogImdbCandidates, startParseLogRecovery } from '../../api/client'
import type { ImdbCandidateSearch, PageResponse, ParseLog, ScanRun } from '../../api/types'
import { HistoryView } from './HistoryView'

vi.mock('../../api/client', () => ({
  getParseLogs: vi.fn(),
  getParseLogRecovery: vi.fn(),
  getBackgroundJobEvents: vi.fn(),
  retryParseLogRecovery: vi.fn(),
  startParseLogRecovery: vi.fn(),
  getScanRuns: vi.fn(),
  deleteOldOperationalHistory: vi.fn(),
  searchParseLogImdbCandidates: vi.fn(),
  lookupParseLogImdbCandidate: vi.fn(),
  applyParseLogImdbCandidate: vi.fn(),
  searchManualImdbTitleCandidates: vi.fn(),
  lookupManualImdbTitleCandidate: vi.fn(),
  addManualImdbTitle: vi.fn(),
}))

function createLog(overrides: Partial<ParseLog>): ParseLog {
  return {
    id: 1,
    sourceId: 1,
    sourceName: 'Movies',
    sourceItemKey: 'item-1',
    torrentUrl: null,
    rawTitle: 'Example Film (2024)',
    feedName: 'Movies',
    parsedSuccessfully: true,
    parsedTitle: 'Example Film',
    parsedYear: 2024,
    lookupTitles: [],
    omdbStatus: 'found',
    ignored: false,
    ignoreReason: null,
    errorMessage: null,
    decision: null,
    processedAt: '2026-10-07T12:00:00Z',
    retryState: 'resolved',
    attemptCount: 1,
    lastAttemptAt: '2026-10-07T12:00:00Z',
    feedType: 'movie',
    sourcePublishedAt: null,
    observedAt: '2026-10-07T12:00:00Z',
    eventKind: 'ingestion',
    canRetryMatch: false,
    ...overrides,
  }
}

function createPage<T>(items: T[]): PageResponse<T> {
  return { items, page: 1, pageSize: 20, totalCount: items.length, totalPages: items.length > 0 ? 1 : 0 }
}

describe('HistoryView parse diagnosis', () => {
  afterEach(() => {
    cleanup()
    vi.resetAllMocks()
  })

  it('reviews a fixture proposal before explicitly applying it', async () => {
    const entry = createLog({ id: 44, rawTitle: 'First Name / Second Name [2001]', parsedTitle: 'First Name',
      retryState: 'terminal', ignoreReason: 'metadata_not_found', ignored: true, canRetryMatch: true })
    const eligible = { status: 'eligible' as const, reason: null, operationId: null, jobId: null, query: null, candidate: null }
    const proposal = { status: 'proposal' as const, reason: 'Offline fixture result; identity is uncertain and requires review.',
      operationId: '00000000-0000-0000-0000-000000000001', jobId: 7, query: 'Hidden Garden',
      candidate: { title: 'Hidden Garden', year: 2001, imdbId: 'tt1234567', sourceType: 'movie' as const } }
    vi.mocked(getParseLogs).mockImplementation(async (query) => query.pageSize === 100 ? createPage([]) : createPage([entry]))
    vi.mocked(getParseLogRecovery).mockResolvedValue(eligible)
    vi.mocked(startParseLogRecovery).mockResolvedValue(proposal)
    vi.mocked(applyParseLogImdbCandidate).mockResolvedValue({ torrentTitleId: 17, imdbId: 'tt1234567' })
    render(<HistoryView />)
    fireEvent.click(await screen.findByRole('button', { name: 'AI fix' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Review proposal' }))
    expect(screen.getByText('Query: Hidden Garden')).toBeTruthy()
    expect(screen.getByText('Hidden Garden')).toBeTruthy()
    expect(applyParseLogImdbCandidate).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Use match' }))
    await waitFor(() => expect(applyParseLogImdbCandidate).toHaveBeenCalledWith(44, 'tt1234567', undefined, proposal.operationId))
  })

  it('shows the recovery log and retries an undispatched failure', async () => {
    const entry = createLog({ id: 45, retryState: 'terminal', ignoreReason: 'metadata_not_found', ignored: true, canRetryMatch: true })
    const failed = { status: 'needs_review' as const, reason: 'Gemini recovery error: daily_quota.', operationId: 'operation', jobId: 7, query: null, candidate: null, canRetry: true }
    vi.mocked(getParseLogs).mockResolvedValue(createPage([entry]))
    vi.mocked(getParseLogRecovery).mockResolvedValue(failed)
    vi.mocked(getBackgroundJobEvents).mockResolvedValue({ items: [{ id: 1, occurredAt: '2026-10-07T12:00:00Z', level: 'information', eventCode: 'recovery_diagnostic', message: 'Gemini request denied', data: { detail: '{"reason":"daily_quota"}' } }], nextAfterId: 1 })
    vi.mocked(retryParseLogRecovery).mockResolvedValue({ ...failed, status: 'queued', canRetry: false })
    render(<HistoryView />)
    fireEvent.click(await screen.findByRole('button', { name: 'AI fix result' }))
    expect(await screen.findByText('Gemini request denied')).toBeTruthy()
    expect(screen.getByText(/"reason": "daily_quota"/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Retry AI fix' }))
    await waitFor(() => expect(retryParseLogRecovery).toHaveBeenCalledWith(45))
  })

  it('separates parse failures from OMDb misses and shows every lookup name', async () => {
    vi.mocked(getParseLogs).mockResolvedValue(createPage([
      createLog({
        id: 1,
        parsedSuccessfully: false,
        parsedTitle: null,
        lookupTitles: [],
        omdbStatus: 'not_requested',
        ignored: true,
        ignoreReason: 'empty_title',
        decision: null,
        attemptCount: 0,
        lastAttemptAt: null,
        observedAt: null,
        retryState: 'retryable',
      }),
      createLog({
        id: 2,
        rawTitle: 'Локално име / English Title (2024)',
        parsedTitle: 'English Title',
        lookupTitles: ['English Title', 'Локално име'],
        omdbStatus: 'confirmed_not_found',
        ignored: true,
        ignoreReason: 'metadata_not_found',
        decision: 'fallback_not_found|y_bracket',
      }),
    ]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))

    render(<HistoryView scanRunId={42} />)

    expect(await screen.findByText('Parsing failed')).toBeTruthy()
    expect(screen.getByText('OMDb found no result')).toBeTruthy()
    expect(screen.queryByText('Lookup names: English Title → Локално име')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Show details for English Title (log 2)' }))
    expect(screen.getByText('Lookup names: English Title → Локално име')).toBeTruthy()
  })

  it('opens on failed parse entries by default and offers success and all outcomes', async () => {
    vi.mocked(getParseLogs).mockResolvedValue(createPage([createLog({
      retryState: 'terminal',
      feedType: 'movie',
    })]))

    render(<HistoryView />)

    await waitFor(() => expect(getParseLogs).toHaveBeenCalledWith({
      page: 1,
      pageSize: 20,
      ignored: true,
    }))
    const outcomeFilter = screen.getByLabelText('Outcome') as HTMLSelectElement
    expect(outcomeFilter.value).toBe('failed')
    expect(within(outcomeFilter).getAllByRole('option').map((option) => option.textContent)).toEqual(['Failed', 'Success', 'All'])
    expect(screen.getByRole('columnheader', { name: 'TYPE' })).toBeTruthy()
    expect(getScanRuns).not.toHaveBeenCalled()

    fireEvent.change(outcomeFilter, { target: { value: 'success' } })
    await waitFor(() => expect(getParseLogs).toHaveBeenLastCalledWith({
      page: 1,
      pageSize: 20,
      ignored: false,
    }))
    fireEvent.change(outcomeFilter, { target: { value: 'all' } })
    await waitFor(() => expect(getParseLogs).toHaveBeenLastCalledWith({
      page: 1,
      pageSize: 20,
    }))
  })

  it('shows known torrent URLs as skipped instead of parsing failures', async () => {
    vi.mocked(getParseLogs).mockResolvedValue(createPage([createLog({
      parsedSuccessfully: false,
      parsedTitle: null,
      omdbStatus: 'not_requested',
      decision: 'known_torrent_url',
    })]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))

    render(<HistoryView scanRunId={42} />)

    expect(await screen.findByText('Already in catalog')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Show details for Example Film (2024) (log 1)' }))
    expect(await screen.findByText('Skipped')).toBeTruthy()
    expect(screen.getByText('Decision: Known torrent URL')).toBeTruthy()
    expect(screen.queryByText('Parsing failed')).toBeNull()
  })

  it('shows the raw torrent title, parsed title, and year in separate columns', async () => {
    const entry = createLog({ rawTitle: 'Example Film (2024) [1080p]', parsedTitle: 'Example Film', parsedYear: 2024 })
    vi.mocked(getParseLogs).mockResolvedValue(createPage([entry]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))

    render(<HistoryView scanRunId={42} />)

    const row = await screen.findByRole('row', { name: /Example Film/ })
    const cells = within(row).getAllByRole('cell')
    expect(cells[0].textContent).not.toContain(entry.rawTitle)
    fireEvent.click(within(cells[0]).getByRole('button', { name: 'Show details for Example Film (log 1)' }))
    expect(cells[0].textContent).toContain(entry.rawTitle)
    expect(cells[1].textContent).toBe(entry.parsedTitle)
    expect(cells[2].textContent).toBe('2024')
  })

  it('links raw RSS titles to HTTP torrent URLs only', async () => {
    const torrentUrl = 'https://rutracker.org/forum/viewtopic.php?t=123'
    vi.mocked(getParseLogs).mockResolvedValue(createPage([
      createLog({ rawTitle: 'Linked Film (2024)', torrentUrl }),
      createLog({ id: 2, rawTitle: 'Unsafe Film (2024)', torrentUrl: 'javascript:alert(1)' }),
    ]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))

    render(<HistoryView />)

    fireEvent.click(await screen.findByRole('button', { name: 'Show details for Example Film (log 1)' }))
    fireEvent.click(screen.getByRole('button', { name: 'Show details for Example Film (log 2)' }))
    const link = await screen.findByRole('link', { name: 'Linked Film (2024)' })
    expect(link.getAttribute('href')).toBe(torrentUrl)
    expect(link.getAttribute('target')).toBe('_blank')
    expect(link.getAttribute('rel')).toBe('noopener noreferrer')
    expect(screen.queryByRole('link', { name: 'Unsafe Film (2024)' })).toBeNull()
  })

  it('confirms deletion of history older than the selected days and refreshes scans', async () => {
    vi.mocked(getParseLogs).mockResolvedValue(createPage<ParseLog>([]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))
    vi.mocked(deleteOldOperationalHistory).mockResolvedValue({
      olderThanDays: 45,
      cutoff: '2026-09-06T12:00:00Z',
      deletedScanRuns: 2,
      deletedParseLogs: 14,
    })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)

    render(<HistoryView />)
    fireEvent.click(screen.getByRole('button', { name: 'Scan runs' }))
    fireEvent.change(await screen.findByLabelText('Delete older than (days)'), { target: { value: '45' } })
    fireEvent.click(screen.getByRole('button', { name: 'Delete old logs' }))

    await waitFor(() => expect(deleteOldOperationalHistory).toHaveBeenCalledWith(45))
    expect(confirm).toHaveBeenCalledWith('Delete scan and parse history older than 45 days? This cannot be undone.')
    expect(await screen.findByText('Deleted 2 scan runs and 14 parse logs older than 45 days.')).toBeTruthy()
    await waitFor(() => expect(getScanRuns).toHaveBeenCalledTimes(2))
    confirm.mockRestore()
  })

  it('lets an administrator apply a searched IMDb candidate from an unresolved parse log', async () => {
    const entry = createLog({ id: 42, retryState: 'retryable', omdbStatus: 'not_requested', canRetryMatch: true })
    const candidates: ImdbCandidateSearch = {
      status: 'found',
      candidates: [{ title: 'Example Film', year: 2025, imdbId: 'tt87654321', sourceType: 'movie' }],
      totalResults: 12,
      errorCode: null,
    }
    vi.mocked(getParseLogs)
      .mockResolvedValueOnce(createPage([entry]))
      .mockResolvedValueOnce(createPage([]))
      .mockResolvedValueOnce(createPage([createLog({
        ...entry,
        omdbStatus: 'found',
        ignored: false,
        decision: 'manual_imdb_match',
        retryState: 'resolved',
        canRetryMatch: false,
      })]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))
    vi.mocked(searchParseLogImdbCandidates).mockResolvedValue(candidates)
    vi.mocked(applyParseLogImdbCandidate).mockResolvedValue({ torrentTitleId: 17, imdbId: 'tt87654321' })

    render(<HistoryView scanRunId={99} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Retry IMDb match for Example Film' }))

    expect(screen.getAllByText('Example Film (2024)').length).toBeGreaterThan(0)
    expect(searchParseLogImdbCandidates).not.toHaveBeenCalled()
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Search' }))
    expect(await screen.findByRole('link', { name: 'IMDb' })).toBeTruthy()
    expect(screen.getByText('Page 1 of 2')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Next candidate page' }))
    await waitFor(() => expect(searchParseLogImdbCandidates).toHaveBeenLastCalledWith(42, 'Example Film', 2))
    expect(await screen.findByText('Page 2 of 2')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Use match' }))

    await waitFor(() => expect(applyParseLogImdbCandidate).toHaveBeenCalledWith(42, 'tt87654321'))
    await waitFor(() => expect(getParseLogs).toHaveBeenCalledTimes(3))
    const resolvedRow = await screen.findByRole('row', { name: /Example Film/ })
    expect(within(resolvedRow).getByText('Resolved')).toBeTruthy()
    expect(screen.queryByRole('button', { name: /Retry IMDb match/ })).toBeNull()
  })

  it('reviews matching releases across pages and retries only unapplied selections', async () => {
    const first = createLog({ id: 42, rawTitle: 'Example Film 720p', ignored: true, retryState: 'terminal', canRetryMatch: true })
    const second = createLog({ id: 43, rawTitle: 'Example Film 1080p', ignored: true, retryState: 'terminal', canRetryMatch: true })
    const third = createLog({ id: 44, rawTitle: 'Example Film 2160p', ignored: true, retryState: 'terminal', canRetryMatch: true })
    const otherYear = createLog({ id: 45, rawTitle: 'Example Film 2023', parsedYear: 2023, ignored: true, canRetryMatch: true })
    vi.mocked(getParseLogs).mockImplementation(async (query) => {
      if (query.pageSize !== 100) return createPage([first])
      if (query.page === 1) return { ...createPage([first, second, otherYear]), totalPages: 2 }
      return { ...createPage([third]), page: 2, totalPages: 2 }
    })
    vi.mocked(searchParseLogImdbCandidates).mockResolvedValue({ status: 'found', candidates: [
      { title: 'Example Film', year: 2024, imdbId: 'tt1234567', sourceType: 'movie' },
    ], totalResults: 1, errorCode: null })
    vi.mocked(applyParseLogImdbCandidate)
      .mockResolvedValueOnce({ torrentTitleId: 17, imdbId: 'tt1234567' })
      .mockResolvedValueOnce({ torrentTitleId: 17, imdbId: 'tt1234567' })
      .mockRejectedValueOnce(new Error('Temporary error'))
      .mockResolvedValueOnce({ torrentTitleId: 17, imdbId: 'tt1234567' })

    render(<HistoryView />)
    fireEvent.click(await screen.findByRole('button', { name: 'Retry IMDb match for Example Film' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Search' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Use match' }))
    const secondCheckbox = await screen.findByRole('checkbox', { name: /Example Film 1080p/ })
    const thirdCheckbox = screen.getByRole('checkbox', { name: /Example Film 2160p/ })
    expect(screen.queryByRole('checkbox', { name: /Example Film 2023/ })).toBeNull()
    expect((secondCheckbox as HTMLInputElement).checked).toBe(false)
    fireEvent.click(secondCheckbox)
    fireEvent.click(thirdCheckbox)
    fireEvent.click(screen.getByRole('button', { name: 'Apply match' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Temporary error')
    expect((secondCheckbox as HTMLInputElement).disabled).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: 'Retry remaining' }))
    await waitFor(() => expect(applyParseLogImdbCandidate).toHaveBeenCalledTimes(4))
    expect(vi.mocked(applyParseLogImdbCandidate).mock.calls.map((call) => call[0])).toEqual([42, 43, 44, 44])
  })

  it('discloses a truncated related-release search before applying the match', async () => {
    const entry = createLog({ id: 42, ignored: true, retryState: 'terminal', canRetryMatch: true })
    vi.mocked(getParseLogs).mockImplementation(async (query) => query.pageSize === 100
      ? { ...createPage([]), page: query.page, totalPages: 11 }
      : createPage([entry]))
    vi.mocked(searchParseLogImdbCandidates).mockResolvedValue({ status: 'found', candidates: [
      { title: 'Example Film', year: 2024, imdbId: 'tt1234567', sourceType: 'movie' },
    ], totalResults: 1, errorCode: null })
    vi.mocked(applyParseLogImdbCandidate).mockResolvedValue({ torrentTitleId: 17, imdbId: 'tt1234567' })

    render(<HistoryView />)
    fireEvent.click(await screen.findByRole('button', { name: 'Retry IMDb match for Example Film' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Search' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Use match' }))
    expect(await screen.findByText('Only the first 1,000 search results were checked.')).toBeTruthy()
    expect(applyParseLogImdbCandidate).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Apply match' }))
    await waitFor(() => expect(applyParseLogImdbCandidate).toHaveBeenCalledWith(42, 'tt1234567'))
  })

  it('shows feed-level errors in the all view without offering retry matching', async () => {
    vi.mocked(getParseLogs)
      .mockResolvedValueOnce(createPage<ParseLog>([]))
      .mockResolvedValueOnce(createPage([createLog({
        id: 43,
        rawTitle: '',
        parsedSuccessfully: false,
        parsedTitle: null,
        retryState: 'retryable',
        ignoreReason: 'feed_error',
        eventKind: 'feed',
        canRetryMatch: false,
      })]))
    vi.mocked(getScanRuns).mockResolvedValue(createPage<ScanRun>([]))

    render(<HistoryView scanRunId={100} />)

    expect(await screen.findByText('No parse entries found')).toBeTruthy()
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'all' } })
    expect(await screen.findByText('RSS feed error')).toBeTruthy()
    expect(screen.queryByRole('button', { name: /Retry IMDb match/ })).toBeNull()
  })
})