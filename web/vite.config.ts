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
    // Never inline assets as data: URIs; the CSP allows fonts and scripts from 'self' only.
    assetsInlineLimit: 0,
    rollupOptions: { input: { main: 'index.html', about: 'about.html' } },
  },
  test: { include: ['src/**/*.test.ts'] },
});
