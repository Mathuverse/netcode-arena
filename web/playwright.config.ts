import { defineConfig } from '@playwright/test';

// Runs against a running server: the Vite dev server (default) or the .NET server serving the
// built client (CI sets ARENA_URL=http://localhost:5080). PW_CHANNEL=chrome uses the installed Chrome.
export default defineConfig({
  testDir: 'e2e',
  timeout: 60_000,
  fullyParallel: false,
  workers: 1,
  reporter: [['list']],
  use: {
    baseURL: process.env.ARENA_URL ?? 'http://localhost:5173',
    channel: process.env.PW_CHANNEL || undefined,
    viewport: { width: 1280, height: 800 },
  },
});
