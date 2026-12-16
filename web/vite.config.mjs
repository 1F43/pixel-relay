import { defineConfig } from 'vite';

export default defineConfig({
  build: { rollupOptions: { input: ['index.html', 'classic.html'] } },
  server: {
    proxy: { '/api': 'http://127.0.0.1:49494' }
  }
});
