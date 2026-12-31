import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ApiError } from '../src/api.ts';
import { addRow, checkDraft, draftAfterSignIn, emptyDraft, isBlank, parseAmount, saveProblem, type Draft } from '../src/draft.ts';

const draft = (patch: Partial<Draft> = {}): Draft => ({ ...emptyDraft(), name: 'Борщ', ...patch });
const row = (name: string, amount: string, unit: string) => [{ id: 1, name, amount, unit }];

test('amounts: comma, dot, fractions, empty', () => {
  for (const [text, value] of [['1,5', 1.5], ['1.5', 1.5], ['1/2', 0.5], ['½', 0.5], ['1 1/2', 1.5], ['', 0]] as const)
    assert.equal(parseAmount(text), value, text);
  for (const text of ['abc', '1,', '-1', '1/0', '1e3']) assert.equal(parseAmount(text), null, text);
});

test('an empty form needs only a name', () => {
  assert.ok(isBlank(emptyDraft()));
  assert.ok(!isBlank({ ...emptyDraft(), author: 'я' }));
  assert.ok(isBlank(addRow(emptyDraft())));
  assert.deepEqual(Object.keys(checkDraft(emptyDraft()).errors), ['name']);
});

test('each form has its own submission id, sent again on a retry', () => {
  const form = draft();
  assert.match(form.submissionId, /^[0-9a-f]{32}$/);
  assert.notEqual(form.submissionId, emptyDraft().submissionId);
  assert.equal(checkDraft(form).recipe.submissionId, form.submissionId);
  assert.equal(checkDraft(addRow(form)).recipe.submissionId, form.submissionId);
});

test('what is sent', () => {
  const { recipe, errors } = checkDraft(
    draft({
      ingredients: [...row(' Капуста ', '0,5', 'кг'), { id: 3, name: 'Сіль', amount: '', unit: '' }, { id: 4, name: 'Яйця', amount: '2', unit: '' }, { id: 5, name: '', amount: '', unit: '' }],
      steps: [{ id: 2, text: 'Перше\n\n друге ' }, { id: 6, text: ' ' }],
      hours: '1',
      minutes: '30',
      servings: '4',
    }),
  );
  assert.deepEqual(errors, {});
  assert.deepEqual(recipe.ingredients, [
    { name: 'Капуста', quantity: 0.5, unit: 'кг' },
    { name: 'Сіль', quantity: 0, unit: 'за смаком' },
    { name: 'Яйця', quantity: 2, unit: 'шт' },
  ]);
  assert.deepEqual(recipe.steps, ['Перше', 'друге']);
  assert.equal(recipe.totalMinutes, 90);
  assert.equal(recipe.servings, 4);
});

test('errors belong to their fields', () => {
  const { errors } = checkDraft(
    draft({ ingredients: row('', 'багато', ''), servings: '0', minutes: '1,5', sourceUrl: 'example.com', steps: [{ id: 2, text: 'x'.repeat(2001) }] }),
  );
  assert.deepEqual(Object.keys(errors).sort(), ['ing-1-amount', 'ing-1-name', 'servings', 'source', 'step-2', 'time']);
  assert.ok(checkDraft(draft({ ingredients: row('Сіль', '1', 'за смаком') })).errors['ing-1-amount']);
  assert.deepEqual(checkDraft(draft({ sourceUrl: 'https://example.com/a' })).errors, {});
});

test('server refusals are said in words', () => {
  assert.equal(saveProblem(new ApiError(400, ['InvalidSourceUrl'])).field, 'source');
  assert.match(saveProblem(new ApiError(409, ['TooManyRecipes'])).text, /200/);
  assert.match(saveProblem(new ApiError(0)).text, /зв’язку/);
  assert.match(saveProblem(new ApiError(500)).text, /Не вдалося/);
});

test('a kept draft goes back to the same account only', () => {
  const form = draft();
  assert.equal(draftAfterSignIn(form, 'Cook@Example.com', 'cook@example.com'), form);
  assert.equal(draftAfterSignIn(form, 'cook@example.com', 'other@example.com'), null);
  // A session stored before the email was kept: nobody can tell whose draft it is.
  assert.equal(draftAfterSignIn(form, undefined, 'cook@example.com'), null);
});
