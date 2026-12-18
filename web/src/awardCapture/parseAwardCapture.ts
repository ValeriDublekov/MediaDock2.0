type Completeness = 'incomplete' | 'complete'
type ResultStatus = 'unknown' | 'pending' | 'final'
type Outcome = 'unknown' | 'pending' | 'won' | 'notWon'
type Diagnostic = { severity: 'info' | 'warning' | 'error'; code: string; categoryLabel: string | null; message: string }
type Work = { label: string; imdbTitleId: string; mediaType: 'unknown'; releaseYear: null }
type Nomination = {
  sourceNominationId: null
  outcome: Outcome
  work: Work | null
  credits: { name: string; imdbPersonId: string; role: null }[]
  detail: string | null
}
type Category = {
  rawLabel: string
  sourceCategoryId: string | null
  completeness: Completeness
  resultStatus: ResultStatus
  rawCardCount: number
  nominations: Nomination[]
}

type CaptureOptions = {
  url: string
  capturedAt: string
  stableScroll: boolean
  resultEvidence: ResultStatus
  ceremonyNumber?: number
}

const categorySelector = 'section.ipc-page-section[data-testid]:has(> div h4)'
const cardSelector = ':scope > section > ul.ipc-metadata-list > li'
const text = (element: Element | null) => element?.textContent?.trim() ?? ''

export function parseAwardCapture(document: Document, options: CaptureOptions) {
  const url = new URL(options.url)
  const event = /^\/event\/(ev0000003|ev0000292)\/([0-9]{4})\/([1-9][0-9]*)\/$/.exec(url.pathname)
  if (url.origin !== 'https://www.imdb.com' || url.username || url.password || !event) {
    throw new Error('Unsupported awards event URL')
  }

  const [, eventId, year, edition] = event
  const ceremonyYear = Number(year)
  const source = eventId === 'ev0000003' ? 'oscars' : 'goldenGlobes'
  if (source === 'oscars' && (!Number.isSafeInteger(options.ceremonyNumber) || (options.ceremonyNumber ?? 0) < 1)) {
    throw new Error('The Oscar ceremony number must be provided separately from the year')
  }

  const diagnostics: Diagnostic[] = []
  const report = (severity: Diagnostic['severity'], code: string, categoryLabel: string | null, message: string) => {
    diagnostics.push({ severity, code, categoryLabel, message })
  }
  const confirmedPage = document.title.includes(`(${year})`)
  if (!options.stableScroll) report('error', 'unstable-scroll', null, 'The rendered page did not reach a verified stable bottom.')
  if (!confirmedPage) report('error', 'edition-mismatch', null, 'The page title does not confirm the requested event year.')

  const sections = [...document.querySelectorAll(categorySelector)].map(section => ({ section, heading: section.querySelector(':scope > div h4') }))
  const groupLinks = new Set<string>()
  for (const heading of document.querySelectorAll('h2')) {
    const anchor = heading.closest('a')?.getAttribute('href')
    const section = heading.closest('.ipc-title--section-title')?.nextElementSibling
    if (!anchor?.startsWith('#') || !section?.matches('section.ipc-page-section')) continue
    if (section.matches(categorySelector)) groupLinks.add(anchor)
    else sections.push({ section, heading })
  }
  sections.sort((left, right) => left.section.compareDocumentPosition(right.section) & 4 ? -1 : 1)
  const navigationSelects = [...document.querySelectorAll('select')].filter(select => [...select.options].some(option => option.value.startsWith('#')))
  const navigation = new Map<string, string>()
  if (navigationSelects.length !== 1) report('error', 'navigation-unavailable', null, 'Expected one awards category navigation control.')
  for (const option of navigationSelects[0]?.options ?? []) {
    if (!option.value.startsWith('#') || groupLinks.has(option.value)) continue
    if (navigation.has(option.value)) report('error', 'duplicate-navigation-id', text(option), 'A navigation anchor occurs more than once.')
    navigation.set(option.value, text(option))
  }
  if (!sections.length) report('error', 'sections-unavailable', null, 'No rendered award categories matched the expected structure.')
  if (!navigation.size) report('error', 'navigation-empty', null, 'No category anchors were found in navigation.')

  const rendered = new Set<string>()
  const categories: Category[] = []
  for (const { section, heading } of sections) {
    const rawLabel = text(heading)
    const anchor = heading?.closest('a')?.getAttribute('href') ?? ''
    const categoryStart = diagnostics.length
    if (!rawLabel || !anchor.startsWith('#') || rendered.has(anchor)) {
      report('error', 'ambiguous-category', rawLabel || null, 'Category heading or unique anchor is missing.')
      if (!rawLabel) continue
    } else {
      rendered.add(anchor)
    }
    if (navigation.get(anchor) !== rawLabel) {
      report('error', navigation.has(anchor) ? 'navigation-label-mismatch' : 'rendered-only-category', rawLabel,
        'Rendered category does not match its navigation entry.')
    }

    const cards = [...section.querySelectorAll(`${cardSelector}, :scope > ul.ipc-metadata-list > li`)]
    if (!cards.length) report('error', 'missing-cards', rawLabel, 'No nomination cards matched the expected structure.')
    const nominations: Nomination[] = []
    for (const [index, card] of cards.entries()) {
      const works = new Map<string, string>()
      const people = new Map<string, string>()
      for (const link of card.querySelectorAll('a[href]')) {
        const href = link.getAttribute('href') ?? ''
        const identity = /^\/(title|name)\/([^/?#]+)(?:\/|\?|#|$)/.exec(href)
        if (!identity) continue
        const [, kind, id] = identity
        const valid = kind === 'title' ? /^tt[0-9]{7,10}$/.test(id) : /^nm[0-9]{7,10}$/.test(id)
        if (!valid) {
          report('error', 'invalid-id', rawLabel, `Card ${index + 1} contains an invalid ${kind} ID.`)
          continue
        }
        const links = kind === 'title' ? works : people
        if (!links.get(id)) links.set(id, text(link))
      }

      const details = [...card.querySelectorAll('.ipc-metadata-list-item__list-content-item')]
        .filter(item => !item.closest('a') && !item.querySelector('a')).map(item => text(item)).filter(Boolean)
      details.push(...[...card.querySelectorAll('span > div')]
        .filter(item => item.childElementCount === 0 && item.parentElement?.querySelector('a[href^="/name/"]') && /^For\s/.test(text(item)))
        .map(item => text(item)))
      const detail = [...new Set(details)].join('; ') || null
      if (works.size > 1 || [...works.values(), ...people.values()].some(label => !label)) {
        report('error', 'ambiguous-card', rawLabel, `Card ${index + 1} contains multiple works or an unlabeled reference.`)
      }
      const [workEntry] = works.size === 1 ? works : []
      const work: Work | null = workEntry?.[1]
        ? { label: workEntry[1], imdbTitleId: workEntry[0], mediaType: 'unknown', releaseYear: null }
        : null
      const credits = [...people].filter(([, label]) => label).map(([id, name]) => ({ name, imdbPersonId: id, role: null }))
      const markers = [...card.querySelectorAll('.ipc-signpost__text')].map(marker => text(marker).toLowerCase())
      if (markers.some(marker => marker !== 'winner')) {
        report('error', 'unknown-result-marker', rawLabel, `Card ${index + 1} contains an unrecognized result marker.`)
      }
      if (!work && !credits.length && !detail) {
        report('error', 'unreadable-card', rawLabel, `Card ${index + 1} contains no identifiable nomination.`)
        continue
      }
      nominations.push({ sourceNominationId: null, outcome: markers.includes('winner') ? 'won' : 'unknown', work, credits, detail })
    }

    const winnerCount = nominations.filter(nomination => nomination.outcome === 'won').length
    if (winnerCount > 1) report('info', 'multiple-winners', rawLabel, `${winnerCount} cards explicitly indicate a winner.`)
    if (winnerCount && options.resultEvidence === 'pending') report('info', 'mixed-results', rawLabel, 'Explicit winner recorded; remaining outcomes are unconfirmed.')
    if (!winnerCount && options.resultEvidence === 'final') report('error', 'missing-winner', rawLabel, 'No winner marker confirms the expected final results.')
    const complete = options.stableScroll && confirmedPage && diagnostics.slice(categoryStart).every(diagnostic => diagnostic.severity !== 'error')
    const resultStatus: ResultStatus = winnerCount && options.resultEvidence === 'final' ? 'final'
      : !winnerCount && options.resultEvidence === 'pending' ? 'pending' : 'unknown'
    for (const nomination of nominations) {
      if (nomination.outcome !== 'unknown') continue
      if (resultStatus === 'pending') nomination.outcome = 'pending'
      if (resultStatus === 'final' && complete) nomination.outcome = 'notWon'
    }

    categories.push({ rawLabel, sourceCategoryId: anchor && rendered.has(anchor) && !categories.some(category => category.sourceCategoryId === anchor) ? anchor : null,
      completeness: complete ? 'complete' : 'incomplete', resultStatus, rawCardCount: cards.length, nominations })
  }

  for (const [anchor, label] of navigation) {
    if (!rendered.has(anchor)) report('error', 'navigation-only-category', label, 'No rendered section confirms this navigation entry.')
  }
  const completeness: Completeness = diagnostics.some(diagnostic => diagnostic.severity === 'error') ? 'incomplete' : 'complete'
  return {
    schemaVersion: 1, source, eventId, editionId: `${year}/${edition}`, ceremonyYear,
    ceremonyNumber: source === 'oscars' ? options.ceremonyNumber! : null,
    sourceUrl: `${url.origin}${url.pathname}`, capturedAt: options.capturedAt, parserVersion: '1.0.2',
    completeness, categories, diagnostics,
  }
}