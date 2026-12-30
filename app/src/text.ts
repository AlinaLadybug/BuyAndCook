import { ApiError } from './api.ts';

/**
 * quantity * chosen / written in hundredths, half up, and whether that is exact. Whole numbers only:
 * floating point would turn 1.005 into 1.00.
 */
export function hundredths(quantity: number, written: number, chosen: number) {
  const [mantissa, exponent = '0'] = quantity.toPrecision(15).split('e');
  const [whole, fraction = ''] = mantissa.split('.');
  const places = fraction.length - Number(exponent);
  const zeros = (n: number) => BigInt('1' + '0'.repeat(Math.max(0, n)));
  const top = BigInt(whole + fraction) * zeros(-places) * BigInt(chosen) * BigInt(100);
  const bottom = zeros(places) * BigInt(written);
  const two = BigInt(2);
  return { value: Number((top * two + bottom) / (bottom * two)), exact: top % bottom === BigInt(0) };
}

/** "2 ст. л.", "0,5 кг", "за смаком". Quantity 0 is unknown, so only the unit shows. */
export function amount(quantity: number, unit: string) {
  if (!quantity) return unit;
  return `${String(hundredths(quantity, 1, 1).value / 100).replace('.', ',')} ${unit}`.trim();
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
