import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import test from 'node:test';
import { partitions, refreshPolicy } from './refresh-health.mjs';

const checker = new URL('./check-refresh.mjs', import.meta.url).href;
const marker = refreshPolicy().marker;
const incident = { number: 82, title: '[operations] Staging refresh needs attention', body: marker, user: { login: 'github-actions[bot]' } };
const run = { id: 1, event: 'schedule', head_branch: 'main', created_at: new Date(Date.now() - 60000).toISOString(), status: 'completed', html_url: 'https://github.com/example/repo/actions/runs/1' };
const jobs = partitions.map(p => ({ name: `refresh (${p})`, conclusion: 'success', completed_at: run.created_at }));
const history = (runs, byRun) => [
  ['GET', 'actions/workflows/staging-refresh.yml/runs?branch=main&event=schedule&per_page=30', { workflow_runs: runs }],
  ...runs.map(r => ['GET', `actions/runs/${r.id}/jobs?per_page=100`, { jobs: byRun[r.id] }])
];

// Execute the real CLI with a strict in-process fake: an unexpected request,
// including an issue write in read-only mode, fails before any network access.
function execute(args, expected) {
  const script = `
    import assert from 'node:assert/strict';
    const expected = ${JSON.stringify(expected)};
    process.argv = ['node', 'check-refresh.mjs', ...${JSON.stringify(args)}];
    globalThis.fetch = async (url, options) => {
      const next = expected.shift();
      assert.ok(next, 'Unexpected API call');
      assert.equal(options.method, next[0]);
      assert.equal(url, 'https://api.github.com/repos/example/repo/' + next[1]);
      if (next[3]) for (const [key, value] of Object.entries(next[3])) assert.equal(JSON.parse(options.body)[key], value);
      return { ok: true, json: async () => next[2] };
    };
    await import(${JSON.stringify(checker)});
    assert.equal(expected.length, 0, 'Required API calls were not made');
  `;
  return spawnSync(process.execPath, ['--input-type=module', '--eval', script], {
    encoding: 'utf8', env: { PATH: process.env.PATH, GITHUB_REPOSITORY: 'example/repo', GH_TOKEN: 'fixture-secret', REFRESH_ENVIRONMENT: 'staging' }
  });
}

test('read-only mode never accesses issues and preserves unhealthy exit status', () => {
  const result = execute(['--read-only'], history([], {}));
  assert.equal(result.status, 1);
  assert.equal(result.stderr, '');
  assert.match(result.stdout, /No scheduled run found/);
  assert.doesNotMatch(result.stdout, /fixture-secret/);
});
test('read-only healthy diagnostics exit successfully without issue access', () => {
  const result = execute(['--read-only'], history([run], { 1: jobs }));
  assert.equal(result.status, 0, result.stderr);
  assert.match(result.stdout, /financials: completed/);
});
test('default watchdog still creates a missing-cycle incident and fails', () => {
  const result = execute([], [...history([], {}), ['GET', 'issues?state=open&per_page=100&page=1', []],
    ['POST', 'issues', {}, { title: incident.title }]]);
  assert.equal(result.status, 1);
  assert.equal(result.stderr, '');
});
test('newer skipped partition updates incident instead of closing after older success', () => {
  const latest = { ...run, id: 2, created_at: new Date().toISOString() };
  const incomplete = jobs.map(j => j.name === 'refresh (financials)' ? { ...j, conclusion: 'skipped' } : j);
  const result = execute([], [...history([latest, run], { 1: jobs, 2: incomplete }),
    ['GET', 'issues?state=open&per_page=100&page=1', [incident]], ['PATCH', 'issues/82', {}]]);
  assert.equal(result.status, 1);
  assert.equal(result.stderr, '');
  assert.match(result.stdout, /financials: skipped/);
});
test('default watchdog still closes an incident after six successful scheduled partitions', () => {
  const result = execute([], [...history([run], { 1: jobs }), ['GET', 'issues?state=open&per_page=100&page=1', [incident]],
    ['POST', 'issues/82/comments', {}], ['PATCH', 'issues/82', {}, { state: 'closed', state_reason: 'completed' }]]);
  assert.equal(result.status, 0, result.stderr);
});
test('mistyped read-only argument fails before all API access', () => {
  const result = execute(['--readonly'], []);
  assert.equal(result.status, 1);
  assert.match(result.stderr, /Unsupported refresh-check argument/);
  assert.doesNotMatch(result.stderr, /fixture-secret/);
});
