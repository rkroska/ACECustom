import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { fileURLToPath } from 'node:url'

// https://vitejs.dev/config/
export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': {
        target: 'http://localhost:5001',
        changeOrigin: true,
        secure: false,
      },
      // Mod pages' own files, framed by the portal (ModPageFrame).
      '/mods': {
        target: 'http://localhost:5001',
        changeOrigin: true,
        secure: false,
      },
      // Player Tools pages the server keeps, framed by the portal (PlayerToolView).
      '/player-tools': {
        target: 'http://localhost:5001',
        changeOrigin: true,
        secure: false,
      },
      '/hubs': {
        target: 'http://localhost:5001',
        ws: true,
      },
    },
  },
})
