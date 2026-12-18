import { describe, expect, it } from 'vitest'
import { parseAwardCapture } from './parseAwardCapture'

const options = {
  url: 'https://www.imdb.com/event/ev0000292/2027/1/?ref_=sample#anchor',
  capturedAt: '2026-12-17T00:00:00Z',
  stableScroll: true,
  resultEvidence: 'pending',
} as const

const card = (markup: string) => `<li>${markup}</li>`
const work = '<a href="/title/tt0000001/"><img alt="poster"></a><a href="/title/tt0000001/">Sample Film</a>'
const firstCredit = '<a href="/name/nm0000001/">First Person</a>'
const secondCredit = '<a href="/name/nm0000002/">Second Person</a>'
const winner = '<div class="ipc-signpost__text">Winner</div>'

function fixture(cards: string, { extraOption = '', anchor = 'category', year = 2027 } = {}) {
  const markup = `
    <title>Awards (${year}) - IMDb</title>
    <select>
      <option value="#group">Test Award</option>
      <option value="#category">Sample Category</option>
      ${extraOption}
    </select>
    <div class="ipc-title--section-title"><a href="#group"><h2>Test Award</h2></a></div>
    <section class="ipc-page-section" data-testid="SampleCategory">
      <div><a href="#${anchor}"><h4>Sample Category</h4></a></div>
      <section><ul class="ipc-metadata-list">${cards}</ul></section>
    </section>`
  return new DOMParser().parseFromString(markup, 'text/html')
}

describe('parseAwardCapture', () => {
  it('keeps distinct cards for the same work and collapses poster/text links within a card', () => {
    const capture = parseAwardCapture(fixture(card(work + firstCredit) + card(work + secondCredit)), options)
    expect(capture).toMatchObject({
      source: 'goldenGlobes', ceremonyYear: 2027, ceremonyNumber: null, completeness: 'complete',
      sourceUrl: 'https://www.imdb.com/event/ev0000292/2027/1/', diagnostics: [],
      categories: [{ rawLabel: 'Sample Category', sourceCategoryId: '#category', rawCardCount: 2, nominations: [
        { outcome: 'pending', work: { imdbTitleId: 'tt0000001', label: 'Sample Film' }, credits: [{ imdbPersonId: 'nm0000001' }] },
        { outcome: 'pending', work: { imdbTitleId: 'tt0000001', label: 'Sample Film' }, credits: [{ imdbPersonId: 'nm0000002' }] },
      ] }],
    })
  })

  it('preserves song details alongside credits for repeated works', () => {
    const song = (detail: string) => card(`${work}<span><div><div class="single-column">${firstCredit}</div></div><div>${detail}</div></span>`)
    const capture = parseAwardCapture(fixture(song('For "The Girl in the Bubble"') + song('For "No Place Like Home"')), options)
    expect(capture.categories[0].nominations.map(nomination => nomination.detail)).toEqual([
      'For "The Girl in the Bubble"', 'For "No Place Like Home"',
    ])
    expect(capture.completeness).toBe('complete')
  })

  it('preserves an announced winner during pending results without inferring losses', () => {
    const capture = parseAwardCapture(fixture(card(winner + firstCredit) + card(secondCredit)), options)
    expect(capture.completeness).toBe('complete')
    expect(capture.categories[0].resultStatus).toBe('unknown')
    expect(capture.categories[0].nominations.map(item => item.outcome)).toEqual(['won', 'unknown'])
    expect(capture.diagnostics).toMatchObject([{ code: 'mixed-results', severity: 'info' }])
  })

  it('reads ties and derives losses only within a confirmed final category', () => {
    const capture = parseAwardCapture(fixture(card(firstCredit) + card(winner + work) + card(winner + secondCredit)), {
      ...options, url: 'https://www.imdb.com/event/ev0000003/2027/1/', ceremonyNumber: 99, resultEvidence: 'final',
    })
    expect(capture).toMatchObject({ source: 'oscars', ceremonyNumber: 99, ceremonyYear: 2027, completeness: 'complete' })
    expect(capture.categories[0].nominations.map(nomination => nomination.outcome)).toEqual(['notWon', 'won', 'won'])
    expect(capture.categories[0].nominations[2].work).toBeNull()
    expect(capture.diagnostics.map(diagnostic => diagnostic.code)).toEqual(['multiple-winners'])
  })

  it('does not infer a loss when the page year disagrees or expected winner markup is missing', () => {
    const wrongYear = parseAwardCapture(fixture(card(winner + work) + card(firstCredit), { year: 2026 }), { ...options, resultEvidence: 'final' })
    const noWinner = parseAwardCapture(fixture(card(work) + card(firstCredit)), { ...options, resultEvidence: 'final' })
    expect(wrongYear.categories[0].nominations.map(nomination => nomination.outcome)).toEqual(['won', 'unknown'])
    expect(noWinner.categories[0].nominations.map(nomination => nomination.outcome)).toEqual(['unknown', 'unknown'])
    expect(noWinner.diagnostics.map(diagnostic => diagnostic.code)).toContain('missing-winner')
  })

  it('reports both sides of navigation drift and preserves the incomplete category', () => {
    const capture = parseAwardCapture(fixture(card(work), { anchor: 'rendered' }), options)
    expect(capture.completeness).toBe('incomplete')
    expect(capture.categories[0].nominations).toHaveLength(1)
    expect(capture.diagnostics.map(diagnostic => diagnostic.code)).toEqual(['rendered-only-category', 'navigation-only-category'])
  })

  it('does not turn a navigation-only honor into a nomination or a malformed ID into a link', () => {
    const capture = parseAwardCapture(fixture(card('<a href="/title/invalid/">Invalid</a>') + card(firstCredit), {
      extraOption: '<option value="#honor">Honorary Award</option>',
    }), options)
    expect(capture.categories).toHaveLength(1)
    expect(capture.categories[0]).toMatchObject({ rawCardCount: 2, completeness: 'incomplete', nominations: [{ work: null }] })
    expect(capture.diagnostics.map(diagnostic => diagnostic.code)).toEqual(['invalid-id', 'unreadable-card', 'navigation-only-category'])
  })

  it('does not claim completeness for changed markup or an unverified scroll', () => {
    const document = fixture(card(work))
    document.querySelector('ul')!.className = 'unrecognized-list'
    const capture = parseAwardCapture(document, { ...options, stableScroll: false })
    expect(capture.completeness).toBe('incomplete')
    expect(capture.diagnostics.map(diagnostic => diagnostic.code)).toEqual(['unstable-scroll', 'missing-cards'])
  })

  it('reads honorary cards without hiding unresolved second-level headings', () => {
    const document = fixture(card(winner + work), {
      extraOption: '<option value="#honor">Honorary Award</option><option value="#missing">Missing Honor</option>',
    })
    document.body.insertAdjacentHTML('beforeend', `
      <div class="ipc-title--section-title"><a href="#honor"><h2>Honorary Award</h2></a></div>
      <section class="ipc-page-section"><ul class="ipc-metadata-list">${card(winner + firstCredit)}</ul></section>
      <div class="ipc-title--section-title"><a href="#missing"><h2>Missing Honor</h2></a></div>`)
    const capture = parseAwardCapture(document, { ...options, resultEvidence: 'final' })
    expect(capture.categories[1]).toMatchObject({ rawLabel: 'Honorary Award', nominations: [
      { outcome: 'won', work: null, credits: [{ imdbPersonId: 'nm0000001' }] },
    ] })
    expect(capture.completeness).toBe('incomplete')
    expect(capture.diagnostics).toMatchObject([{ code: 'navigation-only-category', categoryLabel: 'Missing Honor' }])
  })
})