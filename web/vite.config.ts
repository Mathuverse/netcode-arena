import { defineConfig } from 'vitest/config';

export default defineConfig({
  // The map lives in ../shared/map.json, used by both the .NET server and this client.
  server: { fs: { allow: ['..'] } },
  build: { outDir: 'dist', emptyOutDir: true },
  test: { include: ['src/**/*.test.ts'] },
});
