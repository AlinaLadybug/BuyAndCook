import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ApiError, createClient, sourceName, type Tokens } from '../src/api.ts';

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status });

function setup(handler: (path: string, token: string | undefined) => Response | Promise<Response>) {
  let tokens: Tokens | null = { accessToken: 'old', refreshToken: 'r1' };
  const calls: string[] = [];
  let loggedOut = 0;
  const client = createClient({
    baseUrl: 'http://api',
    store: { get: async () => tokens, set: async (t) => void (tokens = t) },
    onLoggedOut: () => loggedOut++,
    fetch: (async (url: string, init: RequestInit) => {
      const path = url.replace('http://api', '');
      const token = (init.headers as Record<string, string>).Authorization?.slice(7);
      calls.push(`${init.method} ${path}`);
      return handler(path, token);
    }) as typeof fetch,
  });
  return { client, calls, tokens: () => tokens, loggedOut: () => loggedOut };
}

const refreshed = () => json(200, { accessToken: 'new', refreshToken: 'r2' });
const refreshes = (calls: string[]) => calls.filter((c) => c === 'POST /api/auth/refresh').length;

test('refreshes once on 401 and retries', async () => {
  const s = setup((path, token) => {
    if (path === '/api/auth/refresh') return refreshed();
    return token === 'new' ? json(200, { recipeIds: ['a'] }) : json(401);
  });
  assert.deepEqual(await s.client.plan(), ['a']);
  assert.deepEqual(s.calls, ['GET /api/plan', 'POST /api/auth/refresh', 'GET /api/plan']);
  assert.deepEqual(s.tokens(), { accessToken: 'new', refreshToken: 'r2' });
});

test('a recipe is read with the token, refreshed on 401', async () => {
  const sent: (string | undefined)[] = [];
  const s = setup((path, token) => {
    if (path === '/api/auth/refresh') return refreshed();
    sent.push(token);
    return token === 'new' ? json(200, { steps: ['x'] }) : json(401);
  });
  assert.deepEqual((await s.client.recipe('a')).steps, ['x']);
  assert.equal(sent[0], 'old');
  assert.deepEqual(s.calls, ['GET /api/recipes/a', 'POST /api/auth/refresh', 'GET /api/recipes/a']);
});

test('parallel 401s share one refresh', async () => {
  const s = setup((path, token) => {
    if (path === '/api/auth/refresh') return refreshed();
    if (token !== 'new') return json(401);
    return json(200, { recipeIds: [], items: [] });
  });
  await Promise.all([s.client.plan(), s.client.shoppingList()]);
  assert.equal(refreshes(s.calls), 1);
});

test('rejected refresh signs out', async () => {
  const s = setup(() => json(401));
  await assert.rejects(s.client.plan(), (e: ApiError) => e.status === 401);
  assert.equal(refreshes(s.calls), 1);
  assert.equal(s.tokens(), null);
  assert.equal(s.loggedOut(), 1);
});

test('401 after a good refresh does not loop', async () => {
  const s = setup((path) => (path === '/api/auth/refresh' ? refreshed() : json(401)));
  await assert.rejects(s.client.plan());
  assert.equal(refreshes(s.calls), 1);
  assert.equal(s.calls.length, 3);
  assert.equal(s.tokens(), null);
});

test('server error on refresh keeps the session', async () => {
  const s = setup((path) => (path === '/api/auth/refresh' ? json(500) : json(401)));
  await assert.rejects(s.client.plan(), (e: ApiError) => e.status === 500);
  assert.equal(s.tokens()?.refreshToken, 'r1');
  assert.equal(s.loggedOut(), 0);
});

test('a wrong password does not refresh', async () => {
  const s = setup(() => json(401));
  await assert.rejects(s.client.login('a@b.c', 'x'), (e: ApiError) => e.status === 401);
  assert.deepEqual(s.calls, ['POST /api/auth/login']);
});

test('registration errors expose Identity codes', async () => {
  const s = setup(() => json(400, { errors: { DuplicateUserName: ['taken'] } }));
  await assert.rejects(s.client.register('a@b.c', 'x'), (e: ApiError) => e.codes[0] === 'DuplicateUserName');
});

test('an unreachable server becomes status 0', async () => {
  const s = setup(() => Promise.reject(new TypeError('offline')));
  await assert.rejects(s.client.recipes(), (e: ApiError) => e.status === 0);
});

test('source link names the real site', () => {
  const cases: [string | null, string | null][] = [
    ['https://cookpad.com/ua/recipes/1', 'Cookpad'],
    ['https://WWW.Cookpad.com/1', 'Cookpad'],
    ['https://www.example.com/1', 'example.com'],
    ['https://cookpad.com.evil.example/1', 'cookpad.com.evil.example'],
    ['https://evilcookpad.com/1', 'evilcookpad.com'],
    ['https://cookpad.com@evil.example/1', 'evil.example'],
    ['https://c\u043e\u043ekpad.com/1', 'xn--ckpad-jyea.com'],
    ['javascript:alert(1)', null],
    ['https://', null],
    [null, null],
  ];
  for (const [url, name] of cases) assert.equal(sourceName(url), name, String(url));
});

test('an own recipe is sent again, body and all, after a refresh', async () => {
  const s = setup((path, token) => {
    if (path === '/api/auth/refresh') return refreshed();
    return token === 'new' ? json(201, { id: 'own-1' }) : json(401);
  });
  const recipe = { name: 'x', ingredients: [], steps: [], servings: null, totalMinutes: null, author: '', sourceUrl: '', submissionId: '0'.repeat(32) };
  assert.equal(await s.client.addRecipe(recipe), 'own-1');
  assert.deepEqual(s.calls, ['POST /api/own-recipes', 'POST /api/auth/refresh', 'POST /api/own-recipes']);
});

test('the session remembers whose it is, through a refresh', async () => {
  const s = setup((path, token) => {
    if (path === '/api/auth/login') return json(200, { accessToken: 'old', refreshToken: 'r1' });
    if (path === '/api/auth/refresh') return refreshed();
    return token === 'new' ? json(200, { recipeIds: [] }) : json(401);
  });
  await s.client.login('a@b.c', 'x');
  await s.client.plan();
  assert.deepEqual(s.tokens(), { accessToken: 'new', refreshToken: 'r2', email: 'a@b.c' });
});

test('a request is never repeated as another account', async () => {
  let answer = () => {};
  const sent: (string | undefined)[] = [];
  const s = setup((path, token) => {
    if (path === '/api/auth/login') return json(200, { accessToken: 'b', refreshToken: 'rb' });
    sent.push(token);
    // Only A's first try waits; a repeat would be answered at once, so the test fails and does not hang.
    if (sent.length > 1) return json(201, { id: 'own-1' });
    return new Promise<Response>((done) => (answer = () => done(json(401))));
  });
  const recipe = { name: 'x', ingredients: [], steps: [], servings: null, totalMinutes: null, author: '', sourceUrl: '', submissionId: '0'.repeat(32) };
  const save = s.client.addRecipe(recipe);
  await new Promise((done) => setImmediate(done));
  await s.client.login('b@x.com', 'x');
  answer();
  await assert.rejects(save, (e: ApiError) => e.status === 401);
  assert.deepEqual(sent, ['old']);
  assert.deepEqual(s.tokens(), { accessToken: 'b', refreshToken: 'rb', email: 'b@x.com' });
  assert.equal(s.loggedOut(), 0);
});
