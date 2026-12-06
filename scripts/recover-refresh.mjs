import { dueCycle, refreshPolicy } from './refresh-health.mjs';
import { pathToFileURL } from 'node:url';
import { appendFileSync } from 'node:fs';

const repository = 'anish689/OnlyIPO.Scheduler';
const maxRunMinutes = 130; // Sum of the existing six serial job timeouts.
const bot = 'github-actions[bot]';

function completePage(value) {
  if (!Array.isArray(value) || value.length >= 100) throw new Error('Incomplete metadata; recovery refused.');
  return value;
}

// Injected API/clock make the entire decision + claim + dispatch path testable
// without GitHub, credentials, market providers or a database.
export async function recoverRefresh({ env, api, now = () => new Date() }) {
  if (env.REFRESH_RECOVERY_ENABLED !== 'true' || env.REFRESH_SCHEDULER_ENABLED !== 'true') return 'disabled';
  if (env.GITHUB_REPOSITORY !== repository || env.GITHUB_REF !== 'refs/heads/main'
    || !['schedule', 'workflow_dispatch', 'workflow_run'].includes(env.GITHUB_EVENT_NAME)
    || !/^\d+$/.test(env.GITHUB_RUN_ID ?? '')) throw new Error('Recovery execution context refused.');
  const policy = refreshPolicy(env.REFRESH_ENVIRONMENT);
  const at = now();
  const due = dueCycle(at, policy);
  const cycle = due.toISOString();
  // Do not queue a full recovery across the next normal refresh window.
  const day = Date.UTC(at.getUTCFullYear(), at.getUTCMonth(), at.getUTCDate());
  const next = Math.min(...[day, day + 86400000].flatMap(d => policy.hours.map(h => d + h * 3600000 + policy.minute * 60000))
    .filter(t => t > at.getTime()));
  if (at.getTime() + maxRunMinutes * 60000 >= next) return 'next-cycle-too-close';
  const workflow = await api(`actions/workflows/${policy.workflow}`);
  if (workflow.state !== 'active' || workflow.path !== `.github/workflows/${policy.workflow}`) return 'workflow-not-active';

  const historyPath = `actions/workflows/${policy.workflow}/runs?branch=main&created=${encodeURIComponent('>=' + new Date(at.getTime() - 86400000).toISOString())}&per_page=100`;
  const inspectHistory = async () => {
    const response = await api(historyPath);
    const runs = completePage(response.workflow_runs);
    if (!Number.isInteger(response.total_count) || response.total_count !== runs.length) throw new Error('Incomplete run history; recovery refused.');
    if (runs.some(run => run.head_branch !== 'main' || !Number.isFinite(Date.parse(run.created_at))
      || Date.parse(run.created_at) > now().getTime())) throw new Error('Invalid run metadata; recovery refused.');
    // Any recent run, including manual, failed, cancelled or partial, prevents
    // automatic repetition. Recovery only compensates for an absent trigger.
    if (runs.some(run => Date.parse(run.created_at) >= due.getTime())) return 'run-already-present';
    if (runs.some(run => run.status !== 'completed')) return 'refresh-active';
    // Also detect unusually old active runs outside the bounded time window.
    for (const status of ['requested', 'waiting', 'pending', 'queued', 'in_progress']) {
      const active = await api(`actions/workflows/${policy.workflow}/runs?branch=main&status=${status}&per_page=1`);
      if (!Number.isInteger(active.total_count) || !Array.isArray(active.workflow_runs)) throw new Error('Invalid active-run metadata.');
      if (active.total_count > 0 || active.workflow_runs.length > 0) return 'refresh-active';
    }
    return null;
  };
  const initial = await inspectHistory();
  if (initial) return initial;
  const issues = completePage(await api(`issues?state=all&since=${encodeURIComponent(cycle)}&per_page=100`));
  const incidents = issues.filter(issue => !issue.pull_request && issue.user?.login === bot
    && issue.title === `[operations] ${policy.label} refresh needs attention` && issue.body?.includes(policy.marker));
  if (incidents.length > 10) throw new Error('Ambiguous incident history; recovery refused.');
  const open = incidents.filter(issue => issue.state === 'open');
  if (open.length !== 1 || !Number.isSafeInteger(open[0].number)) return 'no-unique-open-incident';
  const claimMarker = `<!-- youripo-refresh-recovery:${policy.environment}:${cycle} -->`;
  for (const issue of incidents) {
    if (!Number.isSafeInteger(issue.number)) throw new Error('Invalid incident metadata.');
    const comments = completePage(await api(`issues/${issue.number}/comments?per_page=100`));
    if (comments.some(comment => comment.user?.login === bot && comment.body?.includes(claimMarker))) return 'cycle-already-claimed';
  }
  // Re-read just before claiming to catch a schedule arriving during inspection.
  const beforeClaim = await inspectHistory();
  if (beforeClaim) return beforeClaim;
  if (dueCycle(now(), policy).toISOString() !== cycle) return 'cycle-changed';
  const incident = open[0];
  // Durable claim comes FIRST. An ambiguous claim/dispatch failure is never
  // retried automatically, even if it may have succeeded server-side.
  const claim = await api(`issues/${incident.number}/comments`, 'POST', {
    body: `${claimMarker}\nOne bounded ${policy.label.toLowerCase()} recovery claimed by watchdog run ${env.GITHUB_RUN_ID}. This is not scheduled-trigger recovery or incident closure. No second automatic attempt is allowed for this cycle, even if dispatch fails or is ambiguous.`
  });
  if (!Number.isSafeInteger(claim.id)) throw new Error('Claim receipt missing; dispatch refused.');
  const finalCheck = await inspectHistory();
  if (finalCheck) return `claimed-without-dispatch:${finalCheck}`;
  if (dueCycle(now(), policy).toISOString() !== cycle) return 'claimed-without-dispatch:cycle-changed';
  await api(`actions/workflows/${policy.workflow}/dispatches`, 'POST', { ref: 'main', inputs: { task: 'all', recovery_cycle: cycle } });
  return `dispatch-accepted:${policy.environment}:${cycle}`;
}

export async function guardRecovery({ env, api, now = () => new Date() }) {
  if (env.REFRESH_RECOVERY_ENABLED !== 'true' || env.REFRESH_SCHEDULER_ENABLED !== 'true') return 'disabled';
  const policy = refreshPolicy(env.REFRESH_ENVIRONMENT);
  const cycle = env.RECOVERY_CYCLE;
  if (env.GITHUB_REPOSITORY !== repository || env.GITHUB_REF !== 'refs/heads/main'
    || env.GITHUB_EVENT_NAME !== 'workflow_dispatch' || env.RECOVERY_TASK !== 'all'
    || !/^\d+$/.test(env.GITHUB_RUN_ID ?? '')
    || cycle !== dueCycle(now(), policy).toISOString()) throw new Error('Recovery run guard refused context or stale cycle.');
  const response = await api(`actions/workflows/${policy.workflow}/runs?branch=main&created=${encodeURIComponent('>=' + cycle)}&per_page=100`);
  const runs = completePage(response.workflow_runs);
  if (response.total_count !== runs.length) throw new Error('Incomplete recovery guard history.');
  if (!runs.some(run => String(run.id) === env.GITHUB_RUN_ID)
    || runs.some(run => !Number.isSafeInteger(run.id) || run.head_branch !== 'main'
      || !Number.isFinite(Date.parse(run.created_at)) || Date.parse(run.created_at) < Date.parse(cycle)
      || Date.parse(run.created_at) > now().getTime())) throw new Error('Invalid or incomplete guard metadata.');
  // GitHub's workflow concurrency serializes execution. If the missing normal
  // schedule arrived between the final dispatch check and this run acquiring
  // concurrency, do not make another round of provider/database requests.
  return runs.some(run => String(run.id) !== env.GITHUB_RUN_ID) ? 'superseded' : 'proceed';
}

export async function githubApi(path, method = 'GET', body) {
  const response = await fetch(`https://api.github.com/repos/${repository}/${path}`, {
    method, redirect: 'error', signal: AbortSignal.timeout(30000),
    headers: { Authorization: `Bearer ${process.env.GH_TOKEN}`, Accept: 'application/vnd.github+json',
      'X-GitHub-Api-Version': '2022-11-28', 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined
  });
  if (!response.ok) throw new Error(`GitHub recovery request failed: HTTP ${response.status}`);
  return response.status === 204 ? null : response.json();
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const guard = process.argv.length === 3 && process.argv[2] === '--guard';
    if (process.argv.length !== 2 && !guard) throw new Error('Unsupported recovery argument.');
    const result = await (guard ? guardRecovery : recoverRefresh)({ env: process.env, api: githubApi });
    if (guard && process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `proceed=${result === 'proceed'}\n`);
    console.log(`Bounded refresh recovery: ${result}`);
    if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY,
      `\n## Bounded refresh recovery\n\n${result}\n\nA dispatch is not completion. The scheduled-refresh incident remains open until genuine scheduled recovery.\n`);
  } catch {
    // Do not log API response bodies, headers, exception chains or tokens.
    console.error('Bounded refresh recovery stopped; inspect Actions metadata and the durable incident claim. No automatic retry.');
    process.exitCode = 1;
  }
}
