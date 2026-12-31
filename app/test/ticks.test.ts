import assert from 'node:assert/strict';
import { test } from 'node:test';
import { keyOf, planGate, presentTicks } from '../src/ticks.ts';

const oil = { name: 'Олія', unit: 'ст. л.', quantity: 2 };
const beet = { name: 'Буряк', unit: 'шт', quantity: 2 };

test('a tick goes when its product leaves the list', () => {
  const ticks = [keyOf(oil), keyOf(beet)];
  assert.deepEqual(presentTicks(ticks, [oil]), [keyOf(oil)]);
  assert.deepEqual(presentTicks(ticks, []), []);
});

test('another amount of the same product keeps the tick', () => {
  const ticks = [keyOf(oil)];
  assert.equal(presentTicks(ticks, [{ ...oil, quantity: 5 }]), ticks);
});

test('a list read while the plan is being saved is not trusted', async () => {
  const gate = planGate();
  const read = () => gate.read(async () => []);
  assert.equal((await read()).settled, true);

  let finish = () => {};
  const change = gate.change(() => new Promise<void>((done) => (finish = done)));
  assert.equal((await read()).settled, false);
  // Asked before the change ended, answered after it.
  let answer = () => {};
  const late = gate.read(() => new Promise<void>((done) => (answer = done)));
  finish();
  await change;
  answer();
  assert.equal((await late).settled, false);
  assert.equal((await read()).settled, true);

  await assert.rejects(gate.change(() => Promise.reject(new Error('offline'))));
  assert.equal((await read()).settled, true);
});
