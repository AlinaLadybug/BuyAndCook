// In-memory stand-in for the API in docs/CONTRACT.md, for app development only.
// DELAY_MS simulates a sleeping host; POST /mock/expire invalidates access tokens.
import { createServer } from 'node:http';
import { createHash, randomUUID } from 'node:crypto';

const port = Number(process.env.PORT ?? 5170);
const delay = Number(process.env.DELAY_MS ?? 0);
const recipes = [
  { id: 'src-1', name: 'Борщ', imageUrl: null, sourceUrl: 'https://example.com/borshch', servings: 6, totalMinutes: 90,
    ingredients: [{ name: 'Буряк', quantity: 2, unit: 'шт' }, { name: 'Капуста', quantity: 0.5, unit: 'кг' }, { name: 'Олія', quantity: 2, unit: 'ст. л.' }, { name: 'Часник', quantity: 2, unit: 'зубчики' }, { name: 'Сіль', quantity: 0, unit: 'за смаком' }],
    steps: ['Зваріть бульйон.', 'Потушкуйте буряк і додайте в каструлю.'] },
  { id: 'src-2', name: 'Деруни', imageUrl: `http://localhost:${port}/mock/deruny.svg`, sourceUrl: null,
    ingredients: [{ name: 'Картопля', quantity: 1, unit: 'кг' }, { name: 'Олія', quantity: 3, unit: 'ст. л.' }],
    steps: ['Натріть картоплю.', 'Смажте з обох боків.'] },
  // src-2 has no servings or time, like an older server; src-3 has more servings than the stepper's usual 20.
  { id: 'src-3', name: 'Сирники', imageUrl: null, sourceUrl: null, servings: 24, totalMinutes: 45,
    ingredients: [{ name: 'Сир кисломолочний', quantity: 500, unit: 'г' }], steps: ['Змішайте і обсмажте.'] },
];

const users = new Map();
const access = new Map();
const refresh = new Map();

function tokens(email) {
  const accessToken = randomUUID();
  const refreshToken = randomUUID();
  access.set(accessToken, email);
  refresh.set(refreshToken, email);
  return { tokenType: 'Bearer', accessToken, expiresIn: 3600, refreshToken };
}

createServer(async (req, res) => {
  const reply = (status, body, type = 'application/json') => {
    res.writeHead(status, {
      'Access-Control-Allow-Origin': '*',
      'Access-Control-Allow-Headers': 'Authorization, Content-Type',
      'Access-Control-Allow-Methods': 'GET, POST, PUT, DELETE',
      'Content-Type': `${type}; charset=utf-8`,
    });
    res.end(body === undefined ? '' : type === 'application/json' ? JSON.stringify(body) : body);
  };
  if (req.method === 'OPTIONS') return reply(204);
  let raw = '';
  for await (const chunk of req) raw += chunk;
  const body = raw ? JSON.parse(raw) : {};
  const path = req.url.split('?')[0];
  const route = `${req.method} ${path}`;
  console.log(route, req.url.includes('?') ? '(has query)' : '');

  if (route === 'GET /mock/deruny.svg')
    return reply(200, '<svg xmlns="http://www.w3.org/2000/svg" width="400" height="300"><rect width="400" height="300" fill="#d99a3d"/><circle cx="150" cy="150" r="80" fill="#8a5a1c"/><circle cx="270" cy="170" r="70" fill="#a86f24"/></svg>', 'image/svg+xml');
  if (route === 'GET /silpo') return reply(200, '<h1>/silpo (mock)</h1>', 'text/html');
  if (route === 'POST /mock/expire') { access.clear(); return reply(204); }
  if (delay) await new Promise((done) => setTimeout(done, delay));

  if (route === 'POST /api/auth/register') {
    if (users.has(body.email)) return reply(400, { errors: { DuplicateUserName: ['taken'] } });
    if ((body.password ?? '').length < 6) return reply(400, { errors: { PasswordTooShort: ['short'] } });
    users.set(body.email, { password: body.password, plan: new Set(), own: [] });
    return reply(200);
  }
  if (route === 'POST /api/auth/login')
    return users.get(body.email)?.password === body.password && body.password ? reply(200, tokens(body.email)) : reply(401);
  if (route === 'POST /api/auth/refresh') {
    const email = refresh.get(body.refreshToken);
    return users.has(email) ? reply(200, tokens(email)) : reply(401);
  }
  // Public routes: a token, when sent, must be good, and adds the person's own recipes.
  const bearer = req.headers.authorization?.slice(7);
  const visitor = users.get(access.get(bearer));
  const all = [...recipes, ...(visitor?.own ?? [])];
  if (route === 'GET /api/recipes') {
    if (bearer && !visitor) return reply(401);
    return reply(200, all.map((r) => ({ id: r.id, name: r.name, imageUrl: r.imageUrl, ingredientCount: r.ingredients.length, isOwn: !!r.isOwn })));
  }
  const detail = path.match(/^\/api\/recipes\/([^/]+)$/);
  if (detail && req.method === 'GET') {
    if (bearer && !visitor) return reply(401);
    const recipe = all.find((r) => r.id === decodeURIComponent(detail[1]));
    return recipe ? reply(200, recipe) : reply(404);
  }

  const email = access.get(req.headers.authorization?.slice(7));
  const user = users.get(email);
  if (!user) return reply(401);
  if (route === 'DELETE /api/account') { users.delete(email); return reply(204); }
  if (route === 'POST /api/own-recipes') {
    if (!body.name?.trim()) return reply(400, { errors: { InvalidName: ['name is required.'] } });
    const { submissionId, ...recipe } = body;
    // As the server: the same content with the same submissionId is the same recipe.
    const id = `own-${/^[0-9a-f]{32}$/i.test(submissionId)
      ? createHash('sha256').update(JSON.stringify([submissionId.toLowerCase(), recipe])).digest('hex').slice(0, 32)
      : randomUUID().replaceAll('-', '')}`;
    if (!user.own.some((r) => r.id === id)) user.own.push({ ...recipe, id, imageUrl: null, isOwn: true });
    return reply(201, { id });
  }
  const own = path.match(/^\/api\/own-recipes\/([^/]+)$/);
  if (own && req.method === 'DELETE') {
    const id = decodeURIComponent(own[1]);
    user.own = user.own.filter((r) => r.id !== id);
    user.plan.delete(id);
    return reply(204);
  }
  if (route === 'GET /api/plan') return reply(200, { recipeIds: [...user.plan] });
  const planned = path.match(/^\/api\/plan\/([^/]+)$/);
  if (planned) {
    const id = decodeURIComponent(planned[1]);
    if (req.method === 'PUT') {
      if (!all.some((r) => r.id === id)) return reply(404);
      user.plan.add(id);
    } else user.plan.delete(id);
    return reply(204);
  }
  if (route === 'GET /api/shopping-list') {
    const items = new Map();
    for (const r of all.filter((r) => user.plan.has(r.id)))
      for (const i of r.ingredients) {
        const key = `${i.name}|${i.unit}`;
        items.set(key, { ...i, quantity: i.quantity + (items.get(key)?.quantity ?? 0) });
      }
    return reply(200, { items: [...items.values()] });
  }
  reply(404);
}).listen(port, () => console.log(`mock API on http://localhost:${port}`));
