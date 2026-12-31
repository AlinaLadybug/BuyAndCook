import assert from 'node:assert/strict';
import { test } from 'node:test';
import { firstGrapheme } from '../src/text.ts';

test('the tile letter is a whole character', () => {
  const first = [
    '\u{1F1FA}\u{1F1E6}', // flag
    '\u{1F468}\u200D\u{1F469}\u200D\u{1F467}', // family
    '\u{1F44D}\u{1F3FD}', // skin tone
    '\u2764\uFE0F\u200D\u{1F525}', // heart on fire
    '1\uFE0F\u20E3', // keycap
    '\u{1F3F4}\u{E0067}\u{E0062}\u{E0065}\u{E006E}\u{E0067}\u{E007F}', // flag of England
    '\u0438\u0306', // "й" written as two code points
    '\u{1F35C}',
    'Б',
  ];
  for (const character of first) assert.equal(firstGrapheme(`${character} Борщ`), character, character);
  assert.equal(firstGrapheme(''), '');
});
