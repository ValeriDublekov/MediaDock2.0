import { Fragment, useEffect, useRef, useState } from 'react'
import { ChevronRight, Pencil, RefreshCw, X } from 'lucide-react'
import { requestJson } from '../../api/client'
import type { BackgroundJob, BackgroundJobEvents, PageResponse } from '../../api/types'
import { Pagination } from '../../components/Pagination'
import './epg.css'

type Channel = { id: number; name: string; isActive: boolean }
type Row = { channelId: number; titleId: number; title: string; type: string; airingCount: number; hasUnconfirmed: boolean; nextStartsAt: string }
type IgnoredRow = { titleId: number; title: string; type: string }
type Airing = { id: number; channelId: number; startsAt: string; endsAt: string | null; seasonNumber: number | null; episodeNumber: number | null; description: string | null; status: string }
type Coverage = { channelId: number; date: string; status: 'none' | 'partial' | 'available'; fromPreviousRefresh: boolean; rejectedCount: number }
type Status = { hasData: boolean; lastAttemptStatus: string | null; lastAttemptAt: string | null; lastAppliedAt: string | null; lastSuccessfulAt: string | null; currentStatus: string | null }

const timeFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', dateStyle: 'medium', timeStyle: 'short' })
const dateFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', dateStyle: 'medium' })
const clockFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', hour: '2-digit', minute: '2-digit', timeZoneName: 'shortOffset' })
const listDateFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })
const typeLabels: Record<string, string> = { movie: 'Филм', series: 'Сериал', show: 'Предаване' }
const typeFilters: Record<string, string> = { movie: 'Филми', series: 'Сериали', show: 'Предавания', '': 'Всички' }
const statusLabels: Record<string, string> = { queued: 'В опашка', running: 'Обновява се', succeeded: 'Успешно', partial: 'Частично обновена', failed: 'Неуспешен опит', interrupted: 'Прекъснат опит' }

function queryString(values: Record<string, string | number>) {
  const query = new URLSearchParams()
  Object.entries(values).forEach(([key, value]) => { if (value !== '') query.set(key, String(value)) })
  return query.toString()
}

function sofiaToday() {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Sofia', year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date())
  const part = (name: string) => parts.find((item) => item.type === name)?.value ?? ''
  return `${part('year')}-${part('month')}-${part('day')}`
}

function addDays(date: string, days: number) {
  const result = new Date(`${date}T00:00:00Z`)
  result.setUTCDate(result.getUTCDate() + days)
  return result.toISOString().slice(0, 10)
}

export function EpgView({ isAdmin, hasActiveAccount = false }: { isAdmin: boolean; hasActiveAccount?: boolean }) {
  const [channels, setChannels] = useState<Channel[]>([])
  const [status, setStatus] = useState<Status | null>(null)
  const [latest, setLatest] = useState<BackgroundJob | null>(null)
  const [rows, setRows] = useState<PageResponse<Row | IgnoredRow> | null>(null)
  const [coverage, setCoverage] = useState<Coverage[]>([])
  const [from, setFrom] = useState(sofiaToday)
  const [to, setTo] = useState(() => addDays(sofiaToday(), 6))
  const [channel, setChannel] = useState('')
  const [type, setType] = useState('movie')
  const [search, setSearch] = useState('')
  const [debouncedSearch, setDebouncedSearch] = useState('')
  const [page, setPage] = useState(1)
  const [version, setVersion] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [bulkError, setBulkError] = useState<string | null>(null)
  const [selected, setSelected] = useState<Row | null>(null)
  const [selectedIds, setSelectedIds] = useState<Set<number>>(() => new Set())
  const [showIgnored, setShowIgnored] = useState(false)
  const [bulkType, setBulkType] = useState('')
  const [bulkBusy, setBulkBusy] = useState(false)
  const [loadedKey, setLoadedKey] = useState('')
  const [airings, setAirings] = useState<Airing[] | null>(null)
  const [editingType, setEditingType] = useState(false)
  const dialogRef = useRef<HTMLDialogElement>(null)
  const [now, setNow] = useState(() => Date.now())
  const [showCoverage, setShowCoverage] = useState(false)
  const [showHistory, setShowHistory] = useState(false)
  const [history, setHistory] = useState<PageResponse<BackgroundJob> | null>(null)
  const [historyPage, setHistoryPage] = useState(1)
  const [events, setEvents] = useState<BackgroundJobEvents | null>(null)
  const [eventJob, setEventJob] = useState<number | null>(null)
  const [warning, setWarning] = useState<string | null>(null)
  const range = queryString({ from, to })
  const requestKey = JSON.stringify([from, to, channel, type, debouncedSearch, page, version, isAdmin, showIgnored])

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 60000)
    return () => window.clearInterval(timer)
  }, [])

  useEffect(() => {
    const timer = window.setTimeout(() => setDebouncedSearch(search), 350)
    return () => window.clearTimeout(timer)
  }, [search])

  useEffect(() => {
    let active = true
    const query = queryString({ from, to, channelId: channel, type, search: debouncedSearch, page, pageSize: 100, groupByTitle: 'true' })
    Promise.all([
      requestJson<Channel[]>('/epg/channels'), requestJson<Status>('/epg/status'),
      requestJson<PageResponse<Row | IgnoredRow>>(showIgnored ? `/epg/ignored-titles?page=${page}&pageSize=100` : `/epg/summary?${query}`), requestJson<Coverage[]>(`/epg/coverage?${range}`),
      isAdmin ? requestJson<BackgroundJob | undefined>('/background-jobs/epg-refresh/latest') : Promise.resolve(undefined),
    ]).then(([nextChannels, nextStatus, nextRows, nextCoverage, nextLatest]) => {
      if (!active) return
      if (page > 1 && page > nextRows.totalPages) { setPage(Math.max(nextRows.totalPages, 1)); return }
      setSelectedIds((previous) => new Set([...previous].filter((id) => nextRows.items.some((row) => row.titleId === id))))
      setChannels(nextChannels); setStatus(nextStatus); setRows(nextRows); setCoverage(nextCoverage); setLatest(nextLatest ?? null); setError(null); setLoadedKey(requestKey)
    }).catch((failure: unknown) => { if (active) { setRows(null); setLoadedKey(requestKey); setError(failure instanceof Error ? failure.message : 'Грешка при зареждане.') } })
    return () => { active = false }
  }, [from, to, channel, type, debouncedSearch, page, version, range, isAdmin, showIgnored, requestKey])

  useEffect(() => {
    if (!status?.currentStatus) return
    const timer = window.setInterval(() => setVersion((value) => value + 1), 5000)
    return () => window.clearInterval(timer)
  }, [status?.currentStatus])

  useEffect(() => {
    if (!selected) return
    let active = true
    requestJson<Airing[]>(`/epg/titles/${selected.titleId}/airings?${queryString({ from, to, channelId: channel })}`)
      .then((result) => { if (active) setAirings(result) })
      .catch((failure: unknown) => { if (active) { setAirings([]); setError(failure instanceof Error ? failure.message : 'Грешка при зареждане.') } })
    return () => { active = false }
  }, [selected, from, to, channel, version])

  useEffect(() => {
    if (selected && dialogRef.current && !dialogRef.current.open) dialogRef.current.showModal()
  }, [selected])

  useEffect(() => {
    if (!showHistory || !isAdmin) return
    let active = true
    requestJson<PageResponse<BackgroundJob>>(`/background-jobs/epg-refresh/history?page=${historyPage}&pageSize=10`)
      .then((result) => { if (active) setHistory(result) })
      .catch((failure: unknown) => { if (active) setError(failure instanceof Error ? failure.message : 'Грешка при зареждане.') })
    return () => { active = false }
  }, [showHistory, historyPage, version, isAdmin])

  async function refresh() {
    try { await requestJson('/background-jobs/epg-refresh', { method: 'POST' }); setVersion((value) => value + 1) }
    catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Обновяването не започна.') }
  }

  async function classify(row: Row, value: string) {
    try {
      const result = await requestJson<{ recognitionConflict: boolean }>(`/epg/titles/${row.titleId}/classification`, {
        method: 'PATCH', body: JSON.stringify({ channelId: row.channelId, type: value === 'auto' ? null : value }),
      })
      setWarning(result.recognitionConflict ? 'Типът е запазен, но има конфликт при разпознаването на бъдещи излъчвания.' : null)
      setEditingType(false)
      if (value === 'auto') setSelected(null)
      else setSelected({ ...row, type: value })
      setVersion((current) => current + 1)
    } catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Типът не бе запазен.') }
  }

  async function applyBulk(action: 'ignore' | 'restore' | 'classify') {
    const chosen = rows?.items.filter((row) => selectedIds.has(row.titleId)) ?? []
    if (!chosen.length || bulkBusy || (action === 'classify' && !bulkType)) return
    setBulkBusy(true); setBulkError(null); setError(null); setWarning(null)
    const succeeded = new Set<number>()
    let firstFailure: unknown = null
    let conflicts = 0
    try {
      if (action === 'ignore') {
        await requestJson('/epg/ignored-titles', { method: 'POST', body: JSON.stringify({ titleIds: chosen.map((row) => row.titleId) }) })
        chosen.forEach((row) => succeeded.add(row.titleId))
      } else {
        for (const row of chosen) {
          try {
            if (action === 'restore') await requestJson(`/epg/ignored-titles/${row.titleId}`, { method: 'DELETE' })
            else if ('channelId' in row) {
              const result = await requestJson<{ recognitionConflict: boolean }>(`/epg/titles/${row.titleId}/classification`, {
                method: 'PATCH', body: JSON.stringify({ channelId: row.channelId, type: bulkType === 'auto' ? null : bulkType }),
              })
              if (result.recognitionConflict) conflicts++
            } else continue
            succeeded.add(row.titleId)
          } catch (failure: unknown) { firstFailure ??= failure }
        }
      }
    } catch (failure: unknown) { firstFailure = failure }
    setSelectedIds((previous) => new Set([...previous].filter((id) => !succeeded.has(id))))
    if (succeeded.size) setVersion((current) => current + 1)
    if (conflicts) setWarning(`Типът е запазен, но ${conflicts} заглавия имат конфликт при разпознаването на бъдещи излъчвания.`)
    if (firstFailure) setBulkError(`${chosen.length - succeeded.size} заглавия не бяха обработени. ${firstFailure instanceof Error ? firstFailure.message : 'Опитайте отново.'}`)
    setBulkBusy(false)
  }

  async function loadEvents(id: number, afterId = 0) {
    try {
      const result = await requestJson<BackgroundJobEvents>(`/background-jobs/${id}/events?afterId=${afterId}&pageSize=50`)
      setEvents((previous) => afterId && previous ? { ...result, items: [...previous.items, ...result.items] } : result)
      setEventJob(id)
    } catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Грешка при зареждане на събитията.') }
  }

  const name = (id: number) => channels.find((item) => item.id === id)?.name ?? String(id)
  const changeFilter = (callback: () => void) => { if (bulkBusy) return; callback(); setPage(1); setSelected(null); setSelectedIds(new Set()); setBulkError(null) }
  const showSevenDays = () => changeFilter(() => { const today = sofiaToday(); setFrom(today); setTo(addDays(today, 6)) })
  const selectable = isAdmin || hasActiveAccount
  const rowsBusy = bulkBusy || loadedKey !== requestKey || (!showIgnored && search !== debouncedSearch)
  const allSelected = Boolean(rows?.items.length && rows.items.every((row) => selectedIds.has(row.titleId)))
  const toggleSelection = (id: number) => setSelectedIds((previous) => {
    const next = new Set(previous)
    if (next.has(id)) next.delete(id); else next.add(id)
    return next
  })

  return <section className="epg-view">
    <div className="epg-toolbar">
      <div className="epg-status" role="status">
        {status && !status.hasData && <strong>Още няма заредена програма</strong>}
        {status?.lastAttemptStatus && status.lastAttemptStatus !== 'succeeded' && <strong className="epg-status-warning">{statusLabels[status.lastAttemptStatus] ?? status.lastAttemptStatus}</strong>}
        {status?.currentStatus && <strong>{statusLabels[status.currentStatus] ?? status.currentStatus}</strong>}
        {status?.lastAppliedAt && <span>Обновена: {timeFormat.format(new Date(status.lastAppliedAt))}</span>}
        <details><summary>Подробности</summary><div className="epg-status-details">
          {status?.lastAppliedAt && <span>Последно приложено обновяване: {timeFormat.format(new Date(status.lastAppliedAt))}</span>}
          {status?.lastSuccessfulAt && <span>Последен успешен импорт: {timeFormat.format(new Date(status.lastSuccessfulAt))}</span>}
          {status?.lastAttemptAt && <span>Последен опит: {timeFormat.format(new Date(status.lastAttemptAt))}</span>}
        </div></details>
      </div>
      <div className="epg-actions">{hasActiveAccount && <button aria-pressed={showIgnored} className="button button-secondary" disabled={bulkBusy} onClick={() => changeFilter(() => setShowIgnored(!showIgnored))} type="button">{showIgnored ? 'Програма' : 'Игнорирани'}</button>}<button className="button button-secondary" onClick={() => setShowCoverage(!showCoverage)} type="button">Покритие</button>{isAdmin && <button className="button button-secondary" onClick={() => setShowHistory(!showHistory)} type="button">Диагностика</button>}{isAdmin && <button aria-label="Обнови програмата" className="button button-secondary epg-icon-button" disabled={latest?.status === 'queued' || latest?.status === 'running'} onClick={() => { void refresh() }} title="Обнови програмата" type="button"><RefreshCw size={16} /></button>}</div>
    </div>
    {error && <p className="form-error" role="alert">{error}</p>}
    {bulkError && <p className="form-error" role="alert">{bulkError}</p>}
    {warning && !selected && <p className="form-error" role="alert">{warning}</p>}
    {!showIgnored && <><div className="epg-filter-bar">
      <div aria-label="Тип" className="epg-type-filters" role="group">{Object.entries(typeFilters).map(([value, label]) => <button aria-pressed={type === value} className={type === value ? 'is-active' : ''} disabled={bulkBusy} key={value} onClick={() => changeFilter(() => setType(value))} type="button">{label}</button>)}</div>
      <label className="field epg-search"><span className="field-label">Търси заглавие</span><input disabled={bulkBusy} type="search" placeholder="Търси заглавие" value={search} onChange={(event) => changeFilter(() => setSearch(event.target.value))} /></label>
    </div>
    <div className="epg-filters">
      <button className="epg-period-button" disabled={bulkBusy} onClick={showSevenDays} type="button">Следващите 7 дни</button>
      <label className="field"><span className="field-label">От</span><input disabled={bulkBusy} type="date" value={from} max={to || undefined} onChange={(event) => changeFilter(() => setFrom(event.target.value))} /></label>
      <label className="field"><span className="field-label">До</span><input disabled={bulkBusy} type="date" value={to} min={from || undefined} onChange={(event) => changeFilter(() => setTo(event.target.value))} /></label>
      <label className="field"><span className="field-label">Канал</span><select disabled={bulkBusy} value={channel} onChange={(event) => changeFilter(() => setChannel(event.target.value))}><option value="">Всички канали</option>{channels.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>
    </div></>}
    {showCoverage && <div className="epg-coverage"><h2>Покритие</h2><div className="epg-coverage-grid">{coverage.map((item) => <div key={`${item.channelId}-${item.date}`}><strong>{name(item.channelId)}</strong><span>{item.date}</span><span>{item.status === 'available' ? 'Пълно' : item.status === 'partial' ? 'Частично' : 'Без данни'}{item.fromPreviousRefresh ? ' · От предишно обновяване' : ''}{item.rejectedCount ? ` · Пропуснати: ${item.rejectedCount}` : ''}</span></div>)}</div></div>}
    {showHistory && isAdmin && <section className="epg-history"><h2>Диагностика</h2>{history?.items.map((job) => <div className="epg-history-row" key={job.id}><div><span>#{job.id} · {timeFormat.format(new Date(job.enqueuedAt))} · {statusLabels[job.status] ?? job.status} · {job.trigger}</span>{job.resultSummary && <details><summary>Резултат</summary><dl>{Object.entries(job.resultSummary).map(([key, value]) => <Fragment key={key}><dt>{key}</dt><dd>{typeof value === 'object' ? JSON.stringify(value) : String(value)}</dd></Fragment>)}</dl></details>}</div><button className="button button-secondary" onClick={() => { void loadEvents(job.id) }} type="button">Събития</button></div>)}{history && <Pagination page={history} onPageChange={setHistoryPage} />}{eventJob && events && <div><h3>Опит #{eventJob}</h3>{events.items.map((item) => <div key={item.id}><p>{timeFormat.format(new Date(item.occurredAt))} · {item.message}</p>{item.data && <details><summary>Подробности</summary><pre>{JSON.stringify(item.data, null, 2)}</pre></details>}</div>)}{events.items.length > 0 && <button className="button button-secondary" onClick={() => { void loadEvents(eventJob, events.nextAfterId) }} type="button">Още събития</button>}</div>}</section>}
    <div className="epg-results-heading"><strong>{showIgnored ? 'Игнорирани заглавия' : 'Програма'}</strong>{rows && <span>{rows.totalCount} заглавия</span>}</div>
    {selectable && rows && rows.items.length > 0 && <div className="epg-bulk-actions">
      <label><input checked={allSelected} disabled={rowsBusy} onChange={() => setSelectedIds(allSelected ? new Set() : new Set(rows.items.map((row) => row.titleId)))} type="checkbox" /> Избери всички на страницата</label>
      <span>{selectedIds.size} избрани</span>
      {showIgnored ? <button className="button button-secondary" disabled={!selectedIds.size || rowsBusy} onClick={() => { void applyBulk('restore') }} type="button">Възстанови</button> : <>
        {hasActiveAccount && <button className="button button-secondary" disabled={!selectedIds.size || rowsBusy} onClick={() => { void applyBulk('ignore') }} type="button">Игнорирай</button>}
        {isAdmin && <><select aria-label="Тип за избраните заглавия" disabled={!selectedIds.size || rowsBusy} value={bulkType} onChange={(event) => setBulkType(event.target.value)}><option value="">Избери тип</option><option value="auto">Автоматичен</option>{Object.entries(typeLabels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select><button className="button button-secondary" disabled={!selectedIds.size || !bulkType || rowsBusy} onClick={() => { void applyBulk('classify') }} type="button">Промени тип</button></>}
      </>}
    </div>}
    <div className={`epg-list${selectable ? ' epg-selectable' : ''}`} role="list" aria-label="Заглавия">
      {!showIgnored && <div className="epg-list-heading" aria-hidden="true"><span>Заглавие</span><span>Най-близко излъчване</span><span>Канал</span><span>Още</span></div>}
      {rows?.items.map((row) => <div className="epg-list-item" key={row.titleId} role="listitem">{selectable && <label className="epg-row-check"><input aria-label={`Избери ${row.title}`} checked={selectedIds.has(row.titleId)} disabled={rowsBusy} onChange={() => toggleSelection(row.titleId)} type="checkbox" /></label>}{'channelId' in row ? <button className="epg-row" disabled={rowsBusy} onClick={() => { setAirings(null); setEditingType(false); setWarning(null); setSelected(row) }} type="button">
        <span className="epg-row-title"><strong>{row.title}</strong>{!type && <span className="epg-row-type">{typeLabels[row.type] ?? row.type}</span>}{row.hasUnconfirmed && <span className="epg-badge">Непотвърдени</span>}{coverage.some((item) => item.channelId === row.channelId && item.fromPreviousRefresh) && <span className="epg-badge">От предишно обновяване</span>}</span>
        <span className="epg-row-date">{listDateFormat.format(new Date(row.nextStartsAt))}{new Date(row.nextStartsAt).getTime() < now && <span className="epg-past"> · започнало</span>}</span><span className="epg-row-channel">{name(row.channelId)}</span><span className="epg-row-more">{row.hasUnconfirmed ? `${row.airingCount} потв.` : row.airingCount > 1 ? `+${row.airingCount - 1}` : ''}<ChevronRight aria-hidden="true" size={16} /></span>
      </button> : <div className="epg-ignored-row"><strong>{row.title}</strong><span>{typeLabels[row.type] ?? row.type}</span></div>}</div>)}
    </div>
    {rows && rows.items.length === 0 && <p>{showIgnored ? 'Няма игнорирани заглавия.' : search || type ? 'Няма съвпадения по избраните филтри.' : 'Няма програма за избрания период.'}</p>}
    {rows && <Pagination page={rows} onPageChange={(nextPage) => { if (!bulkBusy) { setSelectedIds(new Set()); setRows(null); setBulkError(null); setPage(nextPage) } }} />}
    {selected && <dialog aria-labelledby="epg-dialog-title" className="epg-dialog" onCancel={() => setSelected(null)} onClick={(event) => { if (event.target === event.currentTarget) setSelected(null) }} ref={dialogRef}>
      <header className="epg-dialog-header"><div><span className="epg-dialog-kicker">ТВ ПРОГРАМА</span><h2 id="epg-dialog-title">{selected.title}</h2><div className="epg-classification"><span>Тип: <strong>{typeLabels[selected.type] ?? selected.type}</strong></span>{isAdmin && !editingType && <button aria-label={`Промени тип за ${selected.title}`} className="epg-edit-button" onClick={() => setEditingType(true)} title="Промени тип" type="button"><Pencil size={15} /></button>}{isAdmin && editingType && <select aria-label={`Промени тип за ${selected.title}`} defaultValue="" onChange={(event) => { if (event.target.value) void classify(selected, event.target.value) }}><option value="" disabled>Избери тип</option><option value="auto">Автоматичен</option>{Object.entries(typeLabels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select>}</div></div><button aria-label="Затвори" autoFocus className="epg-close" onClick={() => setSelected(null)} title="Затвори" type="button"><X size={20} /></button></header>
      <div className="epg-dialog-body">{warning && <p className="form-error" role="alert">{warning}</p>}{error && <p className="form-error" role="alert">{error}</p>}<div className="epg-airings-heading"><h3>Излъчвания</h3><span>{selected.airingCount} потвърдени</span></div>
        {airings === null ? <p role="status">Зареждане...</p> : airings.length === 0 ? <p>Няма излъчвания за избрания период.</p> : <ul className="epg-airings">{airings.map((item) => <li key={item.id}><div className="epg-airing-main"><div><strong>{dateFormat.format(new Date(item.startsAt))}</strong><span>{clockFormat.format(new Date(item.startsAt))}{item.endsAt && <> – {clockFormat.format(new Date(item.endsAt))}</>}</span></div><span className="epg-channel-name">{name(item.channelId)}</span></div>{item.seasonNumber !== null && <p>Сезон {item.seasonNumber}{item.episodeNumber !== null && <>, епизод {item.episodeNumber}</>}</p>}{item.status === 'unconfirmed' && <p className="epg-badge">Непотвърдено</p>}{item.description && <details><summary>Описание</summary><p>{item.description}</p></details>}</li>)}</ul>}
      </div>
    </dialog>}
  </section>
}