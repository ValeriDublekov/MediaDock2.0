import { Fragment, useEffect, useState } from 'react'
import { ChevronDown, ChevronRight, RefreshCw } from 'lucide-react'
import { requestJson } from '../../api/client'
import type { BackgroundJob, BackgroundJobEvents, PageResponse } from '../../api/types'
import { Pagination } from '../../components/Pagination'
import './epg.css'

type Channel = { id: number; name: string; isActive: boolean }
type Row = { channelId: number; titleId: number; title: string; type: string; airingCount: number; hasUnconfirmed: boolean }
type Airing = { id: number; startsAt: string; endsAt: string | null; seasonNumber: number | null; episodeNumber: number | null; description: string | null; status: string }
type Coverage = { channelId: number; date: string; status: 'none' | 'partial' | 'available'; fromPreviousRefresh: boolean; rejectedCount: number }
type Status = { hasData: boolean; lastAttemptStatus: string | null; lastAttemptAt: string | null; lastAppliedAt: string | null; lastSuccessfulAt: string | null; currentStatus: string | null }

const timeFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', dateStyle: 'medium', timeStyle: 'short' })
const dateFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', dateStyle: 'medium' })
const clockFormat = new Intl.DateTimeFormat('bg-BG', { timeZone: 'Europe/Sofia', hour: '2-digit', minute: '2-digit', timeZoneName: 'shortOffset' })
const typeLabels: Record<string, string> = { movie: 'Филм', series: 'Сериал', show: 'Предаване' }
const statusLabels: Record<string, string> = { queued: 'В опашка', running: 'Обновява се', succeeded: 'Успешно', partial: 'Частично обновена', failed: 'Неуспешен опит', interrupted: 'Прекъснат опит' }

function queryString(values: Record<string, string | number>) {
  const query = new URLSearchParams()
  Object.entries(values).forEach(([key, value]) => { if (value !== '') query.set(key, String(value)) })
  return query.toString()
}

export function EpgView({ isAdmin }: { isAdmin: boolean }) {
  const [channels, setChannels] = useState<Channel[]>([])
  const [status, setStatus] = useState<Status | null>(null)
  const [latest, setLatest] = useState<BackgroundJob | null>(null)
  const [rows, setRows] = useState<PageResponse<Row> | null>(null)
  const [coverage, setCoverage] = useState<Coverage[]>([])
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [channel, setChannel] = useState('')
  const [type, setType] = useState('')
  const [search, setSearch] = useState('')
  const [debouncedSearch, setDebouncedSearch] = useState('')
  const [page, setPage] = useState(1)
  const [version, setVersion] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [selected, setSelected] = useState<Row | null>(null)
  const [airings, setAirings] = useState<Airing[]>([])
  const [showCoverage, setShowCoverage] = useState(false)
  const [showHistory, setShowHistory] = useState(false)
  const [history, setHistory] = useState<PageResponse<BackgroundJob> | null>(null)
  const [historyPage, setHistoryPage] = useState(1)
  const [events, setEvents] = useState<BackgroundJobEvents | null>(null)
  const [eventJob, setEventJob] = useState<number | null>(null)
  const [warning, setWarning] = useState<string | null>(null)
  const range = queryString({ from, to })

  useEffect(() => {
    const timer = window.setTimeout(() => setDebouncedSearch(search), 350)
    return () => window.clearTimeout(timer)
  }, [search])

  useEffect(() => {
    let active = true
    const query = queryString({ from, to, channelId: channel, type, search: debouncedSearch, page, pageSize: 25 })
    Promise.all([
      requestJson<Channel[]>('/epg/channels'), requestJson<Status>('/epg/status'),
      requestJson<PageResponse<Row>>(`/epg/summary?${query}`), requestJson<Coverage[]>(`/epg/coverage?${range}`),
      isAdmin ? requestJson<BackgroundJob | undefined>('/background-jobs/epg-refresh/latest') : Promise.resolve(undefined),
    ]).then(([nextChannels, nextStatus, nextRows, nextCoverage, nextLatest]) => {
      if (!active) return
      setChannels(nextChannels); setStatus(nextStatus); setRows(nextRows); setCoverage(nextCoverage); setLatest(nextLatest ?? null); setError(null)
    }).catch((failure: unknown) => { if (active) setError(failure instanceof Error ? failure.message : 'Грешка при зареждане.') })
    return () => { active = false }
  }, [from, to, channel, type, debouncedSearch, page, version, range, isAdmin])

  useEffect(() => {
    if (!status?.currentStatus) return
    const timer = window.setInterval(() => setVersion((value) => value + 1), 5000)
    return () => window.clearInterval(timer)
  }, [status?.currentStatus])

  useEffect(() => {
    if (!selected) return
    let active = true
    requestJson<Airing[]>(`/epg/titles/${selected.titleId}/airings?${queryString({ from, to, channelId: selected.channelId })}`)
      .then((result) => { if (active) setAirings(result) })
      .catch((failure: unknown) => { if (active) setError(failure instanceof Error ? failure.message : 'Грешка при зареждане.') })
    return () => { active = false }
  }, [selected, from, to, version])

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
      setVersion((current) => current + 1)
    } catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Типът не бе запазен.') }
  }

  async function loadEvents(id: number, afterId = 0) {
    try {
      const result = await requestJson<BackgroundJobEvents>(`/background-jobs/${id}/events?afterId=${afterId}&pageSize=50`)
      setEvents((previous) => afterId && previous ? { ...result, items: [...previous.items, ...result.items] } : result)
      setEventJob(id)
    } catch (failure: unknown) { setError(failure instanceof Error ? failure.message : 'Грешка при зареждане на събитията.') }
  }

  const name = (id: number) => channels.find((item) => item.id === id)?.name ?? String(id)
  const changeFilter = (callback: () => void) => { callback(); setPage(1); setSelected(null) }

  return <section className="epg-view">
    <div className="epg-toolbar">
      <div className="epg-status" role="status">
        {status && !status.hasData && <strong>Още няма заредена програма</strong>}
        {status?.lastAttemptStatus && status.lastAttemptStatus !== 'succeeded' && <strong>{statusLabels[status.lastAttemptStatus] ?? status.lastAttemptStatus}</strong>}
        {status?.lastAppliedAt && <span>Последно приложено обновяване: {timeFormat.format(new Date(status.lastAppliedAt))}</span>}
        {status?.lastSuccessfulAt && <span>Последен успешен импорт: {timeFormat.format(new Date(status.lastSuccessfulAt))}</span>}
        {status?.lastAttemptAt && <span>Последен опит: {timeFormat.format(new Date(status.lastAttemptAt))}</span>}
        {status?.currentStatus && <span>{statusLabels[status.currentStatus] ?? status.currentStatus}</span>}
      </div>
      {isAdmin && <button className="button" disabled={latest?.status === 'queued' || latest?.status === 'running'} onClick={() => { void refresh() }} type="button"><RefreshCw size={16} /> Обнови програмата</button>}
    </div>
    {error && <p className="form-error" role="alert">{error}</p>}
    {warning && <p className="form-error" role="alert">{warning}</p>}
    <div className="epg-filters">
      <label className="field">От<input type="date" value={from} onChange={(event) => changeFilter(() => setFrom(event.target.value))} /></label>
      <label className="field">До<input type="date" value={to} onChange={(event) => changeFilter(() => setTo(event.target.value))} /></label>
      <label className="field">Канал<select value={channel} onChange={(event) => changeFilter(() => setChannel(event.target.value))}><option value="">Всички канали</option>{channels.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>
      <label className="field">Тип<select value={type} onChange={(event) => changeFilter(() => setType(event.target.value))}><option value="">Всички типове</option>{Object.entries(typeLabels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select></label>
      <label className="field">Заглавие<input type="search" value={search} onChange={(event) => changeFilter(() => setSearch(event.target.value))} /></label>
    </div>
    <div className="epg-actions"><button className="button button-secondary" onClick={() => setShowCoverage(!showCoverage)} type="button">Покритие</button>{isAdmin && <button className="button button-secondary" onClick={() => setShowHistory(!showHistory)} type="button">Диагностика</button>}</div>
    {showCoverage && <div className="epg-coverage"><h2>Покритие</h2><div className="epg-coverage-grid">{coverage.map((item) => <div key={`${item.channelId}-${item.date}`}><strong>{name(item.channelId)}</strong><span>{item.date}</span><span>{item.status === 'available' ? 'Пълно' : item.status === 'partial' ? 'Частично' : 'Без данни'}{item.fromPreviousRefresh ? ' · От предишно обновяване' : ''}{item.rejectedCount ? ` · Пропуснати: ${item.rejectedCount}` : ''}</span></div>)}</div></div>}
    {showHistory && isAdmin && <section className="epg-history"><h2>Диагностика</h2>{history?.items.map((job) => <div className="epg-history-row" key={job.id}><div><span>#{job.id} · {timeFormat.format(new Date(job.enqueuedAt))} · {statusLabels[job.status] ?? job.status} · {job.trigger}</span>{job.resultSummary && <details><summary>Резултат</summary><dl>{Object.entries(job.resultSummary).map(([key, value]) => <Fragment key={key}><dt>{key}</dt><dd>{typeof value === 'object' ? JSON.stringify(value) : String(value)}</dd></Fragment>)}</dl></details>}</div><button className="button button-secondary" onClick={() => { void loadEvents(job.id) }} type="button">Събития</button></div>)}{history && <Pagination page={history} onPageChange={setHistoryPage} />}{eventJob && events && <div><h3>Опит #{eventJob}</h3>{events.items.map((item) => <div key={item.id}><p>{timeFormat.format(new Date(item.occurredAt))} · {item.message}</p>{item.data && <details><summary>Подробности</summary><pre>{JSON.stringify(item.data, null, 2)}</pre></details>}</div>)}{events.items.length > 0 && <button className="button button-secondary" onClick={() => { void loadEvents(eventJob, events.nextAfterId) }} type="button">Още събития</button>}</div>}</section>}
    <div className="epg-table-wrap"><table className="epg-table"><thead><tr><th>Канал</th><th>Заглавие</th><th>Тип</th><th>Излъчвания</th></tr></thead><tbody>
      {rows?.items.map((row) => <Fragment key={`${row.channelId}-${row.titleId}`}><tr><td>{name(row.channelId)}</td><td><button className="epg-title" onClick={() => { setAirings([]); setSelected(selected?.titleId === row.titleId && selected.channelId === row.channelId ? null : row) }} type="button">{selected?.titleId === row.titleId && selected.channelId === row.channelId ? <ChevronDown size={16} /> : <ChevronRight size={16} />}{row.title}</button>{row.hasUnconfirmed && <span className="epg-badge">Непотвърдени</span>}{coverage.some((item) => item.channelId === row.channelId && item.fromPreviousRefresh) && <span className="epg-badge">От предишно обновяване</span>}</td><td>{typeLabels[row.type] ?? row.type}{isAdmin && <select aria-label={`Промени тип за ${row.title}`} value="" onChange={(event) => { void classify(row, event.target.value) }}><option value="" disabled>Промени тип</option><option value="auto">Автоматичен</option>{Object.entries(typeLabels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select>}</td><td>{row.airingCount}</td></tr>
        {selected?.titleId === row.titleId && selected.channelId === row.channelId && <tr><td colSpan={4}><ul className="epg-airings">{airings.map((item) => <li key={item.id}><strong>{dateFormat.format(new Date(item.startsAt))} · {clockFormat.format(new Date(item.startsAt))}</strong>{item.endsAt && <> – {clockFormat.format(new Date(item.endsAt))}</>}{item.seasonNumber !== null && <> · сезон {item.seasonNumber}, епизод {item.episodeNumber}</>}{item.status === 'unconfirmed' && <> · Непотвърдено</>}{item.description && <details><summary>Описание</summary><p>{item.description}</p></details>}</li>)}</ul></td></tr>}</Fragment>)}
    </tbody></table></div>
    {rows && rows.items.length === 0 && <p>{search || type ? 'Няма съвпадения по избраните филтри.' : 'Няма програма за избрания период.'}</p>}
    {rows && <Pagination page={rows} onPageChange={setPage} />}
  </section>
}