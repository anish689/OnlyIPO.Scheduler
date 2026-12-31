export const ACCOUNT = '22a2d73d8821abf95f7f3ea87365820b';
export const REPOSITORY = 'anish689/OnlyIPO.Scheduler';
export const STATE_BRANCH = 'ops/seo-publication-state';
export const STATE_PATH = 'seo-publication-state.json';
export const projects = { staging:'youripo-staging', production:'youripo-production' };
const fail = message => { throw new Error(message); };
export const iso = time => new Date(time).toISOString();
export function initialState() {
  return {version:1, attempts:[], environments:Object.fromEntries(Object.keys(projects).map(key=>[key,{retryAfter:'1970-01-01T00:00:00.000Z',lastSuccess:null}]))};
}
export function validateState(state) {
  if(state?.version!==1 || !Array.isArray(state.attempts)) fail('Publication state is missing or invalid; manual repair required.');
  for(const environment of Object.keys(projects)) {
    if(!Number.isFinite(Date.parse(state.environments?.[environment]?.retryAfter))) fail('Publication cooldown state is invalid.');
  }
  if(state.attempts.some(a=>!projects[a.environment] || !Number.isFinite(Date.parse(a.at)))) fail('Publication attempt history is invalid.');
  return state;
}
// One reviewed exception. The initial ledger CAS consumes the staging approval.
// Only that accepted stage can authorize the subsequent production reservation.
function decemberRelease(state, environment, commit, runId, now, approval) {
  const {context:env, ledger} = approval ?? {};
  if (!env || commit !== '33d6b92ed687f4370d9e3d778fbebefbec942687' ||
      !(now >= Date.parse('2026-12-30T12:30:00Z') && now < Date.parse('2026-12-30T18:20:00Z')) ||
      env.GITHUB_REPOSITORY !== REPOSITORY || env.GITHUB_REF !== 'refs/heads/main' ||
      env.GITHUB_WORKFLOW_REF !== REPOSITORY+'/.github/workflows/seo-publication.yml@refs/heads/main' ||
      env.GITHUB_EVENT_NAME !== 'workflow_dispatch' || env.GITHUB_RUN_ATTEMPT !== '1' ||
      env.GITHUB_RUN_ID !== runId || env.SEO_APPROVED_COMMIT !== commit ||
      env.SEO_CANONICAL_PUBLICATION_ENABLED !== 'true' || env.SEO_PLUS_RELEASE_SHA ||
      Object.values(state.environments).some(e=>e.active || e.needsReview) ||
      state.attempts.some(a=>a.commit===commit && a.environment===environment)) return false;
  if (environment === 'staging') return env.SEO_PUBLICATION_TARGET === 'staging' &&
    env.REQUESTED_OWNER_CHECK === 'disabled' && ledger === '871a251a68ef305369ee961988d84610ce59b1a9';
  const stage=state.environments.staging, attempt=state.attempts.at(-1);
  return environment === 'production' && env.SEO_PUBLICATION_TARGET === 'both' &&
    ['OwnerPurchase','disabled'].includes(env.REQUESTED_OWNER_CHECK) &&
    attempt?.environment === 'staging' && attempt.exception === 'dec30' &&
    attempt.commit === commit && attempt.runId !== runId &&
    stage.lastOutcome === 'accepted' && stage.lastSuccess?.commit === commit &&
    stage.lastSuccess.runId === attempt.runId && stage.lastSuccess.stagingOffer === true;
}
export function reserveAttempt(state, environment, commit, runId, now=Date.now(), approval) {
  validateState(state);
  if(!projects[environment] || !/^[a-f0-9]{40}$/.test(commit) || !/^\d+$/.test(runId)) fail('Invalid publication identity.');
  const current=state.environments[environment];
  if(current.needsReview) fail('An uncertain deployment requires manual review; no build started.');
  if(Date.parse(current.retryAfter)>now) fail('Publication is in persisted cooldown; no build started.');
  const used=state.attempts.filter(a=>a.environment===environment && Date.parse(a.at)>now-86_400_000).length;
  const extra=used===4 && decemberRelease(state,environment,commit,runId,now,approval);
  if(used>=4 && !extra) fail('Four-attempt rolling daily limit reached; no build started.');
  const next=structuredClone(state);
  next.attempts=next.attempts.filter(a=>Date.parse(a.at)>now-32*86_400_000);
  next.attempts.push({environment,commit,runId,at:iso(now),...(extra?{exception:'dec30'}:{})});
  // A crash/cancellation leaves this reservation in place, never an unlocked retry.
  next.environments[environment]={...current,retryAfter:iso(now+86_400_000),active:{commit,runId,startedAt:iso(now)}};
  return next;
}
export function captureResult(logs, environment, runId) {
  const rows=logs?.data?.map(row=>row.line.match(/YOURIPO_SEO_CAPTURE_RESULT=(\{.*\})/)?.[1]).filter(Boolean)??[];
  for(const text of rows.reverse()) {
    let row;try{row=JSON.parse(text);}catch{continue;}
    if(row.version===1 && row.environment===environment && row.runId===runId && ['failed','prepared'].includes(row.outcome) && Number.isFinite(Date.parse(row.retryAfter))) return row;
  }
  return null; // Preserve the full reservation if build logs are missing/truncated.
}
export function canReuse(manifest, environment, commit, now=Date.now(), indexable=false, release) {
  return manifest?.environment===environment && manifest.release===release && manifest.commit===commit && manifest.indexable===indexable &&
    Date.parse(manifest.capturedAt)<=now+60_000 && Date.parse(manifest.capturedAt)>now-6*3_600_000 && Date.parse(manifest.validUntil)>now+60*60_000 &&
    Date.parse(manifest.sourceUpdatedAt)>now-36*3_600_000 && Date.parse(manifest.sourceUpdatedAt)<=now+60_000;
}
export function unchangedProjectSettings(project) {
  const copy=structuredClone({source:project.source,build:project.build_config,config:project.deployment_configs});
  for(const key of ['SEO_PUBLICATION_APPROVED_SHA','SEO_PUBLICATION_RUN_ID','SEO_PUBLICATION_LEASE_UNTIL','SEO_CAPTURE_RETRY_AFTER'])
    delete copy.config?.production?.env_vars?.[key];
  const stable=value=>Array.isArray(value)?value.map(stable):value && typeof value==='object'
    ?Object.fromEntries(Object.keys(value).sort().map(key=>[key,stable(value[key])])):value;
  return JSON.stringify(stable(copy));
}
export function validateManifest(manifest, environment, commit, runId, now=Date.now(), indexable=false, release) {
  if(manifest?.version!==1 || manifest.release!==release || manifest.environment!==environment || manifest.commit!==commit || manifest.runId!==runId || manifest.indexable!==indexable)
    fail('Hosted publication identity does not match the approved build.');
  if(!(Date.parse(manifest.capturedAt)<=now+60_000 && Date.parse(manifest.capturedAt)>now-60*60_000 && Date.parse(manifest.validUntil)>now+10*60_000))
    fail('Hosted publication is stale or has insufficient lifetime.');
  if(!(Date.parse(manifest.sourceUpdatedAt)>now-36*3_600_000 && Date.parse(manifest.sourceUpdatedAt)<=now+60_000)) fail('Hosted source freshness failed.');
  if(Object.values(manifest.counts??{}).length!==4 || Object.values(manifest.counts).some(n=>!Number.isInteger(n)||n<0)) fail('Hosted record counts are invalid.');
  return manifest;
}
export function validateProject(project, environment, indexable=false, plusSha, ownerCheck='', at=Date.now()) {
  if(project?.name!==projects[environment] || project.subdomain!==`${projects[environment]}.pages.dev` || project.production_branch!=='main' ||
    project.source?.config?.owner!=='anish689' || project.source?.config?.repo_name!=='only-ipo-web' ||
    project.build_config?.build_command!=='npm run build:seo:publication' || project.build_config?.destination_dir!=='dist' ||
    project.source?.config?.production_deployments_enabled!==false || project.source?.config?.preview_deployment_setting!=='none') fail('Unexpected Pages project/repository/build controls.');
  const value=key=>project.deployment_configs?.production?.env_vars?.[key]?.value;
  // Both the protected publisher and the existing Pages project must opt in to
  // this exact commit. Publication may only renew the four capture lease values.
  if (value('PRODUCTION_PLUS_OFFER_PAISE') && (environment!=='production' || !indexable || plusSha ||
      value('PRODUCTION_PLUS_OFFER_PAISE')!=='14900' ||
      ['VITE_MEMBERSHIP_ENABLED','PRODUCTION_MEMBERSHIP_LIVE_ENABLED','VITE_MEMBERSHIP_LIVE']
        .some(key=>value(key)!==undefined && value(key)!=='false')))
    fail('Public plan information requires closed enrollment and the approved price.');
  if ((value('PRODUCTION_OWNER_CHECK') ?? '') !== ownerCheck) fail('Owner check approval mismatch.');
  const scope = ownerCheck.split(':')[0];
  if (ownerCheck) {
    const remaining = Number(ownerCheck.split(':')[2])*1000 - at;
    if (!/^(OwnerLogin|OwnerRecovery|OwnerPurchase):[a-f0-9]{40}:\d{10}$/.test(ownerCheck) ||
        environment !== 'production' || !indexable || plusSha || value('PRODUCTION_PLUS_OFFER_PAISE') !== '14900' ||
        !(remaining > 0 && remaining <= 3600000))
      fail('Invalid or expired owner check.');
  }
  if (plusSha) {
    const required = {
      SEO_PLUS_RELEASE_SHA: plusSha, DEPLOYMENT_TARGET: 'production',
      PRODUCTION_SITE_ORIGIN: 'https://youripo.in', PRODUCTION_CANONICAL_SEO_ENABLED: 'false',
      PRODUCTION_PUBLIC_RELEASE: 'true', PRODUCTION_ACCOUNTS_ENABLED: 'true',
      PRODUCTION_ACCOUNT_PILOT_ENABLED: 'false', VITE_PRODUCTION_DIRECT_PUBLIC_READS: 'true',
      VITE_SEO_INDEXABLE: 'true', VITE_PASSWORD_RECOVERY_ENABLED: 'true',
      VITE_NOTIFICATION_PREFERENCES_ENABLED: 'false', VITE_NEWS_ENABLED: 'false',
      PRODUCTION_MEMBERSHIP_LIVE_ENABLED: 'true', VITE_MEMBERSHIP_ENABLED: 'true',
      VITE_MEMBERSHIP_EARLY_BIRD_PAISE: '14900'
    };
    if (environment !== 'production' || !indexable || !/^[a-f0-9]{40}$/.test(plusSha) ||
        Object.entries(required).some(([key,expected]) => value(key) !== expected) ||
        ['PRODUCTION_REMINDER_PILOT_ENABLED','PRODUCTION_ANNOUNCEMENT_PILOT_ENABLED',
          'VITE_NEW_IPO_ANNOUNCEMENTS_ENABLED','VITE_BROKER_LINKS_ENABLED',
          'VITE_SELF_REPORTED_APPLICATIONS_ENABLED','VITE_STAGING_DIRECT_PUBLIC_READS']
          .some(key => value(key) !== undefined && value(key) !== 'false') ||
        ['VITE_API_BASE_URL','STAGING_API_ORIGIN','PRODUCTION_API_ORIGIN'].some(key => value(key)))
      fail('Plus publication requires the approved production revision and matching release settings.');
    return project;
  }
  if (value('SEO_PLUS_RELEASE_SHA')) fail('Unexpected Plus approval on a gated publication.');
  if(value('DEPLOYMENT_TARGET')!==environment || value('VITE_NEWS_ENABLED')!=='false' || value('VITE_SEO_INDEXABLE')==='true') fail('Unexpected preview flags.');
  if ((value('PRODUCTION_CANONICAL_SEO_ENABLED') === 'true') !== indexable
      || (indexable && (environment !== 'production' || value('PRODUCTION_SITE_ORIGIN') !== 'https://youripo.in'))) {
    fail('Canonical SEO publication requires matching approval and the exact production apex.');
  }
  if(environment==='production') {
    if(value('VITE_PASSWORD_RECOVERY_ENABLED')!==String(scope==='OwnerRecovery'||scope==='OwnerPurchase'))
      fail('Production recovery requires separate approval.');
    for(const name of ['PRODUCTION_PUBLIC_RELEASE','PRODUCTION_ACCOUNTS_ENABLED','PRODUCTION_ACCOUNT_PILOT_ENABLED','VITE_NOTIFICATION_PREFERENCES_ENABLED'])
      if(value(name)!=='false')fail('Production release/account protections must remain closed.');
    for(const name of ['VITE_NEW_IPO_ANNOUNCEMENTS_ENABLED','VITE_BROKER_LINKS_ENABLED','VITE_SELF_REPORTED_APPLICATIONS_ENABLED','PRODUCTION_REMINDER_PILOT_ENABLED','PRODUCTION_ANNOUNCEMENT_PILOT_ENABLED'])
      if(value(name) && value(name)!=='false')fail('Optional production feature activation is not authorized by publication.');
  }
  return project;
}
