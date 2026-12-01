import { defineConfig } from 'vitest/config';

const server = 'http://localhost:5080';

export default defineConfig({
  // The map lives in ../shared/map.json, used by both the .NET server and this client.
  server: {
    fs: { allow: ['..'] },
    proxy: {
      '/ws': { target: server, ws: true },
      '/api': server,
      '/health': server,
      '/metrics': server,
    },
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    rollupOptions: { input: { main: 'index.html', about: 'about.html' } },
  },
  test: { include: ['src/**/*.test.ts'] },
});
