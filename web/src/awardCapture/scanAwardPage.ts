import { parseAwardCapture } from './parseAwardCapture'

type ScanOptions = Pick<Parameters<typeof parseAwardCapture>[1], 'ceremonyNumber' | 'resultEvidence'>
export type AwardCapture = ReturnType<typeof parseAwardCapture>

export async function scanAwardPage(options: ScanOptions): Promise<AwardCapture> {
  if (location.origin !== 'https://www.imdb.com' || !/^\/event\/(ev0000003|ev0000292)\/\d{4}\/[1-9]\d*\/$/.test(location.pathname)) {
    throw new Error('Open an IMDb Golden Globes or Oscars event before scanning.')
  }
  if (!document.querySelector('h1') || !document.querySelector('select')) {
    throw new Error('Award navigation is unavailable. Access may be denied or the page structure may have changed.')
  }
  const initialPosition = window.scrollY
  const root = document.scrollingElement
  let stableScroll = false
  let previousState = ''
  let stableChecks = 0
  try {
    window.scrollTo({ top: 0, behavior: 'instant' })
    for (let attempt = 0; root && attempt < 160; attempt += 1) {
      await new Promise(resolve => setTimeout(resolve, 220))
      const state = `${root.scrollHeight}/${window.scrollY}/${document.querySelectorAll('li.ipc-metadata-list__item').length}`
      const atBottom = Math.ceil(window.scrollY + window.innerHeight) >= root.scrollHeight
      stableChecks = atBottom && state === previousState ? stableChecks + 1 : 0
      if (stableChecks >= 3) {
        stableScroll = true
        break
      }
      previousState = state
      window.scrollBy({ top: Math.max(1, Math.floor(window.innerHeight * 0.8)), behavior: 'instant' })
    }
    return parseAwardCapture(document, { ...options, url: location.href, capturedAt: new Date().toISOString(), stableScroll })
  } finally {
    window.scrollTo({ top: initialPosition, behavior: 'instant' })
  }
}

export function summarizeCapture(capture: AwardCapture) {
  const nominations = capture.categories.flatMap(category => category.nominations)
  return {
    categories: capture.categories.length,
    rawCards: capture.categories.reduce((total, category) => total + category.rawCardCount, 0),
    nominations: nominations.length,
    titles: new Set(nominations.flatMap(nomination => nomination.work ? [nomination.work.imdbTitleId] : [])).size,
    winners: nominations.filter(nomination => nomination.outcome === 'won').length,
  }
}