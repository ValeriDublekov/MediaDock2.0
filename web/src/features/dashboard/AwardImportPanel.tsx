import { useState } from 'react'
import { requestJson } from '../../api/client'

type Change = { label: string; action: string; before: string | null; after: string | null; imdbId?: string; titleId?: number }
type Section = { label: string; key: string | null; selected: boolean; newCategory: boolean; conflicts: string[]; changes: Change[] }
type Review = {
  source: string; edition: string; approval: string | null; sections: Section[]; keys: string[]; issues: string[]
  added: number; updated: number; unchanged: number; databaseOnly: number; conflicts: number
  legacy: { id: number; category: string; label: string; imdbId: string | null; winner: boolean }[]
}
type Edition = {
  coverage?: { status: string; missingCategories: string[]; missingNominations: number; databaseOnly: number; unlinked: number } | null
  source: string; editionId: string; eventId: string; facts: number; pending: number
  captures: { inputSha256: string; capturedAt: string; completeness: string; cards: number; unresolved: number }[]
}
type Input = {
  capture: string; mappings: Record<string, string>; legacyMatches: Record<string, number>; scope?: string[]
  correction: string; editionEvidence: string; confirmIdentities: boolean
}
const initial: Input = { capture: '', mappings: {}, legacyMatches: {}, correction: '', editionEvidence: '', confirmIdentities: false }
const root = '/admin/award-imports'

export function AwardImportPanel() {
  const [batch, setBatch] = useState<File[]>([])
  const [active, setActive] = useState<File>()
  const [reports, setReports] = useState(new Map<File, string>())
  const [input, setInput] = useState(initial)
  const [review, setReview] = useState<Review>()
  const [history, setHistory] = useState<Edition[]>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [saved, setSaved] = useState(false)

  function edit(fields: Partial<Input>) {
    setInput({ ...input, ...fields })
    setReview(review && { ...review, approval: null })
    setSaved(false)
  }

  async function run(action: 'preview' | 'apply' | 'history', file?: File) {
    setBusy(true)
    setError('')
    try {
      if (action === 'history') {
        setHistory(await requestJson<Edition[]>(`${root}/history`))
        return
      }
      setSaved(false)
      if (file) {
        setActive(file)
        setReview(undefined)
        setInput(initial)
        if (file.size > 2 * 1024 * 1024) throw new Error('Capture exceeds 2 MiB.')
      }
      const body = file ? { ...initial, capture: await file.text() } : input
      setInput(body)
      const result = await requestJson<Review>(`${root}/${action}`, {
        method: 'POST', body: JSON.stringify(body),
        headers: action === 'apply' ? { 'X-Award-Approval': review!.approval! } : undefined,
      })
      setReview(action === 'apply' ? { ...result, approval: null } : result)
      if (action === 'apply') {
        if (active) setReports((previous) => new Map(previous).set(active, `${result.added} new, ${result.updated} updated`))
        setSaved(true)
        setHistory(undefined)
      }
    } catch (reason) {
      const failed = file ?? active
      if (failed && action !== 'history') setReports((previous) => new Map(previous).set(failed, 'Retry'))
      setReview((current) => current && { ...current, approval: null })
      setError(reason instanceof Error ? reason.message : 'Import request failed.')
    } finally {
      setBusy(false)
    }
  }

  const labels = review?.sections.filter((section) => section.changes.length === 0 || section.changes.some((change) => change.action !== 'database-only')).map((section) => section.label) ?? []
  const scope = input.scope ?? labels
  return <details className="management-section">
    <summary><strong>Award imports</strong></summary>
    <div className="section-toolbar">
      <label>Ceremony JSON <input type="file" multiple accept=".json,application/json" disabled={busy} onChange={(event) => {
        const files = Array.from(event.currentTarget.files ?? [])
        event.currentTarget.value = ''
        if (!files.length) return
        setBatch(files)
        setReports(new Map())
        void run('preview', files[0])
      }} /></label>
      <label>Paste JSON <input disabled={busy} readOnly onPaste={(event) => {
        event.preventDefault()
        const text = event.clipboardData.getData('text/plain')
        if (text) {
          setBatch([])
          setReports(new Map())
          void run('preview', new File([text], 'clipboard.json'))
        }
      }} /></label>
      <button className="button button-secondary" type="button" disabled={busy} onClick={() => void run('history')}>Import history</button>
    </div>
    {batch.length > 1 && <ol>{batch.map((file, index) => <li key={index}>
      <button type="button" className="button button-secondary" disabled={busy || (reports.has(file) && reports.get(file) !== 'Retry')}
        onClick={() => void run('preview', file)}>{file.name}</button> {reports.get(file) ?? (file === active ? 'In review' : 'Waiting')}
    </li>)}</ol>}
    {busy && <p role="status">Processing...</p>}
    {error && <p className="form-error" role="alert">{error}</p>}
    {review && <fieldset disabled={busy} style={{ minWidth: 0, border: 0, padding: 0 }}>
      <legend>{review.source} / {review.edition}</legend>
      <p>{review.added} new, {review.updated} updated, {review.unchanged} unchanged, {review.databaseOnly} database only, {review.conflicts} conflicts</p>
      {review.issues.map((issue) => <p className="form-error" key={issue}>{issue}</p>)}
      <datalist id="award-category-keys">{review.keys.map((key) => <option key={key} value={key} />)}</datalist>
      {review.sections.map((section, index) => <details key={index}>
        <summary>{section.label} ({section.changes.length}) {section.newCategory && 'New / catalog only'} {section.conflicts.length > 0 && 'Review required'}</summary>
        {labels.includes(section.label) && <div className="section-toolbar">
          <label><input type="checkbox" checked={scope.includes(section.label)} onChange={(event) => edit({ scope: event.target.checked
            ? [...scope, section.label] : scope.filter((label) => label !== section.label) })} /> Include</label>
          <label>Category key <input list="award-category-keys" maxLength={128} value={Object.hasOwn(input.mappings, section.label) ? input.mappings[section.label] : section.key ?? ''}
            onChange={(event) => edit({ mappings: { ...input.mappings, [section.label]: event.target.value }, legacyMatches: {} })} /></label>
        </div>}
        {section.conflicts.map((issue, position) => <p className="form-error" key={position}>{issue}</p>)}
        <div className="table-wrap"><table className="data-table">
          <thead><tr><th>Nominee / work</th><th>Catalog</th><th>Change</th><th>Before</th><th>After</th><th>Legacy match</th></tr></thead>
          <tbody>{section.changes.map((change, ordinal) => {
            const key = `${section.label}:${ordinal}`
            const choices = review.legacy.filter((item) => item.category === section.key)
            return <tr key={ordinal}><td>{change.label}</td><td>{change.titleId ? change.imdbId : change.imdbId ? 'Unresolved' : 'Archive'}</td>
              <td>{change.action}</td><td>{change.before}</td><td>{change.after}</td><td>{choices.length > 0 && change.action !== 'database-only' &&
                <select aria-label={`Legacy match for ${change.label}`} value={input.legacyMatches[key] ?? 0}
                  onChange={(event) => edit({ legacyMatches: { ...input.legacyMatches, [key]: Number(event.target.value) } })}>
                  <option value={0}>No manual match</option>{choices.map((item) => <option key={item.id} value={item.id}>#{item.id} {item.label} {item.imdbId} {item.winner && 'Winner'}</option>)}
                </select>}</td></tr>
          })}</tbody>
        </table></div>
      </details>)}
      <div className="form-actions">
        <label>Edition evidence <input value={input.editionEvidence} onChange={(event) => edit({ editionEvidence: event.target.value })} /></label>
        <label>Correction reason <input value={input.correction} onChange={(event) => edit({ correction: event.target.value })} /></label>
        <label><input type="checkbox" checked={input.confirmIdentities} onChange={(event) => edit({ confirmIdentities: event.target.checked })} /> Identities and mappings verified</label>
        <button className="button button-secondary" type="button" disabled={!scope.length} onClick={() => void run('preview')}>Refresh preview</button>
        <button className="button" type="button" disabled={!review.approval} onClick={() => void run('apply')}>Confirm import</button>
      </div>
      {saved && <p role="status">Import committed.</p>}
    </fieldset>}
    {history && <div className="table-wrap"><table className="data-table">
      <thead><tr><th>Source</th><th>Edition</th><th>Facts</th><th>Pending / unknown</th><th>Coverage</th><th>Evidence</th></tr></thead>
      <tbody>{history.map((edition) => <tr key={`${edition.source}/${edition.eventId}/${edition.editionId}`}>
        <td>{edition.source}</td><td>{edition.editionId}</td><td>{edition.facts}</td><td>{edition.pending}</td>
        <td>{edition.coverage ? <><strong>{edition.coverage.status}</strong>
          <div>{edition.coverage.missingCategories.join(', ')}</div>
          <div>{edition.coverage.missingNominations} missing, {edition.coverage.databaseOnly} database only, {edition.coverage.unlinked} unlinked</div>
        </> : 'Not scanned'}</td>
        <td>{edition.captures.map((capture) => <div key={capture.inputSha256}>
          {new Date(capture.capturedAt).toLocaleDateString()} / {capture.completeness} capture / {capture.cards} cards / {capture.unresolved} unresolved
        </div>)}</td></tr>)}</tbody>
    </table>{!history.length && <p>No ceremony records.</p>}</div>}
  </details>
}