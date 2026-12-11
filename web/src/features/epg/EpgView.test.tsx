import { cleanup, fireEvent, render, screen } from '@testing-library/react'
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
})