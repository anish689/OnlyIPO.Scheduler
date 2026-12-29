import { setTimeout as sleep } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';
import { publishSeo } from './publish-seo.mjs';
import { reserveAttempt, REPOSITORY } from './seo-publication-policy.mjs';

export const revision = '2e2bea0db81355b14460a1ae49d473b1850e198c';
export const opens = Date.parse('2026-12-30T00:01:00+05:30');
const minute = 60_000;
// A delayed regular build or another dispatch invalidates this single-use approval.
export const reviewedLedger = 'dbdf5383bc49d7f17667d850a981f94d35c6ca47';

export function windowDelay(now) {
  if (!Number.isFinite(now) || now < opens-10*minute || now >= opens+20*minute)
    throw new Error('Outside the bounded deployment window.');
  return Math.max(opens-now, 0);
}

export function preflight(env, state, sha, now) {
  if (windowDelay(now) !== 0) throw new Error('Publication cannot start early.');
  if (env.GITHUB_REPOSITORY !== REPOSITORY || env.GITHUB_REF !== 'refs/heads/main' ||
      env.GITHUB_EVENT_NAME !== 'workflow_dispatch' || env.GITHUB_RUN_ATTEMPT !== '1' ||
      env.REQUESTED_REVISION !== revision || env.SEO_APPROVED_COMMIT !== revision ||
      env.SEO_CANONICAL_PUBLICATION_ENABLED !== 'true' || env.SEO_PLUS_RELEASE_SHA)
    throw new Error('Release identity, attempt or catalogue approval changed.');
  if (sha !== reviewedLedger) throw new Error('Ledger changed since approval. Check for another publication.');
  for (const target of ['staging','production']) {
    if (state.environments[target].active) throw new Error('A deployment is already active.');
    // reserveAttempt is pure. The normal controller still reserves each real build.
    reserveAttempt(state,target,revision,env.GITHUB_RUN_ID,now);
  }
}

async function run(mode, env) {
  if (mode === 'wait') {
    const delay = windowDelay(Date.now());
    console.log('Release opens at '+new Date(opens).toISOString());
    if (delay) await sleep(delay);
    return;
  }
  if (mode !== 'publish') throw new Error('Unknown operation.');
  const results = await publishSeo({
    environment:'both', commit:revision, canonicalSeo:true, requireStagingOffer:true,
    runId:env.GITHUB_RUN_ID, githubToken:env.GITHUB_TOKEN, cloudflareToken:env.CLOUDFLARE_API_TOKEN,
    preflight:(state,sha,now)=>preflight(env,state,sha,now)
  });
  console.log(JSON.stringify({publication:'accepted',results}));
}

if (process.argv[1] && import.meta.url===pathToFileURL(process.argv[1]).href) {
  run(process.argv[2],process.env).catch(error=>{console.error(error.message);process.exitCode=1;});
}
