import { useState, type FormEvent } from 'react'
import { ApiError, sendGeminiPrompt } from '../../api/client'
import type { GeminiPromptResponse } from '../../api/types'

export function GeminiPromptView() {
  const [prompt, setPrompt] = useState('')
  const [result, setResult] = useState<GeminiPromptResponse | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [diagnostics, setDiagnostics] = useState<unknown>(null)
  const [sending, setSending] = useState(false)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSending(true)
    setError(null)
    setDiagnostics(null)
    setResult(null)
    try {
      setResult(await sendGeminiPrompt(prompt))
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Gemini request failed.')
      if (failure instanceof ApiError) setDiagnostics(failure.problem ?? { status: failure.status, traceId: failure.traceId })
    } finally {
      setSending(false)
    }
  }

  return <section aria-labelledby="gemini-prompt-heading" className="management-section">
    <h2 id="gemini-prompt-heading">Gemini prompt</h2>
    <form className="settings-form" onSubmit={submit}>
      <div className="field">
        <label htmlFor="gemini-prompt">Prompt</label>
        <textarea id="gemini-prompt" onChange={(event) => setPrompt(event.target.value)} rows={10} value={prompt} />
      </div>
      <div className="form-actions"><button className="button" disabled={sending || !prompt.trim()} type="submit">{sending ? 'Sending...' : 'Send prompt'}</button></div>
      {error && <p className="form-error" role="alert">{error}</p>}
      {diagnostics !== null && <div className="field"><label htmlFor="gemini-diagnostics">Error diagnostics</label><textarea id="gemini-diagnostics" readOnly rows={12} value={JSON.stringify(diagnostics, null, 2)} /></div>}
      {result && <>
        <div className="field"><label htmlFor="gemini-result">Response</label><textarea id="gemini-result" readOnly rows={12} value={result.text} /></div>
        <div className="field"><label htmlFor="gemini-metadata">Provider response and metadata</label><textarea id="gemini-metadata" readOnly rows={12} value={JSON.stringify(result.providerResponse, null, 2)} /></div>
      </>}
    </form>
  </section>
}