import { assessRefresh, refreshPolicy, scheduleEvidence } from './refresh-health.mjs';
import { appendFileSync } from 'node:fs';

const repo = process.env.GITHUB_REPOSITORY;
const policy = refreshPolicy(process.env.REFRESH_ENVIRONMENT);
if (process.argv.slice(2).some(arg => arg !== '--read-only')) throw new Error('Unsupported refresh-check argument.');
const readOnly = process.argv.includes('--read-only');
if (!repo || !process.env.GH_TOKEN) throw new Error('GitHub repository and token are required.');
async function api(path, method = 'GET', body) {
  const response = await fetch(`https://api.github.com/repos/${repo}/${path}`, {
    method, headers: { Authorization: `Bearer ${process.env.GH_TOKEN}`, Accept: 'application/vnd.github+json',
      'X-GitHub-Api-Version': '2022-11-28', 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined, signal: AbortSignal.timeout(30000)
  });
  if (!response.ok) throw new Error(`GitHub request failed: HTTP ${response.status}`);
  return response.json();
}
const { workflow_runs: runs } = await api(`actions/workflows/${policy.workflow}/runs?branch=main&event=schedule&per_page=30`);
const jobs = {};
for (const run of runs.slice(0, 6)) jobs[run.id] = (await api(`actions/runs/${run.id}/jobs?per_page=100`)).jobs;
const now = new Date();
const assessment = assessRefresh(runs.slice(0, 6), jobs, now, policy);
const evidence = scheduleEvidence(runs.slice(0, 6), now, policy);
const failures = assessment.filter(x => !x.healthy);
const title = `[operations] ${policy.label} refresh needs attention`;
const marker = policy.marker;
const report = assessment.map(x => `- ${x.partition}: ${x.reason}`).join('\n');
console.log(`${policy.label} scheduled refresh:\n${evidence}\n${report}`);
if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY,
  `## ${policy.label} scheduled refresh\n\n${evidence}\n\n${report}\n\nThis checks execution, not upstream data completeness.\n`);
process.exitCode = failures.length ? 1 : 0;
// Diagnostic use needs only Actions read access and never reads/writes issues.
if (!readOnly) {
  const issues = [];
  for (let page = 1; page <= 10; page++) {
    const batch = await api(`issues?state=open&per_page=100&page=${page}`);
    issues.push(...batch);
    if (batch.length < 100) break;
    if (page === 10) throw new Error('Issue search limit reached; refusing to create a possible duplicate.');
  }
  const incident = issues.find(x => !x.pull_request && x.title === title && x.body?.includes(marker)
    && x.user?.login === 'github-actions[bot]');
  if (failures.length) {
    const body = `${marker}\nScheduled refresh requires investigation.\n\n${evidence}\n\n${report}\n\n${assessment[0].url ?? 'No scheduled runs found.'}\n\nExisting data must be retained. Inspect source failures; do not bypass authentication, rate limits or document access restrictions.\n\nSubscribe to this issue/repository for GitHub notifications. No email delivery guarantee is implied.`;
    if (!incident) await api('issues', 'POST', { title, body });
    else if (incident.body !== body) await api(`issues/${incident.number}`, 'PATCH', { body });
    process.exitCode = 1;
  } else if (incident) {
    await api(`issues/${incident.number}/comments`, 'POST', { body: 'Recovered: all six partitions have successful scheduled completion in the due window. Source completeness remains a separate check.' });
    await api(`issues/${incident.number}`, 'PATCH', { state: 'closed', state_reason: 'completed' });
  }
}
