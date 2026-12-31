// The form of an own recipe, same rules and words as the website (RecipeFormModel.cs).
// No React Native imports, so `node --test` can load it.
import { ApiError, type Ingredient } from './api.ts';

const TO_TASTE = 'за смаком';
const limits = { name: 200, unit: 50, ingredients: 100, quantity: 1_000_000, steps: 60, step: 2000 };

export type Row = { id: number; name: string; amount: string; unit: string };
export type Draft = {
  name: string;
  servings: string;
  hours: string;
  minutes: string;
  ingredients: Row[];
  steps: { id: number; text: string }[];
  author: string;
  sourceUrl: string;
  lastId: number;
  /** One per filled form, so a retry after a lost reply adds nothing. */
  submissionId: string;
};

export type NewRecipe = {
  name: string;
  ingredients: Ingredient[];
  steps: string[];
  servings: number | null;
  totalMinutes: number | null;
  author: string;
  sourceUrl: string;
  submissionId: string;
};

/** Error texts by field: "name", "ing-{id}-name|amount|unit", "ingredients", "step-{id}", "steps", "servings", "time", "source". */
export type Errors = Record<string, string>;

export const emptyDraft = (): Draft => ({
  name: '',
  servings: '',
  hours: '',
  minutes: '',
  ingredients: [{ id: 1, name: '', amount: '', unit: '' }],
  steps: [{ id: 2, text: '' }],
  author: '',
  sourceUrl: '',
  lastId: 2,
  // 32 hex digits. Not a secret, so Math.random will do.
  submissionId: Array.from({ length: 32 }, () => Math.floor(Math.random() * 16).toString(16)).join(''),
});

/** The draft left by a refused session goes back to the same account only. */
export const draftAfterSignIn = (draft: Draft | null, before: string | undefined, email: string) =>
  before?.toLowerCase() === email.toLowerCase() ? draft : null;

export const addRow = (d: Draft): Draft => ({
  ...d,
  lastId: d.lastId + 1,
  ingredients: [...d.ingredients, { id: d.lastId + 1, name: '', amount: '', unit: '' }],
});

export const addStep = (d: Draft): Draft => ({
  ...d,
  lastId: d.lastId + 1,
  steps: [...d.steps, { id: d.lastId + 1, text: '' }],
});

const blank = (...texts: string[]) => !texts.join('').trim();
const blankRow = (row: Row) => blank(row.name, row.amount, row.unit);

/** Nothing typed: the form can be left without a question. */
export const isBlank = (d: Draft) =>
  blank(d.name, d.servings, d.hours, d.minutes, d.author, d.sourceUrl, ...d.steps.map((s) => s.text)) &&
  d.ingredients.every(blankRow);

const fractions: Record<string, number> = { '½': 0.5, '¼': 0.25, '¾': 0.75, '⅓': 1 / 3, '⅔': 2 / 3, '⅛': 0.125 };

/** "1,5", "1.5", "1/2", "½", "1 1/2"; empty is 0, an unknown amount. Null when it is not a number. */
export function parseAmount(text: string): number | null {
  const trimmed = text.trim();
  if (!trimmed) return 0;
  const part = /^(?:(\d+)(?:\s+(?=\d+\/)|\s*(?=[½¼¾⅓⅔⅛])))?(?:(\d+)\/(\d+)|([½¼¾⅓⅔⅛]))$/.exec(trimmed);
  let value: number;
  if (part) {
    const [, whole, top, bottom, sign] = part;
    value = Number(whole ?? 0) + (sign ? fractions[sign] : Number(top) / Number(bottom));
  } else if (/^\d+([.,]\d+)?$/.test(trimmed)) value = Number(trimmed.replace(',', '.'));
  else return null;
  if (!Number.isFinite(value)) return null;
  // An amount too small to keep stays as it is: rounded to 0 it would read as unknown.
  const rounded = Math.round(value * 1000) / 1000;
  return value > 0 && !rounded ? value : rounded;
}

const messages = {
  InvalidName: `Назва рецепта має бути від 1 до ${limits.name} знаків.`,
  InvalidSourceUrl: 'Посилання має починатися з http:// або https://.',
  InvalidServings: 'Порції: ціле число від 1 до 100.',
  InvalidTotalMinutes: 'Час: цілі числа, разом від 1 хвилини до 168 годин.',
  TooManyIngredients: `Забагато інгредієнтів: не більше ${limits.ingredients}.`,
  InvalidIngredient: `Перевір інгредієнти: назва до ${limits.name} знаків, одиниця до ${limits.unit}, кількість до 1 000 000.`,
  TooManySteps: `Забагато кроків: не більше ${limits.steps}.`,
  StepTooLong: `Крок задовгий: не більше ${limits.step} знаків. Поділи його на кілька.`,
  TooManyRecipes: 'У тебе вже 200 власних рецептів, це найбільше. Видали якийсь, щоб додати новий.',
  TooLarge: 'Рецепт завеликий. Скороти кроки чи назви інгредієнтів.',
};

const fieldOf: Record<string, string> = {
  InvalidName: 'name',
  InvalidSourceUrl: 'source',
  InvalidServings: 'servings',
  InvalidTotalMinutes: 'time',
  TooManyIngredients: 'ingredients',
  TooManySteps: 'steps',
};

/** Digits only; empty is 0, anything else is NaN and fails a range check. */
const whole = (text: string) => (/^\d*$/.test(text.trim()) ? Number(text.trim()) : NaN);

/** What to send; `errors` is empty when it may be sent. */
export function checkDraft(d: Draft): { recipe: NewRecipe; errors: Errors } {
  const errors: Errors = {};

  const name = d.name.trim();
  if (!name) errors.name = 'Напиши назву рецепта.';
  else if (name.length > limits.name) errors.name = messages.InvalidName;

  const ingredients: Ingredient[] = [];
  for (const row of d.ingredients.filter((r) => !blankRow(r))) {
    const key = `ing-${row.id}-`;
    const item = row.name.trim();
    const unit = row.unit.trim();
    const amount = parseAmount(row.amount);
    if (!item) errors[`${key}name`] = 'Напиши назву інгредієнта або прибери рядок.';
    else if (item.length > limits.name) errors[`${key}name`] = `Назва інгредієнта задовга: не більше ${limits.name} знаків.`;
    if (amount === null) errors[`${key}amount`] = 'Напиши кількість числом, наприклад 1,5 або 1/2, чи лиши поле порожнім.';
    else if (amount > 0 && Math.round(amount * 1000) === 0)
      errors[`${key}amount`] = 'Кількість замала: вибери меншу одиницю, наприклад г замість кг.';
    else if (amount > limits.quantity) errors[`${key}amount`] = 'Кількість завелика: не більше 1 000 000.';
    else if (amount > 0 && unit.toLowerCase() === TO_TASTE)
      errors[`${key}amount`] = 'Для «за смаком» кількість не потрібна: прибери число або напиши іншу одиницю.';
    if (unit.length > limits.unit) errors[`${key}unit`] = `Одиниця задовга: не більше ${limits.unit} знаків.`;
    ingredients.push({ name: item, quantity: amount ?? 0, unit: amount ? unit || 'шт' : TO_TASTE });
  }
  if (ingredients.length > limits.ingredients) errors.ingredients = messages.TooManyIngredients;

  // The server keeps no line breaks inside a step: each line is a step of its own.
  const steps: string[] = [];
  for (const step of d.steps) {
    const lines = step.text.split('\n').map((line) => line.trim()).filter(Boolean);
    if (lines.some((line) => line.length > limits.step)) errors[`step-${step.id}`] = messages.StepTooLong;
    steps.push(...lines);
  }
  if (steps.length > limits.steps) errors.steps = messages.TooManySteps;

  let servings: number | null = null;
  if (d.servings.trim()) {
    servings = whole(d.servings);
    if (!(servings >= 1 && servings <= 100)) errors.servings = messages.InvalidServings;
  }

  let totalMinutes: number | null = null;
  if (!blank(d.hours, d.minutes)) {
    totalMinutes = whole(d.hours) * 60 + whole(d.minutes);
    if (!(totalMinutes >= 1 && totalMinutes <= 10080)) errors.time = messages.InvalidTotalMinutes;
  }

  const sourceUrl = d.sourceUrl.trim();
  if (sourceUrl && !/^https?:\/\/[^\s/?#]+\S*$/i.test(sourceUrl)) errors.source = messages.InvalidSourceUrl;

  return {
    recipe: { name, ingredients, steps, servings, totalMinutes, author: d.author.trim(), sourceUrl, submissionId: d.submissionId },
    errors,
  };
}

/** Why the recipe was not saved, and the field it belongs to, if any. */
export function saveProblem(error: unknown): { text: string; field?: string } {
  if (error instanceof ApiError) {
    const code = error.codes.find((c) => c in messages) as keyof typeof messages | undefined;
    if (code) return { text: messages[code], field: fieldOf[code] };
    if (error.status === 0) return { text: 'Немає зв’язку із сервером. Набране лишилося на місці, спробуй ще раз.' };
    if (error.status === 429) return { text: 'Забагато запитів. Зачекай хвилину й спробуй ще раз.' };
  }
  return { text: 'Не вдалося зберегти рецепт. Набране лишилося на місці, спробуй ще раз.' };
}
