// Ticks of the shopping list. No React Native imports, so `node --test` can load it.
import type { Ingredient } from './api.ts';

// The amount is part of the key: a bigger amount needs buying again.
export const keyOf = (item: Ingredient) => JSON.stringify([item.name, item.unit, item.quantity]);

const product = (name: unknown, unit: unknown) => JSON.stringify([name, unit]);

/** Ticks whose product is still in the list; the same array when all are. Same rule as the website. */
export function presentTicks(ticks: string[], items: Ingredient[]) {
  const present = new Set(items.map((item) => product(item.name, item.unit)));
  const kept = ticks.filter((tick) => {
    const [name, unit] = JSON.parse(tick);
    return present.has(product(name, unit));
  });
  return kept.length === ticks.length ? ticks : kept;
}

/** Tells whether a list that was read can be trusted: no plan change was being saved meanwhile. */
export function planGate() {
  let pending = 0;
  let version = 0;
  return {
    async change<T>(save: () => Promise<T>) {
      pending++;
      version++;
      try {
        return await save();
      } finally {
        pending--;
        version++;
      }
    },
    async read<T>(load: () => Promise<T>) {
      const seen = version;
      const data = await load();
      return { data, settled: !pending && seen === version };
    },
  };
}
