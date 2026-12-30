import assert from 'node:assert/strict';
import { test } from 'node:test';
import { duration, known, listAmount, mostServings, resetTarget, scale, stepsNote } from '../src/servings.ts';
import { amount } from '../src/text.ts';

const text = (quantity: number, unit: string, written: number, chosen: number) => {
  const s = scale(quantity, unit, written, chosen);
  return s.mark + amount(s.quantity, s.unit);
};

test('scales and rounds like the website', () => {
  const cases: [number, string, number, number, string][] = [
    [1, 'шт', 2, 1, '0,5 шт'],
    [0.5, 'ч. л.', 4, 2, '0,25 ч. л.'],
    [1.5, 'ст. л.', 2, 4, '3 ст. л.'],
    [1, 'шт', 3, 1, '≈0,33 шт'],
    [2, 'л', 3, 1, '≈0,67 л'],
    [100, 'г', 3, 3, '100 г'],
    [100, 'г', 3, 1, '≈33,33 г'],
    [0.333, 'ч. л.', 3, 6, '≈0,67 ч. л.'],
    [2.01, 'г', 2, 1, '≈1,01 г'],
    [800, 'г', 4, 20, '4000 г'],
    [1.2, 'кг', 4, 1, '0,3 кг'],
    [0.25, 'ч. л.', 100, 1, 'менше 0,01 ч. л.'],
    [1e-7, 'г', 1, 2, 'менше 0,01 г'],
    [1, 'зубчик', 2, 4, '2 зубчики'],
    [2, 'зубчики', 2, 5, '5 зубчиків'],
    [2, 'зубчики', 4, 2, '1 зубчик'],
    [1, 'зубчик', 2, 1, '0,5 зубчика'],
    [1, 'щіпка', 1, 11, '11 щіпок'],
    [1, 'банка', 1, 21, '21 банка'],
    [1, 'пучок', 2, 3, '1,5 пучка'],
    [2, 'головка', 4, 3, '1,5 головки'],
    [0, 'за смаком', 2, 7, 'за смаком'],
  ];
  for (const [quantity, unit, written, chosen, expected] of cases)
    assert.equal(text(quantity, unit, written, chosen), expected, `${quantity} ${unit} ${written}->${chosen}`);
});

test('the written number of servings changes nothing', () => {
  assert.deepEqual(scale(2, 'головка', 4, 4), { mark: '', quantity: 2, unit: 'головка' });
  assert.deepEqual(scale(2, 'головка', 0, 0), { mark: '', quantity: 2, unit: 'головка' });
});

test('missing fields are unknown', () => {
  assert.deepEqual([known(undefined), known(null), known(0), known(6)], [0, 0, 0, 6]);
});

test('the stepper reaches 20, or the recipe number if larger', () => {
  assert.deepEqual([mostServings(6), mostServings(24)], [20, 24]);
});

test('cooking time', () => {
  assert.deepEqual([45, 60, 90, 120].map(duration), ['45 хв', '1 год', '1 год 30 хв', '2 год']);
});

test('the note above the steps is in the accusative', () => {
  const tail = (n: number) => stepsNote(n).split('вона на ')[1];
  assert.deepEqual([1, 2, 6, 11, 21].map(tail), [
    '1 порцію, як у рецепті.',
    '2 порції, як у рецепті.',
    '6 порцій, як у рецепті.',
    '11 порцій, як у рецепті.',
    '21 порцію, як у рецепті.',
  ]);
});

test('an amount as written rounds in decimal, like the website', () => {
  const cases: [number, string, string][] = [
    [0.145, 'кг', '0,15 кг'],
    [1.005, 'л', '1,01 л'],
    [2.675, 'ст. л.', '2,68 ст. л.'],
    [0.144999, 'кг', '0,14 кг'],
    [0.1 + 0.2, 'кг', '0,3 кг'],
    [500, 'г', '500 г'],
    [2, 'зубчики', '2 зубчики'],
    [0, 'за смаком', 'за смаком'],
  ];
  for (const [quantity, unit, expected] of cases) assert.equal(amount(quantity, unit), expected, String(quantity));
  assert.equal(text(0.145, 'кг', 4, 4), '0,15 кг');
});

test('the focus after a reset never goes to a disabled button', () => {
  assert.deepEqual([1, 2, 24].map(resetTarget), ['more', 'fewer', 'fewer']);
});

test('a line of the shopping list is marked like on the website', () => {
  assert.equal(listAmount(233.333333333333, 'г'), '≈233,33 г');
  assert.equal(listAmount(0.0025, 'пучка'), 'менше 0,01 пучка');
  assert.equal(listAmount(1.5, 'кг'), '1,5 кг');
  assert.equal(listAmount(0, 'за смаком'), 'за смаком');
});
