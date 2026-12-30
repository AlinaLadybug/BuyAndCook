// Servings and cooking time, same rules as the website (ServingsScale.cs). Amounts are only recalculated
// for the screen: always from the recipe as written, the unit is never converted.
import { amount, hundredths, plural } from './text.ts';

/** The servings of a recipe; 0 when unknown (null, or an older server that does not send the field). */
export const known = (value: number | null | undefined) => (value && value > 0 ? value : 0);

/** The most the stepper offers: 20, or the recipe's own number if larger. */
export const mostServings = (written: number) => Math.max(20, written);

/** Where the screen reader goes after "Як у рецепті": "−" is disabled for a recipe for 1 serving. */
export const resetTarget = (written: number) => (written > 1 ? 'fewer' : 'more');

/** "45 хв", "1 год", "1 год 30 хв". */
export function duration(minutes: number) {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return [hours ? `${hours} год` : '', rest ? `${rest} хв` : ''].filter(Boolean).join(' ');
}

// The forms of one counted unit: for 1, for 2-4, for 5 and more, for a fraction. As on the server.
const counted = [
  ['зубчик', 'зубчики', 'зубчиків', 'зубчика'],
  ['щіпка', 'щіпки', 'щіпок', 'щіпки'],
  ['пучок', 'пучки', 'пучків', 'пучка'],
  ['банка', 'банки', 'банок', 'банки'],
  ['головка', 'головки', 'головок', 'головки'],
  ['пакетик', 'пакетики', 'пакетиків', 'пакетика'],
];

function unitFor(unit: string, shown: number) {
  const lower = unit.trim().toLowerCase();
  const forms = counted.find((f) => f.includes(lower));
  if (!forms) return unit;
  if (!Number.isInteger(shown)) return forms[3];
  const tens = shown % 100;
  const last = shown % 10;
  if (last === 1 && tens !== 11) return forms[0];
  return forms[last >= 2 && last <= 4 && (tens < 12 || tens > 14) ? 1 : 2];
}

/** An amount of a recipe for `written` servings, for `chosen` of them. The mark goes before the amount. */
export function scale(quantity: number, unit: string, written: number, chosen: number) {
  // 0 means the amount is unknown: there is nothing to recalculate.
  if (written === chosen || !(quantity > 0)) return { mark: '', quantity, unit };
  return rounded(quantity, unit, written, chosen);
}

/** A line of the shopping list: the server sends it unrounded, the website shows it by the same rule. */
export function listAmount(quantity: number, unit: string) {
  if (!(quantity > 0)) return unit;
  const line = rounded(quantity, unit, 1, 1);
  return line.mark + amount(line.quantity, line.unit);
}

function rounded(quantity: number, unit: string, written: number, chosen: number) {
  const { value, exact } = hundredths(quantity, written, chosen);
  // A small amount never turns into nothing.
  const shown = value ? value / 100 : 0.01;
  const mark = !value ? 'менше ' : exact ? '' : '≈';
  return { mark, quantity: shown, unit: unitFor(unit, shown) };
}

/** Above the steps: they still speak of the servings as written. */
export const stepsNote = (written: number) =>
  `Кількість у кроках не перераховано: вона на ${plural(written, 'порцію', 'порції', 'порцій')}, як у рецепті.`;
