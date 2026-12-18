import './popup.css'

const form = document.querySelector('form')
const status = document.querySelector('#status')
const categories = document.querySelector('#categories')
const exports = document.querySelector('#exports')
let result

form.addEventListener('submit', async event => {
  event.preventDefault()
  exports.hidden = true
  categories.hidden = true
  result = undefined
  const fields = new FormData(form)
  const ceremony = fields.get('ceremony')
  const options = { resultEvidence: fields.get('results'), ceremonyNumber: ceremony ? Number(ceremony) : undefined }
  const submit = form.querySelector('button')
  submit.disabled = true
  status.textContent = 'Scanning active tab...'
  try {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true })
    if (!tab?.id || !/^https:\/\/www\.imdb\.com\/event\/(ev0000003|ev0000292)\/\d{4}\/[1-9]\d*\//.test(tab.url ?? '')) {
      throw new Error('Open an IMDb Golden Globes or Oscars event before scanning.')
    }
    const target = { tabId: tab.id }
    await chrome.scripting.executeScript({ target, files: ['scan.js'] })
    const [injection] = await chrome.scripting.executeScript({
      target, args: [options],
      func: async input => {
        try {
          const capture = await globalThis.MediaDockAwardScan.scanAwardPage(input)
          return { capture, summary: globalThis.MediaDockAwardScan.summarizeCapture(capture) }
        } catch (error) {
          return { error: error.message }
        }
      },
    })
    result = injection?.result
    if (!result?.capture) throw new Error(result?.error ?? 'No scan result was returned.')
    const { capture, summary } = result
    status.textContent = `${capture.completeness === 'complete' ? 'Complete' : 'Incomplete'}: ${summary.categories} categories, ${summary.rawCards} cards, ${summary.nominations} nominations, ${summary.titles} titles, ${summary.winners} winners.`
    const rows = capture.categories.map(category => `${category.rawLabel}: ${category.nominations.length} nominations${category.completeness === 'incomplete' ? ' (incomplete)' : ''}`)
    rows.push(...capture.diagnostics.map(diagnostic => `${diagnostic.categoryLabel ?? 'Capture'}: ${diagnostic.message}`))
    categories.replaceChildren(...rows.map(text => {
      const item = document.createElement('li')
      item.textContent = text
      return item
    }))
    categories.hidden = false
    exports.hidden = false
  } catch (error) {
    status.textContent = error.message
  } finally {
    submit.disabled = false
  }
})

document.querySelector('#capture').addEventListener('click', () => {
  if (!result?.capture) return
  const { capture } = result
  download(capture, `${capture.source}-${capture.ceremonyYear}.json`)
})

document.querySelector('#copy').addEventListener('click', async () => {
  if (!result?.capture) return
  try {
    await navigator.clipboard.writeText(JSON.stringify(result.capture, null, 2))
    status.textContent = 'Copied ceremony JSON.'
  } catch {
    status.textContent = 'Clipboard unavailable. Export JSON instead.'
  }
})

document.querySelector('#diagnostics').addEventListener('click', () => {
  if (!result?.capture) return
  const { capture, summary } = result
  const diagnostics = capture.diagnostics.map(({ severity, code }) => ({ severity, code }))
  download({ parserVersion: capture.parserVersion, completeness: capture.completeness, summary, diagnostics }, 'awards-diagnostics.json')
})

function download(data, filename) {
  const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' }))
  const link = document.createElement('a')
  link.href = url
  link.download = filename
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}