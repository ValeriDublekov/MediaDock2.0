import { mkdir, writeFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { parseArgs } from 'node:util'
import { chromium } from 'playwright'

const { values, positionals } = parseArgs({
  allowPositionals: true,
  options: {
    visible: { type: 'boolean' },
    'ceremony-number': { type: 'string' },
    results: { type: 'string', default: 'unknown' },
  },
})
const [input] = positionals
const ceremonyNumber = values['ceremony-number'] === undefined ? undefined : Number(values['ceremony-number'])
const url = input ? new URL(input) : null
const event = url && /^\/event\/(ev0000003|ev0000292)\/([0-9]{4})\/([1-9][0-9]*)\/$/.exec(url.pathname)
if (positionals.length !== 1 || !url || url.origin !== 'https://www.imdb.com' || url.username || url.password || !event ||
  !['unknown', 'pending', 'final'].includes(values.results) ||
  (event[1] === 'ev0000003' && (!Number.isSafeInteger(ceremonyNumber) || ceremonyNumber < 1))) {
  throw new Error('Usage: npm run capture:awards -- <IMDb event URL> [--visible] [--results unknown|pending|final] [--ceremony-number N]')
}

const browser = await chromium.launch({ headless: !values.visible })
try {
  const page = await browser.newPage()
  const bundle = fileURLToPath(new URL('../../.test-tmp/award-capture-extension/scan.js', import.meta.url))
  await page.addInitScript({ path: bundle })
  const sourceUrl = `${url.origin}${url.pathname}`
  const response = await page.goto(sourceUrl, { waitUntil: 'domcontentloaded' })
  if (!response?.ok() || page.url() !== sourceUrl) throw new Error(`Award page unavailable (HTTP ${response?.status() ?? 'unknown'} or redirect).`)
  await page.locator('h1').waitFor({ timeout: 10000 })
  const { capture, summary } = await page.evaluate(async options => {
    const capture = await globalThis.MediaDockAwardScan.scanAwardPage(options)
    return { capture, summary: globalThis.MediaDockAwardScan.summarizeCapture(capture) }
  }, { ceremonyNumber, resultEvidence: values.results })
  const outputDirectory = new URL('../../.test-tmp/award-captures/', import.meta.url)
  await mkdir(outputDirectory, { recursive: true })
  const stamp = capture.capturedAt.replace(/[:.]/g, '-')
  const output = new URL(`${event[1]}-${event[2]}-${event[3]}-${stamp}.json`, outputDirectory)
  await writeFile(output, `${JSON.stringify(capture, null, 2)}\n`, { flag: 'wx' })
  console.log(JSON.stringify({ completeness: capture.completeness, ...summary, output: fileURLToPath(output) }))
  if (capture.completeness !== 'complete') process.exitCode = 2
} finally {
  await browser.close()
}