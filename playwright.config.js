const { defineConfig, devices } = require('@playwright/test');
const fs = require('fs');
const os = require('os');
const path = require('path');

const useStub = process.env.SILPO_API_STUB === 'true';
// Tests share one meal plan database, so they run one at a time.
const workers = 1;
const isolateDb = process.env.PLAYWRIGHT_DB_ISOLATED
  ? process.env.PLAYWRIGHT_DB_ISOLATED === 'true'
  : true;
const defaultBaseURL = isolateDb ? 'http://127.0.0.1:5101' : 'http://127.0.0.1:5099';
const stubBaseURL = 'http://127.0.0.1:5100';
const baseURL = process.env.PLAYWRIGHT_BASE_URL || (useStub ? stubBaseURL : defaultBaseURL);
const reuseExistingServer = process.env.PLAYWRIGHT_REUSE_SERVER
  ? process.env.PLAYWRIGHT_REUSE_SERVER === 'true'
  : !process.env.CI;
const defaultDbPath = path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const e2eDbPath = process.env.BUYANDCOOK_DB_PATH || defaultDbPath;
const dbArg = `Database:Path=${e2eDbPath}`;
const stubArg = `SilpoMcp:UseStub=${useStub ? 'true' : 'false'} MetroApi:Enabled=${process.env.METRO_E2E === 'true'}`;
// The whole run signs in from one address: the default limit is covered by the unit tests.
const webServerArgs = `-- ${dbArg} ${stubArg} RateLimits:AuthPerMinute=1000`;

// Workers load this file too; by then the server is already using the database.
if (isolateDb && process.env.TEST_WORKER_INDEX === undefined && fs.existsSync(e2eDbPath)) {
  fs.rmSync(e2eDbPath);
}

// Extra engines on request: E2E_BROWSERS=webkit,firefox,iphone (needs `npx playwright install webkit firefox`).
const extraBrowsers = { webkit: 'Desktop Safari', firefox: 'Desktop Firefox', iphone: 'iPhone 13' };
const extraProjects = (process.env.E2E_BROWSERS || '').split(',').map((name) => name.trim()).filter(Boolean)
  .map((name) => {
    if (!extraBrowsers[name]) throw new Error(`E2E_BROWSERS: unknown browser "${name}"`);
    return { name, use: { ...devices[extraBrowsers[name]] } };
  });

module.exports = defineConfig({
  testDir: './e2e',
  timeout: 60 * 1000,
  expect: {
    timeout: 5000
  },
  workers,
  retries: process.env.CI ? 1 : 0,
  use: {
    baseURL,
    trace: 'retain-on-failure'
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'] }
    },
    ...extraProjects
  ],
  webServer: {
    command: 'dotnet run --project src/BuyAndCook.Web/BuyAndCook.Web.csproj --urls ' + baseURL + ' ' + webServerArgs,
    url: baseURL,
    reuseExistingServer: reuseExistingServer && !useStub && !isolateDb,
    timeout: 120 * 1000,
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      SilpoMcp__UseStub: useStub ? 'true' : 'false',
      // Letters stay in memory (Development only): see e2e/password-reset.spec.js.
      Email__UseStub: 'true',
      // Invented recipe pages (Development only): see e2e/import-link.spec.js.
      RecipeImport__UseStub: 'true',
      Database__Path: e2eDbPath,
      BUYANDCOOK_DB_PATH: e2eDbPath
    }
  }
});
