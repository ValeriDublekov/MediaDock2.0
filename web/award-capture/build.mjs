import { fileURLToPath } from 'node:url'
import { build } from 'vite'

const root = fileURLToPath(new URL('.', import.meta.url))
const outDir = fileURLToPath(new URL('../../.test-tmp/award-capture-extension/', import.meta.url))

await build({ root, configFile: false, base: './', build: { outDir, emptyOutDir: true } })
await build({
  root, configFile: false, publicDir: false,
  build: {
    outDir, emptyOutDir: false,
    rolldownOptions: {
      output: { footer: 'globalThis.MediaDockAwardScan = MediaDockAwardScan;' },
    },
    lib: {
      entry: fileURLToPath(new URL('../src/awardCapture/scanAwardPage.ts', import.meta.url)),
      name: 'MediaDockAwardScan', formats: ['iife'], fileName: () => 'scan.js',
    },
  },
})