import { useId, useState, type ReactNode } from 'react'
import { RefreshCw } from 'lucide-react'
import { refreshImdbTitle } from '../api/client'
import type { ImdbTitleRefresh } from '../api/types'
import { formatWords } from '../shared/format'
import { MovieDetailsIntro } from './MoviePresentation'

interface MovieDetailsTemplateProps {
  eyebrow: string
  title: string
  year?: number | null
  yearLabel?: string
  typeLabel?: string | null
  statusLabel?: string | null
  posterUrl: string | null
  posterLabel: string
  imdbId: string | null
  imdbRating: number | null
  imdbVotes?: number | null
  runtime?: string | null
  genres?: string[]
  director?: string | null
  countries?: string[]
  plot?: string | null
  posterPreviewOnHover?: boolean
  showOverview?: boolean
  summaryContent?: ReactNode
  facts?: ReactNode | ((metadata: ImdbTitleRefresh | null) => ReactNode)
  details?: ReactNode
  actions?: ReactNode
  actionsBeforeFacts?: boolean
  className?: string
  preserveSourceTitle?: boolean
  onMetadataRefreshed?: () => void
  onClose: () => void
  children?: ReactNode | ((metadata: ImdbTitleRefresh | null) => ReactNode)
}

export function MovieDetailsTemplate({
  eyebrow,
  title,
  year,
  yearLabel = 'Year unknown',
  typeLabel,
  statusLabel,
  posterUrl,
  posterLabel,
  imdbId,
  imdbRating,
  imdbVotes,
  runtime,
  genres,
  director,
  countries,
  plot,
  posterPreviewOnHover = false,
  showOverview = true,
  summaryContent,
  facts,
  details,
  actions,
  actionsBeforeFacts = false,
  className = '',
  preserveSourceTitle = false,
  onMetadataRefreshed,
  onClose,
  children,
}: MovieDetailsTemplateProps) {
  const headingId = useId()
  const [refreshed, setRefreshed] = useState<ImdbTitleRefresh | null>(null)
  const [refreshing, setRefreshing] = useState(false)
  const [refreshError, setRefreshError] = useState<string | null>(null)
  const [refreshComplete, setRefreshComplete] = useState(false)
  const current = refreshed?.imdbId === imdbId ? refreshed : null
  const displayTitle = !preserveSourceTitle && current?.title ? current.title : title
  const displayYear = !preserveSourceTitle && current ? current.year : year
  const yearText = displayYear === undefined ? null : displayYear === null ? yearLabel : String(displayYear)
  const metadata = [current?.mediaType && !preserveSourceTitle ? formatWords(current.mediaType) : typeLabel, statusLabel].filter(Boolean).join(' | ')
  const displayedFacts = typeof facts === 'function' ? facts(current) : facts

  async function refresh() {
    if (!imdbId) return
    setRefreshing(true)
    setRefreshError(null)
    setRefreshComplete(false)
    try {
      setRefreshed(await refreshImdbTitle(imdbId))
      setRefreshComplete(true)
      onMetadataRefreshed?.()
    } catch (error: unknown) {
      setRefreshError(error instanceof Error ? error.message : 'Could not refresh OMDb metadata.')
    } finally {
      setRefreshing(false)
    }
  }

  return <div className="detail-backdrop" onMouseDown={(event) => {
    if (event.target === event.currentTarget) onClose()
  }}>
    <section
      aria-labelledby={headingId}
      aria-modal="true"
      className={`detail-dialog movie-detail-dialog ${className}`.trim()}
      onKeyDown={(event) => { if (event.key === 'Escape') onClose() }}
      role="dialog"
      tabIndex={-1}
    >
      <header className="detail-header">
        <div>
          <h2 id={headingId}>{displayTitle}{yearText !== null && <span className="movie-detail-year"> ({yearText})</span>}</h2>
          {metadata && <div className="detail-meta">{metadata}</div>}
        </div>
        <div className="detail-header-actions">
          <button aria-label="Refresh from OMDb" className="button button-secondary" disabled={!imdbId || refreshing} onClick={() => void refresh()} title={imdbId ? 'Refresh from OMDb' : 'An IMDb ID is required'} type="button"><RefreshCw aria-hidden="true" size={16} /></button>
          <button aria-label={`Close ${eyebrow.toLowerCase()} details`} className="button button-secondary" onClick={onClose} type="button">Close</button>
        </div>
      </header>
      <div className="detail-body">
        {refreshing && <p role="status">Refreshing from OMDb...</p>}
        {refreshComplete && !refreshing && <p role="status">OMDb metadata refreshed.</p>}
        {refreshError && <p className="form-error" role="alert">{refreshError}</p>}
        {showOverview && <MovieDetailsIntro
          imdbId={imdbId}
          imdbRating={current ? current.imdbRating : imdbRating}
          posterLabel={posterLabel}
          posterPreviewOnHover={posterPreviewOnHover}
          posterUrl={current ? current.posterUrl : posterUrl}
          title={displayTitle}
        >
          {(imdbVotes !== undefined || runtime || current) && <span className="movie-detail-summary-meta">
            {(current || imdbVotes !== undefined) && ((current ? current.imdbVotes : imdbVotes) == null ? 'Votes not listed' : `${(current ? current.imdbVotes : imdbVotes)?.toLocaleString()} votes`)}
            {(current || imdbVotes !== undefined) && (current ? current.runtime : runtime) && ' · '}
            {current ? current.runtime : runtime}
          </span>}
          {(current || genres !== undefined) && <span className="movie-detail-genres">{(current ? current.genres : genres)?.join(' · ') || 'Genres unavailable'}</span>}
          {(current ? current.plot : plot)?.trim() && <p className="detail-description">{current ? current.plot : plot}</p>}
          {(current || director !== undefined || countries !== undefined) && <dl className="detail-facts movie-detail-inline-facts">
            {(current || director !== undefined) && <div><dt>Director</dt><dd>{(current ? current.director : director)?.trim() || 'Not listed'}</dd></div>}
            {(current || countries !== undefined) && <div><dt>Countries</dt><dd>{(current ? current.countries : countries)?.join(', ') || 'Not tagged'}</dd></div>}
          </dl>}
          {summaryContent && <div className="movie-detail-summary-extra">{summaryContent}</div>}
        </MovieDetailsIntro>}
        {actionsBeforeFacts && actions && <div aria-label="Movie actions" className="movie-detail-actions" role="group">{actions}</div>}
        {displayedFacts && <dl className="detail-facts movie-detail-extra-facts">{displayedFacts}</dl>}
        {!actionsBeforeFacts && actions && <div aria-label="Movie actions" className="movie-detail-actions" role="group">{actions}</div>}
        {details}
        {typeof children === 'function' ? children(current) : children}
      </div>
    </section>
  </div>
}