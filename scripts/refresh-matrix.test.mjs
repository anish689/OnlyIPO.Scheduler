import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import test from 'node:test';
import { partitions } from './refresh-health.mjs';

// Exercise the checked-in matrix expression, not a parallel implementation.
// Fixture inputs are strings; no workflow step or network call is executed.
function matrix(environment, event, task) {
  const source = readFileSync(new URL(`../.github/workflows/${environment}-refresh.yml`, import.meta.url), 'utf8');
  const expression = source.match(/^        status: \$\{\{ (.+) \}\}$/m)?.[1];
  assert.ok(expression, 'Expected a single explicit matrix expression');
  return runInNewContext(expression, {
    github: { event_name: event }, inputs: { task }, fromJSON: JSON.parse,
    format: (template, value) => template.replace('{0}', value),
  }, { timeout: 1000 });
}

for (const environment of ['staging', 'production']) {
  test(`${environment}: scheduled and explicit full recovery cover the same six partitions once`, () => {
    for (const [event, task] of [['schedule', undefined], ['workflow_dispatch', 'all']]) {
      assert.deepEqual(matrix(environment, event, task), partitions);
    }
  });
  test(`${environment}: targeted recovery does not expand into other partitions`, () => {
    for (const task of ['tracking', 'financials', 'financials-three-sources', 'financials-audited-sources']) {
      assert.deepEqual(matrix(environment, 'workflow_dispatch', task), [task]);
    }
  });
}
test('staging catalogue-only recovery preserves the existing four-partition scope', () => {
  assert.deepEqual(matrix('staging', 'workflow_dispatch', 'ipo'), partitions.slice(0, 4));
});
test('production individual catalogue partitions stay isolated', () => {
  for (const task of partitions.slice(0, 4)) {
    assert.deepEqual(matrix('production', 'workflow_dispatch', task), [task]);
  }
});
