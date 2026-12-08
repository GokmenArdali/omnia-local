import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Build çıktısı web/dist; backend derlemesi bunu çıktı klasöründe wwwroot/ altına kopyalar.
// Geliştirme: "npm run dev" + backend 5791 portunda çalışırken /api istekleri ona yönlenir.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: { '/api': 'http://127.0.0.1:5791' },
  },
})
