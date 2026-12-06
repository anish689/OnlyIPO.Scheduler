import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { recoverRefresh, guardRecovery, githubApi } from './recover-refresh.mjs';

const at = new Date('2026-12-05T08:00:00Z');
const cycle = '2026-12-05T04:17:00.000Z';
const env = { GITHUB_REPOSITORY: 'anish689/OnlyIPO.Scheduler', GITHUB_REF: 'refs/heads/main',
  GITHUB_EVENT_NAME: 'schedule', GITHUB_RUN_ID: '123', REFRESH_ENVIRONMENT: 'staging',
  REFRESH_RECOVERY_ENABLED: 'true', REFRESH_SCHEDULER_ENABLED: 'true' };
const incident = { number: 101, state: 'open', user: { login: 'github-actions[bot]' },
  title: '[operations] Staging refresh needs attention', body: '<!-- youripo-staging-refresh-watchdog -->' };
const claimMarker = `<!-- youripo-refresh-recovery:staging:${cycle} -->`;
const run = { id: 9, head_branch: 'main', created_at: '2026-12-05T04:18:00Z', status: 'completed', event: 'schedule' };
const history = runs => ({ total_count: runs.length, workflow_runs: runs });

function fixture(overrides = {}) {
  const calls = [];
  let reads = 0;
  const api = async (path, method = 'GET', body) => {
    calls.push({ path, method, body });
    if (method === 'POST') {
      if (path === 'issues/101/comments') {
        assert.ok(body.body.startsWith(claimMarker));
        if (overrides.claimError) throw new Error('ambiguous claim');
        return overrides.claimReceipt ?? { id: 7 };
      }
      assert.equal(path, 'actions/workflows/staging-refresh.yml/dispatches');
      assert.deepEqual(body, { ref: 'main', inputs: { task: 'all', recovery_cycle: cycle } });
      if (overrides.dispatchError) throw new Error('ambiguous dispatch');
      return null;
    }
    if (path === 'actions/workflows/staging-refresh.yml') return overrides.workflow ?? { state: 'active', path: '.github/workflows/staging-refresh.yml' };
    if (path.includes('/runs?branch=main&created=')) {
      reads++;
      return overrides.histories?.[reads - 1] ?? overrides.history ?? history([]);
    }
    if (path.includes('/runs?branch=main&status=')) return path.includes(`status=${overrides.activeStatus}&`) ? history([run]) : history([]);
    if (path.startsWith('issues?state=all&since=')) return overrides.issues ?? [incident];
    if (/^issues\/\d+\/comments\?per_page=100$/.test(path)) return overrides.comments ?? [];
    throw new Error(`Unexpected path ${path}`);
  };
  return { calls, execute: (extra = {}) => recoverRefresh({ env, api, now: () => at, ...extra }) };
}

test('both switches must be explicitly enabled; zero API calls otherwise', async () => {
  for (const key of ['REFRESH_RECOVERY_ENABLED', 'REFRESH_SCHEDULER_ENABLED']) for (const value of [undefined, 'false', 'TRUE']) {
    const f = fixture(); assert.equal(await f.execute({ env: { ...env, [key]: value } }), 'disabled'); assert.equal(f.calls.length, 0);
  }
});
test('wrong repository, branch, event, run ID or environment fails before network', async () => {
  for (const patch of [{ GITHUB_REPOSITORY: 'fork/OnlyIPO.Scheduler' }, { GITHUB_REF: 'refs/heads/feature' },
    { GITHUB_EVENT_NAME: 'pull_request' }, { GITHUB_RUN_ID: 'unsafe\ntext' }, { REFRESH_ENVIRONMENT: 'prod' }]) {
    const f = fixture(); await assert.rejects(f.execute({ env: { ...env, ...patch } })); assert.equal(f.calls.length, 0);
  }
});
test('do not start full recovery close to the next regular cycle', async () => {
  const f = fixture(); assert.equal(await f.execute({ now: () => new Date('2026-12-05T12:00:00Z') }), 'next-cycle-too-close'); assert.equal(f.calls.length, 0);
});
test('disabled or different target workflow cannot be dispatched', async () => {
  for (const workflow of [{ state: 'disabled_manually' }, { state: 'active', path: 'unrelated.yml' }]) {
    const f = fixture({ workflow }); assert.equal(await f.execute(), 'workflow-not-active'); assert.equal(f.calls.length, 1);
  }
});
test('one durable claim precedes one fixed main-only full dispatch', async () => {
  const f = fixture(); assert.equal(await f.execute(), `dispatch-accepted:staging:${cycle}`);
  assert.deepEqual(f.calls.filter(c => c.method === 'POST').map(c => c.path), ['issues/101/comments', 'actions/workflows/staging-refresh.yml/dispatches']);
});
test('scheduled, manual, partial, failed or cancelled runs already in the cycle prevent repetition', async () => {
  for (const event of ['schedule', 'workflow_dispatch']) for (const status of ['completed', 'in_progress', 'queued']) {
    const f = fixture({ history: history([{ ...run, event, status, conclusion: 'failure' }]) });
    assert.equal(await f.execute(), 'run-already-present'); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
});
test('active workflow from before the due window prevents recovery', async () => {
  for (const activeStatus of ['requested', 'waiting', 'pending', 'queued', 'in_progress']) {
    const f = fixture({ activeStatus }); assert.equal(await f.execute(), 'refresh-active'); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
  const f = fixture({ history: history([{ ...run, created_at: '2026-12-05T03:00:00Z', status: 'in_progress' }]) });
  assert.equal(await f.execute(), 'refresh-active');
});
test('malformed or truncated run history refuses recovery', async () => {
  for (const h of [{}, { total_count: 101, workflow_runs: [] }, history(Array(100).fill(run)),
    history([{ ...run, created_at: 'invalid' }]), history([{ ...run, created_at: '2026-12-06T00:00:00Z' }]), history([{ ...run, head_branch: 'other' }])]) {
    const f = fixture({ history: h }); await assert.rejects(f.execute()); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
});
test('only one open bot-authored matching incident allows a claim', async () => {
  for (const issues of [[], [{ ...incident, state: 'closed' }], [incident, { ...incident, number: 102 }],
    [{ ...incident, user: { login: 'someone' } }], [{ ...incident, body: 'different' }], [{ ...incident, pull_request: {} }]]) {
    const f = fixture({ issues }); assert.equal(await f.execute(), 'no-unique-open-incident'); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
});
test('claim found on open or closed incident is never repeated, including ambiguous dispatch', async () => {
  for (const issues of [[incident], [{ ...incident, state: 'closed', number: 99 }, incident]]) {
    const f = fixture({ issues, comments: [{ user: { login: 'github-actions[bot]' }, body: claimMarker }] });
    assert.equal(await f.execute(), 'cycle-already-claimed'); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
});
test('full comment or issue page is ambiguous and fails closed', async () => {
  for (const patch of [{ comments: Array(100).fill({}) }, { issues: Array(100).fill(incident) }]) {
    const f = fixture(patch); await assert.rejects(f.execute()); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
  }
});
test('normal schedule arriving before the claim prevents all writes', async () => {
  const f = fixture({ histories: [history([]), history([run])] }); assert.equal(await f.execute(), 'run-already-present'); assert.equal(f.calls.filter(c => c.method === 'POST').length, 0);
});
test('normal schedule arriving after claim prevents dispatch and leaves claim consumed', async () => {
  const f = fixture({ histories: [history([]), history([]), history([run])] });
  assert.equal(await f.execute(), 'claimed-without-dispatch:run-already-present');
  assert.equal(f.calls.filter(c => c.method === 'POST').length, 1);
});
test('ambiguous claim or dispatch is not retried', async () => {
  for (const patch of [{ claimError: true }, { claimReceipt: {} }, { dispatchError: true }]) {
    const f = fixture(patch); await assert.rejects(f.execute());
    assert.equal(f.calls.filter(c => c.path.endsWith('/comments') && c.method === 'POST').length, 1);
    assert.equal(f.calls.filter(c => c.path.endsWith('/dispatches')).length, patch.dispatchError ? 1 : 0);
  }
});
test('API failures stop before mutations', async () => {
  let calls = 0; await assert.rejects(recoverRefresh({ env, now: () => at, api: async () => { calls++; throw new Error('denied'); } })); assert.equal(calls, 1);
});
test('execution guard skips when a late normal or manual run supersedes recovery', async () => {
  const options = { env: { ...env, GITHUB_EVENT_NAME: 'workflow_dispatch', RECOVERY_CYCLE: cycle, RECOVERY_TASK: 'all' }, now: () => at };
  assert.equal(await guardRecovery({ ...options, api: async () => history([{ ...run, id: 123 }]) }), 'proceed');
  assert.equal(await guardRecovery({ ...options, api: async () => history([{ ...run, id: 123 }, run]) }), 'superseded');
  await assert.rejects(guardRecovery({ ...options, api: async () => history([]) }));
  assert.equal(await guardRecovery({ ...options, env: { ...options.env, REFRESH_RECOVERY_ENABLED: 'false' }, api: () => { throw Error('must not call'); } }), 'disabled');
  for (const patch of [{ RECOVERY_CYCLE: 'old' }, { RECOVERY_TASK: 'financials' }, { GITHUB_REF: 'feature' }]) {
    await assert.rejects(guardRecovery({ ...options, env: { ...options.env, ...patch }, api: () => { throw Error('must not call'); } }));
  }
});
test('production selects its own cycle, incident and workflow without staging dispatch', async () => {
  const calls = [];
  const productionCycle = '2026-12-05T07:07:00.000Z';
  const result = await recoverRefresh({ env: { ...env, REFRESH_ENVIRONMENT: 'production' }, now: () => new Date('2026-12-05T11:00:00Z'),
    api: async (path, method = 'GET', body) => {
      calls.push({ path, method, body }); assert.doesNotMatch(path, /staging/);
      if (method === 'POST' && path === 'issues/102/comments') {
        assert.ok(body.body.startsWith(`<!-- youripo-refresh-recovery:production:${productionCycle} -->`)); return { id: 8 };
      }
      if (method === 'POST') { assert.equal(path, 'actions/workflows/production-refresh.yml/dispatches');
        assert.deepEqual(body, { ref: 'main', inputs: { task: 'all', recovery_cycle: productionCycle } }); return null; }
      if (path === 'actions/workflows/production-refresh.yml') return { state: 'active', path: '.github/workflows/production-refresh.yml' };
      if (path.includes('/runs?')) return history([]);
      if (path.startsWith('issues?state=all')) return [{ ...incident, number: 102, title: '[operations] Production refresh needs attention', body: '<!-- youripo-production-refresh-watchdog -->' }];
      assert.equal(path, 'issues/102/comments?per_page=100'); return [];
    } });
  assert.equal(result, `dispatch-accepted:production:${productionCycle}`);
  assert.equal(calls.filter(c => c.method === 'POST').length, 2);
});
test('HTTP adapter handles empty 204 and never retries or follows redirects', async t => {
  const previous = globalThis.fetch; t.after(() => { globalThis.fetch = previous; }); let calls = 0;
  globalThis.fetch = async (url, options) => { calls++; assert.equal(options.redirect, 'error'); assert.ok(options.signal); return { ok: true, status: 204, json() { throw Error('204 has no JSON'); } }; };
  assert.equal(await githubApi('actions/workflows/staging-refresh.yml/dispatches', 'POST', {}), null); assert.equal(calls, 1);
  globalThis.fetch = async () => { calls++; return { ok: false, status: 429, json() { throw Error('private text'); } }; };
  await assert.rejects(githubApi('x'), /HTTP 429/); assert.equal(calls, 2);
});
test('workflow wiring keeps observer read-only and recovery opt-in, serialized and secret-free', () => {
  for (const environment of ['staging', 'production']) {
    const source = readFileSync(new URL(`../.github/workflows/${environment}-refresh-watchdog.yml`, import.meta.url), 'utf8');
    const [observer, recovery] = source.split('  recover-missing-cycle:');
    assert.match(observer, /actions: read/); assert.doesNotMatch(observer, /actions: write/);
    assert.ok(recovery.includes(`vars.${environment.toUpperCase()}_REFRESH_RECOVERY_ENABLED == 'true'`));
    assert.ok(recovery.includes("needs.check.result == 'failure'")); assert.match(recovery, /actions: write/);
    assert.match(observer, /cancel-in-progress: false/); assert.doesNotMatch(source, /secrets\.|onrender\.com|curl|write-all/);
    const refresh = readFileSync(new URL(`../.github/workflows/${environment}-refresh.yml`, import.meta.url), 'utf8');
    assert.ok(refresh.includes('needs: recovery-guard')); assert.ok(refresh.includes("needs.recovery-guard.outputs.proceed == 'true'"));
    assert.ok(refresh.includes('!cancelled()')); assert.ok(refresh.includes('RECOVERY_CYCLE: ${{ inputs.recovery_cycle }}'));
  }
});
test('real refresh job condition preserves normal work and stops failed, disabled or superseded recovery', () => {
  for (const environment of ['staging', 'production']) {
    const source = readFileSync(new URL(`../.github/workflows/${environment}-refresh.yml`, import.meta.url), 'utf8');
    const expression = source.split('  refresh:\n')[1].match(/^    if: (.+)$/m)[1]
      .replaceAll('needs.recovery-guard', 'needs.guard');
    const decide = new Function('github', 'vars', 'needs', 'always', 'cancelled', `return ${expression}`);
    const evaluate = ({ event = 'schedule', enabled = 'true', result = 'skipped', proceed, cancelled = false, ref = 'refs/heads/main' } = {}) =>
      decide({ event_name: event, ref }, { [`${environment.toUpperCase()}_SCHEDULER_ENABLED`]: enabled }, { guard: { result, outputs: { proceed } } }, () => true, () => cancelled);
    assert.equal(evaluate(), true); assert.equal(evaluate({ enabled: 'false' }), false);
    assert.equal(evaluate({ event: 'workflow_dispatch', enabled: 'false' }), true);
    assert.equal(evaluate({ event: 'workflow_dispatch', result: 'success', proceed: 'true' }), true);
    for (const patch of [{ result: 'failure' }, { result: 'success', proceed: 'false' }, { cancelled: true }, { ref: 'refs/heads/feature' }]) assert.equal(evaluate(patch), false);
  }
});
