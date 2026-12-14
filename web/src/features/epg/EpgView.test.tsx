import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { requestJson } from '../../api/client'
import { EpgView } from './EpgView'

vi.mock('../../api/client', () => ({ requestJson: vi.fn() }))

const page = { items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0 }
const baseStatus = { hasData: false, lastAttemptStatus: null, lastAttemptAt: null, lastAppliedAt: null, lastSuccessfulAt: null, currentStatus: null }
let status: typeof baseStatus | Record<string, unknown> = baseStatus
let coverage: unknown[] = []

beforeEach(() => {
  status = baseStatus
  coverage = []
  vi.mocked(requestJson).mockImplementation(async (path) => {
    if (path === '/epg/channels') return [{ id: 1, name: 'bTV', isActive: true }] as never
    if (path === '/epg/status') return status as never
    if (path.startsWith('/epg/summary')) return page as never
    if (path.startsWith('/epg/coverage')) return coverage as never
    return undefined as never
  })
})
afterEach(() => { cleanup(); vi.clearAllMocks() })

describe('EPG view status', () => {
  it('shows the initial empty state', async () => {
    render(<EpgView isAdmin={false} />)
    expect(await screen.findByText('Още няма заредена програма')).toBeTruthy()
  })

  it.each([['failed', 'Неуспешен опит'], ['partial', 'Частично обновена']])('shows %s attempts', async (value, label) => {
    status = { ...baseStatus, hasData: true, lastAttemptStatus: value }
    render(<EpgView isAdmin={false} />)
    expect(await screen.findByText(label)).toBeTruthy()
  })

  it('distinguishes the last applied and fully successful imports', async () => {
    status = { ...baseStatus, hasData: true, lastAttemptStatus: 'partial', lastAppliedAt: '2026-12-12T10:00:00Z', lastSuccessfulAt: '2026-12-11T10:00:00Z' }
    render(<EpgView isAdmin={false} />)
    expect(await screen.findByText(/Последно приложено обновяване:/)).toBeTruthy()
    expect(screen.getByText(/Последен успешен импорт:/)).toBeTruthy()
  })

  it('shows stale coverage and channels with no data', async () => {
    status = { ...baseStatus, hasData: true }
    coverage = [
      { channelId: 1, date: '2026-12-12', status: 'partial', fromPreviousRefresh: true, rejectedCount: 0 },
      { channelId: 1, date: '2026-12-13', status: 'none', fromPreviousRefresh: false, rejectedCount: 0 },
    ]
    render(<EpgView isAdmin={false} />)
    fireEvent.click(screen.getByRole('button', { name: 'Покритие' }))
    expect(await screen.findByText(/От предишно обновяване/)).toBeTruthy()
    expect(screen.getByText('Без данни')).toBeTruthy()
  })

  it('defaults to movies for seven days and switches type filters', async () => {
    render(<EpgView isAdmin={false} />)
    await waitFor(() => expect(vi.mocked(requestJson).mock.calls.some(([path]) => path.includes('groupByTitle=true'))).toBe(true))
    const request = vi.mocked(requestJson).mock.calls.find(([path]) => path.startsWith('/epg/summary'))![0]
    const params = new URLSearchParams(request.split('?')[1])
    expect(params.get('type')).toBe('movie')
    expect(params.get('pageSize')).toBe('100')
    expect((Date.parse(`${params.get('to')}T00:00:00Z`) - Date.parse(`${params.get('from')}T00:00:00Z`)) / 86400000).toBe(6)
    fireEvent.click(screen.getByRole('button', { name: 'Предавания' }))
    await waitFor(() => expect(vi.mocked(requestJson).mock.calls.some(([path]) => path.startsWith('/epg/summary') && path.includes('type=show'))).toBe(true))
  })

  it('shows all channel airings and edits classification in the panel', async () => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value(this: HTMLDialogElement) { this.setAttribute('open', '') } })
    vi.mocked(requestJson).mockImplementation(async (path, options) => {
      if (path === '/epg/channels') return [{ id: 1, name: 'bTV', isActive: true }, { id: 2, name: 'Nova TV', isActive: true }] as never
      if (path === '/epg/status') return { ...baseStatus, hasData: true } as never
      if (path.startsWith('/epg/summary')) return { ...page, totalCount: 1, totalPages: 1, items: [{ channelId: 1, titleId: 5, title: 'Филм', type: 'movie', airingCount: 2, hasUnconfirmed: false, nextStartsAt: '2026-12-14T18:00:00Z' }] } as never
      if (path.startsWith('/epg/coverage')) return [] as never
      if (path.endsWith('/classification') && options?.method === 'PATCH') return { recognitionConflict: false } as never
      if (path.startsWith('/epg/titles/5/airings')) return [
        { id: 10, channelId: 1, startsAt: '2026-12-14T18:00:00Z', endsAt: null, seasonNumber: null, episodeNumber: null, description: 'История', status: 'active' },
        { id: 11, channelId: 2, startsAt: '2026-12-15T18:00:00Z', endsAt: null, seasonNumber: null, episodeNumber: null, description: null, status: 'active' },
      ] as never
      return undefined as never
    })
    render(<EpgView isAdmin />)
    fireEvent.click(await screen.findByRole('button', { name: /Филм.*bTV/ }))
    const dialog = await screen.findByRole('dialog', { name: 'Филм' })
    expect(await within(dialog).findByText('Nova TV')).toBeTruthy()
    expect(within(dialog).getByText('bTV')).toBeTruthy()
    expect(vi.mocked(requestJson).mock.calls.find(([path]) => path.startsWith('/epg/titles/5/airings'))![0]).not.toContain('channelId=')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Промени тип за Филм' }))
    fireEvent.change(within(dialog).getByRole('combobox', { name: 'Промени тип за Филм' }), { target: { value: 'show' } })
    await waitFor(() => expect(vi.mocked(requestJson).mock.calls.some(([path, options]) => path.endsWith('/classification') && options?.body === JSON.stringify({ channelId: 1, type: 'show' }))).toBe(true))
    expect(await within(dialog).findByText('Предаване')).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Затвори' }))
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('ignores selected titles and restores them from the personal list', async () => {
    const items = [
      { channelId: 1, titleId: 5, title: 'Първи филм', type: 'movie', airingCount: 1, hasUnconfirmed: false, nextStartsAt: '2026-12-14T18:00:00Z' },
      { channelId: 1, titleId: 6, title: 'Втори филм', type: 'movie', airingCount: 1, hasUnconfirmed: false, nextStartsAt: '2026-12-14T19:00:00Z' },
    ]
    vi.mocked(requestJson).mockImplementation(async (path) => {
      if (path === '/epg/channels') return [{ id: 1, name: 'bTV', isActive: true }] as never
      if (path === '/epg/status') return { ...baseStatus, hasData: true } as never
      if (path.startsWith('/epg/summary')) return { ...page, items, totalCount: 2, totalPages: 1 } as never
      if (path.startsWith('/epg/ignored-titles?')) return { ...page, items: items.map(({ titleId, title, type }) => ({ titleId, title, type })), totalCount: 2, totalPages: 1 } as never
      if (path.startsWith('/epg/coverage')) return [] as never
      return undefined as never
    })
    render(<EpgView isAdmin hasActiveAccount />)
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Избери всички на страницата' }))
    expect(screen.getByText('2 избрани')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Игнорирай' }))
    await waitFor(() => expect(vi.mocked(requestJson).mock.calls.some(([path, options]) => path === '/epg/ignored-titles' && options?.body === JSON.stringify({ titleIds: [5, 6] }))).toBe(true))
    await waitFor(() => expect(screen.getByText('0 избрани')).toBeTruthy())
    fireEvent.click(screen.getByRole('button', { name: 'Игнорирани' }))
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Избери Първи филм' }))
    fireEvent.click(screen.getByRole('button', { name: 'Възстанови' }))
    await waitFor(() => expect(vi.mocked(requestJson).mock.calls.some(([path, options]) => path === '/epg/ignored-titles/5' && options?.method === 'DELETE')).toBe(true))
  })

  it('keeps failed classification selections and reports conflicts', async () => {
    const items = [5, 6].map((titleId) => ({ channelId: 1, titleId, title: `Филм ${titleId}`, type: 'movie', airingCount: 1, hasUnconfirmed: false, nextStartsAt: '2026-12-14T18:00:00Z' }))
    vi.mocked(requestJson).mockImplementation(async (path) => {
      if (path === '/epg/channels') return [{ id: 1, name: 'bTV', isActive: true }] as never
      if (path === '/epg/status') return { ...baseStatus, hasData: true } as never
      if (path.startsWith('/epg/summary')) return { ...page, items, totalCount: 2, totalPages: 1 } as never
      if (path.startsWith('/epg/coverage')) return [] as never
      if (path === '/epg/titles/5/classification') return { recognitionConflict: true } as never
      if (path === '/epg/titles/6/classification') throw new Error('Временна грешка')
      return undefined as never
    })
    render(<EpgView isAdmin hasActiveAccount />)
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Избери всички на страницата' }))
    fireEvent.change(screen.getByRole('combobox', { name: 'Тип за избраните заглавия' }), { target: { value: 'show' } })
    fireEvent.click(screen.getByRole('button', { name: 'Промени тип' }))
    expect(await screen.findByText(/1 заглавия не бяха обработени/)).toBeTruthy()
    expect(screen.getByText(/конфликт при разпознаването/)).toBeTruthy()
    expect((screen.getByRole('checkbox', { name: 'Избери Филм 5' }) as HTMLInputElement).checked).toBe(false)
    expect((screen.getByRole('checkbox', { name: 'Избери Филм 6' }) as HTMLInputElement).checked).toBe(true)
    expect(vi.mocked(requestJson).mock.calls.some(([path, options]) => path === '/epg/titles/5/classification' && options?.body === JSON.stringify({ channelId: 1, type: 'show' }))).toBe(true)
  })

  it('does not offer personal ignore without an active account', async () => {
    render(<EpgView isAdmin />)
    await screen.findByText('Още няма заредена програма')
    expect(screen.queryByRole('button', { name: 'Игнорирани' })).toBeNull()
  })
})