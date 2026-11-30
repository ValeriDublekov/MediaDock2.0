import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const loopbackHosts = new Set(['127.0.0.1', 'localhost', '::1'])

export function assertLoopbackHost(host: string | boolean | undefined) {
  if (typeof host === 'string' && loopbackHosts.has(host)) return
  throw new Error('The MediaDock development server must bind to loopback.')
}

export function loopbackApiTarget(value: string | undefined) {
  const target = new URL(value ?? 'http://localhost:5280')
  if (target.protocol !== 'http:' || !loopbackHosts.has(target.hostname) || target.username || target.password || target.pathname !== '/' || target.search || target.hash) {
    throw new Error('The MediaDock development API must use a loopback HTTP origin.')
  }
  return target.origin
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), {
    name: 'mediadock-loopback-only-server',
    configResolved(config) {
      if (config.command === 'serve') assertLoopbackHost(config.server.host)
    },
  }],
  server: {
    host: '127.0.0.1',
    proxy: {
      '/api': {
        target: loopbackApiTarget(process.env.MEDIADOCK_DEV_API_URL),
        changeOrigin: true,
      },
    },
  },
})
