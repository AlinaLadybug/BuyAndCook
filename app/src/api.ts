// Client for docs/CONTRACT.md. No React Native imports, so `node --test` can load it.
import type { NewRecipe } from './draft.ts';

/** `email` says whose session it is; sessions stored before it was added have none. */
export type Tokens = { accessToken: string; refreshToken: string; email?: string };
export type TokenStore = { get(): Promise<Tokens | null>; set(tokens: Tokens | null): Promise<void> };

export type RecipeSummary = { id: string; name: string; imageUrl: string | null; ingredientCount: number; isOwn?: boolean };
export type Ingredient = { name: string; quantity: number; unit: string };
export type Recipe = {
  id: string;
  name: string;
  imageUrl: string | null;
  sourceUrl: string | null;
  author?: string | null;
  /** Null when unknown; an older server does not send these two at all. */
  servings?: number | null;
  totalMinutes?: number | null;
  ingredients: Ingredient[];
  steps: string[];
  /** Added by the person who sees it. */
  isOwn?: boolean;
};

/** Site name for the source link; null when it is not a web address. Same rule as the web panel. */
export function sourceName(url: string | null): string | null {
  if (!url || !/^https?:\/\//i.test(url)) return null;
  try {
    const host = new URL(url).hostname;
    if (host === 'cookpad.com' || host.endsWith('.cookpad.com')) return 'Cookpad';
    return host.replace(/^www\./, '');
  } catch {
    return null;
  }
}

/** status 0 means no answer: network failure or timeout. */
export class ApiError extends Error {
  status: number;
  codes: string[];

  constructor(status: number, codes: string[] = []) {
    super(`API error ${status}`);
    this.status = status;
    this.codes = codes;
  }
}

type Options = {
  baseUrl: string;
  store: TokenStore;
  fetch?: typeof fetch;
  onLoggedOut?: () => void;
  onSlow?: (slow: boolean) => void;
  timeoutMs?: number;
  slowMs?: number;
};

export function createClient(options: Options) {
  const { baseUrl, store, onLoggedOut, onSlow, timeoutMs = 90_000, slowMs = 4_000 } = options;
  const doFetch = options.fetch ?? ((input, init) => fetch(input, init));
  let slowCount = 0;
  let refreshing: Promise<Tokens | null> | null = null;

  async function send(method: string, path: string, body?: unknown, accessToken?: string) {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (accessToken) headers.Authorization = `Bearer ${accessToken}`;

    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), timeoutMs);
    let isSlow = false;
    const slow = setTimeout(() => {
      isSlow = true;
      if (slowCount++ === 0) onSlow?.(true);
    }, slowMs);

    try {
      const response = await doFetch(baseUrl + path, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: controller.signal,
      });
      const text = await response.text();
      let data: any;
      try {
        data = text ? JSON.parse(text) : undefined;
      } catch {
        // A sleeping host may answer with an HTML page; /api itself never does.
        throw new ApiError(response.ok ? 503 : response.status);
      }
      return { status: response.status, ok: response.ok, data };
    } catch (error) {
      throw error instanceof ApiError ? error : new ApiError(0);
    } finally {
      clearTimeout(timeout);
      clearTimeout(slow);
      if (isSlow && --slowCount === 0) onSlow?.(false);
    }
  }

  function unwrap(result: { status: number; ok: boolean; data: any }) {
    if (!result.ok) throw new ApiError(result.status, Object.keys(result.data?.errors ?? {}));
    return result.data;
  }

  async function logOut() {
    await store.set(null);
    onLoggedOut?.();
  }

  /** One refresh at a time: parallel 401s share it. Null means the session is over. */
  function refresh(tokens: Tokens) {
    refreshing ??= (async () => {
      const result = await send('POST', '/api/auth/refresh', { refreshToken: tokens.refreshToken });
      // The user may have signed out while we were waiting.
      if ((await store.get())?.refreshToken !== tokens.refreshToken) return store.get();
      if (result.status === 401) return null;
      const data = unwrap(result);
      const next = { ...tokens, accessToken: data.accessToken, refreshToken: data.refreshToken };
      await store.set(next);
      return next;
    })().finally(() => {
      refreshing = null;
    });
    return refreshing;
  }

  async function authed(method: string, path: string, body?: unknown) {
    const tokens = await store.get();
    if (!tokens) {
      onLoggedOut?.();
      throw new ApiError(401);
    }
    let result = await send(method, path, body, tokens.accessToken);
    if (result.status === 401) {
      // Another request may have refreshed already.
      let next = await store.get();
      if (next?.accessToken === tokens.accessToken) next = await refresh(tokens);
      // Another account signed in meanwhile: never repeat this request as them, and keep their session.
      if (next && next.email !== tokens.email) throw new ApiError(401);
      if (next) result = await send(method, path, body, next.accessToken);
      if (!next || result.status === 401) {
        await logOut();
        throw new ApiError(401);
      }
    }
    return unwrap(result);
  }

  async function login(email: string, password: string) {
    const data = unwrap(await send('POST', '/api/auth/login', { email, password }));
    await store.set({ accessToken: data.accessToken, refreshToken: data.refreshToken, email });
  }

  const id = encodeURIComponent;

  return {
    login,
    async register(email: string, password: string) {
      unwrap(await send('POST', '/api/auth/register', { email, password }));
      await login(email, password);
    },
    signOut: logOut,
    async deleteAccount() {
      await authed('DELETE', '/api/account');
      await logOut();
    },
    // With the token: the person's own recipes come only then.
    recipes: async (): Promise<RecipeSummary[]> => authed('GET', '/api/recipes'),
    addRecipe: async (recipe: NewRecipe): Promise<string> => (await authed('POST', '/api/own-recipes', recipe)).id,
    deleteRecipe: async (recipeId: string): Promise<void> => authed('DELETE', `/api/own-recipes/${id(recipeId)}`),
    recipe: async (recipeId: string): Promise<Recipe> => authed('GET', `/api/recipes/${id(recipeId)}`),
    plan: async (): Promise<string[]> => (await authed('GET', '/api/plan')).recipeIds,
    addToPlan: async (recipeId: string): Promise<void> => authed('PUT', `/api/plan/${id(recipeId)}`),
    removeFromPlan: async (recipeId: string): Promise<void> => authed('DELETE', `/api/plan/${id(recipeId)}`),
    shoppingList: async (): Promise<Ingredient[]> => (await authed('GET', '/api/shopping-list')).items,
  };
}

export type Client = ReturnType<typeof createClient>;
