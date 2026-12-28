import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { publishSeo } from './publish-seo.mjs';
import { initialState, reserveAttempt, iso } from './seo-publication-policy.mjs';
import { opens, windowDelay, revision, reviewedLedger, preflight } from './web-window.mjs';

const env = { GITHUB_REF:'refs/heads/main', GITHUB_REPOSITORY:'anish689/OnlyIPO.Scheduler',
  GITHUB_RUN_ID:'123', GITHUB_EVENT_NAME:'workflow_dispatch', GITHUB_RUN_ATTEMPT:'1',
  REQUESTED_REVISION:revision, SEO_APPROVED_COMMIT:revision, SEO_CANONICAL_PUBLICATION_ENABLED:'true' };

test('the GitHub timer can align once to 04:06 IST with no early, stale or annual run',()=>{
  assert.equal(iso(opens),'2026-12-28T22:36:00.000Z');
  assert.equal(windowDelay(opens-300_000),300_000);
  assert.equal(windowDelay(opens),0);
  assert.equal(windowDelay(opens+10_000),0);
  for (const t of [NaN,opens-600_001,opens+20*60_000,opens+365*86400000])
    assert.throws(()=>windowDelay(t),/window/);
  assert.throws(()=>preflight(env,initialState(),reviewedLedger,opens-1),/early/);
});

test('only the approved manual catalogue run on main can proceed',()=>{
  for (const delta of [{GITHUB_REF:'refs/heads/dev'},{GITHUB_REPOSITORY:'fork/scheduler'},
    {GITHUB_RUN_ATTEMPT:'2'},{GITHUB_EVENT_NAME:'schedule'},{REQUESTED_REVISION:'f'.repeat(40)},
    {SEO_APPROVED_COMMIT:'b'.repeat(40)},{SEO_PLUS_RELEASE_SHA:revision},{SEO_CANONICAL_PUBLICATION_ENABLED:'false'}])
    assert.throws(()=>preflight({...env,...delta},initialState(),reviewedLedger,opens),/approval/);
});

test('the approval covers one ledger snapshot and checks both budgets without consuming either',()=>{
  const state=initialState();
  for(const environment of ['staging','production']){
    for(let index=0;index<3;index++)state.attempts.push({environment,at:iso(opens-3600000*(index+1))});
    state.attempts.push({environment,at:'2026-12-27T22:34:54.162Z'});
  }
  const copy=structuredClone(state);
  preflight(env,state,reviewedLedger,opens);
  assert.deepEqual(state,copy);
  assert.throws(()=>preflight(env,state,'1'.repeat(40),opens),/Ledger changed/);
  for(const target of ['staging','production']){
    const held=reserveAttempt(state,target,revision,'11',opens);
    assert.throws(()=>preflight(env,held,reviewedLedger,opens),/active/);
    assert.throws(()=>preflight(env,{...state,attempts:held.attempts},reviewedLedger,opens),/daily limit/);
    for(const flag of [{retryAfter:iso(opens+1)},{needsReview:true}]){
      const gated=structuredClone(state);
      Object.assign(gated.environments[target],flag);
      assert.throws(()=>preflight(env,gated,reviewedLedger,opens),/cooldown|review/);
    }
  }
});

test('another dispatch invalidates approval before any provider request or state write',async()=>{
  const trace=[];
  await assert.rejects(publishSeo({commit:revision,runId:'123',githubToken:'fixture',cloudflareToken:'fixture',
    preflight:(state,sha,now)=>preflight(env,state,sha,now),now:()=>opens,
    fetchImpl:async(url,init)=>{
      trace.push([new URL(url).hostname,init.method]);
      return Response.json({sha:'other',content:Buffer.from(JSON.stringify(initialState())).toString('base64')});
    }}),/Ledger changed/);
  assert.deepEqual(trace,[['api.github.com','GET']]);
});

test('one-shot workflow separates waiting, normal protected publication and unprivileged checks',()=>{
  const text=readFileSync(new URL('../.github/workflows/web-window-20261229.yml',import.meta.url),'utf8');
  const [timer,rest]=text.split('\n  publish:');
  const [publish,checks]=rest.split('\n  public-browser-checks:');
  assert.match(timer,/workflow_dispatch:/);
  assert.match(timer,/environment: web-window-20261229/);
  assert.match(timer,/github.event.repository.private == false/);
  assert.doesNotMatch(text,/schedule:|pull_request|actions: write|upload-artifact|continue-on-error/);
  for(const part of [timer,checks])assert.doesNotMatch(part,/secrets\.|contents: write|environment: seo-publication/);
  for(const part of [timer,publish]) {
    assert.match(part,/github.run_attempt == '1'/);
    assert.match(part,/github.ref == 'refs\/heads\/main'/);
    assert.match(part,/vars.SEO_PUBLICATION_ENABLED == 'true'/);
    assert.match(part,/vars.SEO_PUBLICATION_SCHEDULE_ENABLED == 'true'/);
  }
  for (const key of ['needs: timer','group: seo-publication','cancel-in-progress: false','environment: seo-publication',
    'secrets.SEO_CLOUDFLARE_PAGES_TOKEN','node scripts/web-window.mjs publish']) assert.ok(publish.includes(key));
  assert.match(checks,/needs: publish/);
});
