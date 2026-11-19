import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'

export default defineConfig(({ mode }) => {
  // Это настройка Node-процесса dev proxy. Без префикса VITE_ она не попадает в браузер.
  const env = loadEnv(mode, process.cwd(), '')
  const target = env.API_PROXY_TARGET || 'http://localhost:5055'
  let url: URL
  try { url = new URL(target) }
  catch { throw new Error('API_PROXY_TARGET должен быть корректным HTTP(S)-адресом.') }
  if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.search || url.hash || url.pathname !== '/')
    throw new Error('API_PROXY_TARGET должен быть HTTP(S)-адресом без реквизитов и параметров.')
  return {
    plugins: [vue()],
    server: { host: 'localhost', port: 5173, strictPort: true, proxy: { '/api': { target, changeOrigin: true } } },
  }
})
