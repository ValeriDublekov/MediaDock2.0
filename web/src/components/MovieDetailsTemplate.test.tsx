import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { refreshImdbTitle } from '../api/client'
import { MovieDetailsTemplate } from './MovieDetailsTemplate'

vi.mock('../api/client', () => ({ refreshImdbTitle: vi.fn() }))

afterEach(() => { cleanup(); vi.resetAllMocks() })

const refreshed = {
  imdbId: 'tt1234567', title: 'Updated title', year: 2025, mediaType: 'movie',
  imdbRating: 8.5, imdbVotes: 1234, metascore: 80, genres: ['Drama'], countries: ['Canada'],
  director: 'New director', plot: 'New plot', posterUrl: null, runtime: '100 min',
  awards: 'New award', boxOffice: null,
}

function renderDialog(imdbId: string | null = 'tt1234567', onMetadataRefreshed = vi.fn()) {
  render(<MovieDetailsTemplate eyebrow="TEST" title="Old title" year={2020} posterUrl={null}
    posterLabel="FIL" imdbId={imdbId} imdbRating={5} onClose={() => {}}
    onMetadataRefreshed={onMetadataRefreshed} facts={(metadata) => <div><dt>Metascore</dt><dd>{metadata?.metascore ?? 'Old score'}</dd></div>} />)
  return onMetadataRefreshed
}

describe('MovieDetailsTemplate OMDb refresh', () => {
  it('updates displayed metadata and notifies the owning view', async () => {
    vi.mocked(refreshImdbTitle).mockResolvedValue(refreshed)
    const onUpdated = renderDialog()
    fireEvent.click(screen.getByRole('button', { name: 'Refresh from OMDb' }))
    expect(await screen.findByText('New plot')).toBeTruthy()
    expect(screen.getByText('80')).toBeTruthy()
    expect(screen.getByRole('heading', { name: /Updated title/ })).toBeTruthy()
    expect(refreshImdbTitle).toHaveBeenCalledWith('tt1234567')
    expect(onUpdated).toHaveBeenCalledOnce()
  })

  it('reports failure without changing the displayed data', async () => {
    vi.mocked(refreshImdbTitle).mockRejectedValue(new Error('OMDb unavailable'))
    const onUpdated = renderDialog()
    fireEvent.click(screen.getByRole('button', { name: 'Refresh from OMDb' }))
    expect((await screen.findByRole('alert')).textContent).toContain('OMDb unavailable')
    expect(screen.getByRole('heading', { name: /Old title/ })).toBeTruthy()
    expect(onUpdated).not.toHaveBeenCalled()
  })

  it('disables refresh without an IMDb ID and while a request is pending', async () => {
    const pending = new Promise<typeof refreshed>(() => {})
    vi.mocked(refreshImdbTitle).mockReturnValue(pending)
    const view = render(<MovieDetailsTemplate eyebrow="TEST" title="Title" posterUrl={null}
      posterLabel="FIL" imdbId={null} imdbRating={null} onClose={() => {}} />)
    expect((screen.getByRole('button', { name: 'Refresh from OMDb' }) as HTMLButtonElement).disabled).toBe(true)
    view.unmount()
    renderDialog()
    fireEvent.click(screen.getByRole('button', { name: 'Refresh from OMDb' }))
    await waitFor(() => expect((screen.getByRole('button', { name: 'Refresh from OMDb' }) as HTMLButtonElement).disabled).toBe(true))
  })
})