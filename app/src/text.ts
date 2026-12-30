import { ApiError } from './api.ts';

/** "2 ст. л.", "0,5 кг", "за смаком". Quantity 0 is unknown, so only the unit shows. */
export function amount(quantity: number, unit: string) {
  if (!quantity) return unit;
  return `${String(Math.round(quantity * 100) / 100).replace('.', ',')} ${unit}`.trim();
}

export function plural(n: number, one: string, few: string, many: string) {
  const tens = n % 100;
  const last = n % 10;
  if (tens >= 11 && tens <= 14) return `${n} ${many}`;
  return `${n} ${last === 1 ? one : last >= 2 && last <= 4 ? few : many}`;
}

const codes: Record<string, string> = {
  DuplicateUserName: 'Такий email уже зареєстрований.',
  DuplicateEmail: 'Такий email уже зареєстрований.',
  InvalidEmail: 'Перевірте email.',
  InvalidUserName: 'Перевірте email.',
  PasswordTooShort: 'Пароль закороткий: щонайменше 8 символів.',
  PasswordRequiresDigit: 'Додайте в пароль цифру.',
  PasswordRequiresLower: 'Додайте в пароль малу латинську літеру.',
  PasswordRequiresUpper: 'Додайте в пароль велику латинську літеру.',
  PasswordRequiresNonAlphanumeric: 'Додайте в пароль спеціальний символ (наприклад, ! або #).',
  PasswordRequiresUniqueChars: 'У паролі замало різних символів.',
};

export function errorText(error: unknown) {
  if (error instanceof ApiError) {
    if (error.status === 0) return 'Немає зв’язку із сервером. Перевірте інтернет і спробуйте ще раз.';
    if (error.status === 429) return 'Забагато запитів. Зачекайте хвилину.';
    if (error.status === 401) return 'Увійдіть ще раз.';
    if (error.status === 404) return 'Не знайдено.';
    const known = [...new Set(error.codes.map((code) => codes[code]).filter(Boolean))];
    if (known.length) return known.join('\n');
  }
  return 'Щось пішло не так. Спробуйте ще раз.';
}
