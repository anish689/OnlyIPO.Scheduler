import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { initialState, reserveAttempt, validateState, captureResult, validateManifest, validateProject, canReuse, iso, projects } from './seo-publication-policy.mjs';
import { publishSeo, requestedOwnerCheck } from './publish-seo.mjs';
const now=Date.parse('2026-12-12T10:00:00Z'),commit='a'.repeat(40),runId='12345';
const manifest=environment=>({version:1,environment,commit,runId,indexable:false,capturedAt:iso(now),validUntil:iso(now+8*3_600_000),sourceUpdatedAt:iso(now-3_600_000),counts:{openPages:5,upcomingPages:28,listedPages:16,allotmentPages:23}});
function project(environment) {
  const vars={DEPLOYMENT_TARGET:environment,VITE_NEWS_ENABLED:'false',VITE_SEO_INDEXABLE:'false',PRODUCTION_PUBLIC_RELEASE:'false',PRODUCTION_ACCOUNTS_ENABLED:'false',PRODUCTION_ACCOUNT_PILOT_ENABLED:'false',VITE_PASSWORD_RECOVERY_ENABLED:'false',VITE_NOTIFICATION_PREFERENCES_ENABLED:'false'};
  return {name:projects[environment],subdomain:`${projects[environment]}.pages.dev`,production_branch:'main',
    source:{config:{owner:'anish689',repo_name:'only-ipo-web',production_deployments_enabled:false,preview_deployment_setting:'none'}},
    build_config:{build_command:'npm run build:seo:publication',destination_dir:'dist'},
    deployment_configs:{production:{env_vars:Object.fromEntries(Object.entries(vars).map(([k,value])=>[k,{type:'plain_text',value}]))}},
    canonical_deployment:{id:environment==='staging'?'11111111-1111-4111-8111-111111111111':'22222222-2222-4222-8222-222222222222'}};
}
const plusSettings = {
  SEO_PLUS_RELEASE_SHA:commit, PRODUCTION_SITE_ORIGIN:'https://youripo.in',
  PRODUCTION_PUBLIC_RELEASE:'true', PRODUCTION_ACCOUNTS_ENABLED:'true',
  PRODUCTION_CANONICAL_SEO_ENABLED:'false', VITE_PRODUCTION_DIRECT_PUBLIC_READS:'true',
  VITE_SEO_INDEXABLE:'true', VITE_PASSWORD_RECOVERY_ENABLED:'true',
  VITE_NOTIFICATION_PREFERENCES_ENABLED:'false', PRODUCTION_MEMBERSHIP_LIVE_ENABLED:'true',
  VITE_MEMBERSHIP_ENABLED:'true', VITE_MEMBERSHIP_EARLY_BIRD_PAISE:'14900'
};
function simulator(options={}) {
  let state=options.state??initialState(),sha=0;
  const trace=[], records={staging:project('staging'),production:project('production')};
  if (options.displayPlan) records.production.deployment_configs.production.env_vars.PRODUCTION_PLUS_OFFER_PAISE={value:options.displayPlan};
  if(options.testOffer)Object.assign(records.staging.deployment_configs.production.env_vars,{
    VITE_MEMBERSHIP_ENABLED:{value:'true'},VITE_MEMBERSHIP_EARLY_BIRD_PAISE:{value:options.price??'14900'},
    VITE_MEMBERSHIP_LIVE:{value:options.live??'false'}
  });
  if (options.projectCanonicalSeo) Object.assign(records.production.deployment_configs.production.env_vars, {
    PRODUCTION_CANONICAL_SEO_ENABLED: { value: 'true' },
    PRODUCTION_SITE_ORIGIN: { value: 'https://youripo.in' }
  });
  if (options.ownerSettings) {
    const vars=records.production.deployment_configs.production.env_vars;
    for(const [key,value] of Object.entries(options.ownerSettings)) vars[key]={value};
  }
  if (options.plus) {
    const vars=records.production.deployment_configs.production.env_vars;
    for(const [key,value] of Object.entries({...plusSettings,...options.settings})) vars[key]={value};
  }
  const ids={staging:'33333333-3333-4333-8333-333333333333',production:'44444444-4444-4444-8444-444444444444'};
  const reply=data=>Response.json(data);
  const fetchImpl=async(input,init={})=>{
    const url=new URL(input),method=init.method??'GET';trace.push({host:url.hostname,path:url.pathname,method});
    if(url.hostname==='onlyipo-staging-api.onrender.com') {
      assert.equal(input,'https://onlyipo-staging-api.onrender.com/health');
      assert.equal(init.headers,undefined);
      assert.equal(init.redirect,'error');
      assert.equal(init.credentials,'omit');
      return new Response(options.healthBody??'Healthy',{status:options.health??200,headers:options.healthHeaders});
    }
    if(url.hostname==='api.github.com') {
      if(options.stateMissing)return new Response('',{status:404});
      if(method==='GET')return reply({sha:String(sha),content:Buffer.from(JSON.stringify(state)).toString('base64')});
      const body=JSON.parse(init.body);
      if(options.conflict || body.sha!==String(sha))return new Response('',{status:409});
      state=JSON.parse(Buffer.from(body.content,'base64'));sha++;return reply({content:{sha:String(sha)}});
    }
    const canonical=url.hostname==='youripo.in';
    const environment=canonical||url.pathname.includes('youripo-production')||url.hostname.includes('youripo-production')?'production':'staging';
    const p=records[environment];
    if(url.hostname==='api.cloudflare.com') {
      let result;
      if(url.pathname.endsWith('/history/logs'))result={data:options.missingLogs?[]:[{line:'YOURIPO_SEO_CAPTURE_RESULT='+JSON.stringify({version:1,environment,runId,outcome:options.buildFailure?'failed':'prepared',retryAfter:iso(now+(options.buildFailure?2*86_400_000:0))})}]};
      else if(url.pathname.endsWith('/rollback')) {p.canonical_deployment.id=url.pathname.split('/').at(-2);result={id:p.canonical_deployment.id};}
      else if(url.pathname.includes('/deployments')) {
        if(method==='POST' && options.triggerFailure)return new Response('',{status:503});
        result={id:ids[environment],latest_stage:{name:options.inFlight?'build':'deploy',status:options.inFlight?'active':options.buildFailure?'failure':'success'},deployment_trigger:{metadata:{commit_hash:options.wrongCommit?'b'.repeat(40):commit}}};
        if(!options.buildFailure)p.canonical_deployment.id=result.id;
      } else {
        if(method==='PATCH') {
          const updates=JSON.parse(init.body).deployment_configs.production.env_vars;
          assert.deepEqual(Object.keys(updates).sort(), ['SEO_CAPTURE_RETRY_AFTER','SEO_PUBLICATION_APPROVED_SHA',
            'SEO_PUBLICATION_LEASE_UNTIL','SEO_PUBLICATION_RUN_ID']);
          Object.assign(p.deployment_configs.production.env_vars,updates);
        }
        result=p;
      }
      return reply({success:true,result});
    }
    if(url.pathname==='/seo-publication.json')return reply({
      ...manifest(environment),
      release: environment==='production' && options.plus && !options.wrongMode ? 'plus' : environment==='production' ? options.scope : undefined, indexable: options.badManifest || (environment==='production' && (options.projectCanonicalSeo || options.plus)) || false
    });
    if(url.pathname==='/robots.txt')return new Response(canonical
      ? 'User-agent: *\nAllow: /\nSitemap: https://youripo.in/sitemap.xml\n' : 'User-agent: *\nDisallow: /\n');
    if(url.pathname==='/sitemap.xml')return new Response('<urlset><url><loc>https://youripo.in/allotments</loc></url></urlset>');
    if(url.pathname.includes('missing-page'))return new Response('missing',{status:404});
    const indexable=canonical && url.pathname!=='/account' && !options.blockedCanonical;
    const fault=options.fault?.host===url.hostname && options.fault.path===url.pathname ? options.fault : {};
    const lang=fault.lang??(url.pathname.startsWith('/hi')?'hi':'en');
    const expires=fault.expiry??manifest(environment).validUntil;
    const prefix=lang==='hi'?'/hi':'';
    const offer=environment==='production' && options.plus && !fault.missingOffer
      ? `<button class="offerHanger"></button><a class="plusSubscribe" href="${prefix}/account#membership"></a>
         <a class="sessionButton" href="${prefix}/login"></a><a class="headerSignup" href="${prefix}/register"></a>
         <a class="landingSecondary" href="${prefix}/register"></a>
         <strong>₹149</strong><s>₹299</s>₹150 <a href="${prefix}/terms#membership-policy"></a>
         ${prefix?'365 दिनों के लिए 7 दिन मुफ़्त सदस्यता लेने पर ही पैसे दें।':'for 365 days 7 days free Pay only if you choose to subscribe.'}
         ${fault.extra??''}`.replace(fault.remove??'not-present','')
      : environment==='production' && options.displayPlan && !fault.missingOffer
      ? `<button class="offerHanger">₹149 ₹299 ${lang==='hi'?'अभी आप सदस्यता नहीं ले सकते':'Subscriptions are not open yet'}</button><a href="${lang==='hi'?'/hi':''}/terms#membership-policy"></a>`
      : environment==='staging' && options.testOffer && !fault.missingOffer
      ? `<button class="offerHanger">₹149 ₹299 ${lang==='hi'?'पैसे नहीं कटेंगे':'No real charges'}</button>` : '';
    return new Response(`<html lang="${lang}"><link rel="canonical" href="${url.href}"><meta name="seo-snapshot-valid-until" content="${expires}"><template id="seo-query-state"></template>${offer}</html>`,{
      status:fault.status??200,headers:{'X-Robots-Tag':indexable?'index,follow':'noindex,follow'}
    });
  };
  return {trace,get state(){return state;},run:()=>publishSeo({environment:options.environment??'both',commit,runId,
    requireOffers:options.requireOffers,ownerCheck:options.ownerCheck,context:options.context,plusSha:options.plusSha,canonicalSeo:options.canonicalSeo===true,githubToken:'test-only-gh',cloudflareToken:'test-only-cf',fetchImpl,now:()=>now,sleep:async ms=>{trace.push({method:"WAIT",path:"",ms});},log:()=>{}})};
}
test('successful pipeline persists reservation before build, accepts staging then production',async()=>{
  const s=simulator();const result=await s.run();assert.deepEqual(result.map(r=>r.environment),['staging','production']);
  const firstWrite=s.trace.findIndex(r=>r.host==='api.github.com'&&r.method==='PUT'),firstBuild=s.trace.findIndex(r=>r.method==='POST');
  assert.ok(firstWrite<firstBuild);assert.equal(s.state.environments.production.lastSuccess.commit,commit);
  assert.equal(s.trace.filter(r=>r.method==='POST'&&r.path.endsWith('/deployments')).length,2);
});
test('waits once after each new deployment before alias verification',async()=>{
  const s=simulator();await s.run();
  const reads=s.trace.filter(r=>r.method==='WAIT'||r.path==='/seo-publication.json');
  assert.deepEqual(reads.map(r=>r.ms??r.host),[60_000,'youripo-staging.pages.dev',60_000,'youripo-production.pages.dev']);
});
for(const [fault,error] of [
  [{status:503},/HTTP 503/],
  [{lang:'en'},/failed language/],
  [{expiry:iso(now+3_600_000)},/failed expiry/],
  [{expiry:'private-response-sentinel'},/failed expiry/]
])test('rejects an inconsistent staging page without retry '+JSON.stringify(fault),async()=>{
  const host='youripo-staging.pages.dev',path='/hi/ipos';
  const s=simulator({fault:{host,path,...fault}});
  await assert.rejects(s.run(),e=>e.message.startsWith('Hosted page staging /hi/ipos ') &&
    error.test(e.message) && !e.message.includes('private-response-sentinel'));
  assert.equal(s.trace.filter(r=>r.host===host && r.path===path).length,1);
  assert.equal(s.state.attempts.length,1);
  assert.equal(s.state.environments.staging.rollback,'verified');
  assert.ok(s.trace.every(r=>!r.path.includes('youripo-production')));
});
test('stale Hindi canonical page rolls back only production',async()=>{
  const s=simulator({canonicalSeo:true,projectCanonicalSeo:true,
    fault:{host:'youripo.in',path:'/hi/allotments',expiry:iso(now+3_600_000)}});
  await assert.rejects(s.run(),/Canonical public page production .*failed expiry/);
  assert.equal(s.state.environments.staging.lastOutcome,'accepted');
  assert.equal(s.state.environments.production.rollback,'verified');
});
test('reusing a fresh manifest still requires working staging HTML before promotion',async()=>{
  const ready=simulator();await ready.run();
  const s=simulator({state:ready.state,fault:{host:'youripo-staging.pages.dev',path:'/',status:503}});
  await assert.rejects(s.run(),/Hosted page staging .*HTTP 503/);
  assert.ok(s.trace.every(r=>r.method==='GET' && !r.path.includes('youripo-production')));
});
test('staging-only acceptance never builds production',async()=>{
  const s=simulator({environment:'staging'});await s.run();assert.ok(s.trace.every(r=>!r.path.includes('youripo-production')));
});
test('approved canonical publication validates the apex and keeps preview excluded',async()=>{
  const s=simulator({canonicalSeo:true,projectCanonicalSeo:true});
  await s.run();
  assert.equal(s.state.environments.production.lastSuccess.indexable,true);
  assert.equal(s.state.environments.staging.lastSuccess.indexable,false);
  assert.ok(s.trace.some(row=>row.host==='youripo.in' && row.path==='/sitemap.xml'));
  assert.ok(s.trace.some(row=>row.host==='youripo-production.pages.dev' && row.path==='/robots.txt'));
});
test('canonical publication fails closed on approval mismatch and rolls back incorrect apex robots',async()=>{
  const mismatch=simulator({projectCanonicalSeo:true});
  await assert.rejects(mismatch.run(),/matching approval/);
  assert.ok(mismatch.trace.every(row=>row.method!=='POST' || !row.path.includes('youripo-production')));
  const blocked=simulator({canonicalSeo:true,projectCanonicalSeo:true,blockedCanonical:true});
  await assert.rejects(blocked.run(),/Canonical public page/);
  assert.equal(blocked.state.environments.production.rollback,'verified');
});
test('failed capture stops production and persists provider Retry-After beyond next daily run',async()=>{
  const s=simulator({buildFailure:true});await assert.rejects(s.run(),/Native build/);
  assert.equal(s.state.environments.staging.retryAfter,iso(now+2*86_400_000));
  assert.ok(s.trace.every(r=>!r.path.includes('youripo-production')));
});
test('missing build logs retain full crash reservation',async()=>{
  const s=simulator({missingLogs:true});await assert.rejects(s.run());assert.equal(s.state.environments.staging.retryAfter,iso(now+86_400_000));
});
test('ambiguous build submission is not retried',async()=>{
  const s=simulator({triggerFailure:true});await assert.rejects(s.run(),/503/);
  assert.equal(s.trace.filter(r=>r.method==='POST').length,1);assert.equal(s.state.environments.staging.retryAfter,iso(now+86_400_000));
  assert.equal(s.state.environments.staging.needsReview,true);
  assert.throws(()=>reserveAttempt(s.state,'staging',commit,'999',now+2*86_400_000),/manual review/);
});
test('unfinished provider deployment requires review even after cooldown',async()=>{
  const s=simulator({inFlight:true});await assert.rejects(s.run(),/timed out/);
  assert.equal(s.state.environments.staging.needsReview,true);
  assert.ok(s.trace.every(r=>!r.path.includes('youripo-production')));
  assert.throws(()=>reserveAttempt(s.state,'staging',commit,'999',now+2*86_400_000),/manual review/);
});
test('workflow uses main-only free runner, explicit enable switches and protected secret context',()=>{
  const workflow=readFileSync(new URL('../.github/workflows/seo-publication.yml',import.meta.url),'utf8');
  for(const required of ["github.ref == 'refs/heads/main'", "vars.SEO_PUBLICATION_ENABLED == 'true'",
    "vars.SEO_PUBLICATION_SCHEDULE_ENABLED == 'true'",'runs-on: ubuntu-24.04','environment: seo-publication',
    'cancel-in-progress: false','persist-credentials: false','secrets.SEO_CLOUDFLARE_PAGES_TOKEN',
    "cron: '33 6,18 * * *'"])assert.ok(workflow.includes(required),required);
  for(const forbidden of ['pull_request_target:', 'upload-artifact', 'actions/cache', 'self-hosted'])assert.equal(workflow.includes(forbidden),false,forbidden);
});
for(const [label,options] of [['absent state',{stateMissing:true}],['concurrent reservation',{conflict:true}]])
  test(`${label} makes no Cloudflare mutation`,async()=>{const s=simulator(options);await assert.rejects(s.run());assert.ok(s.trace.every(r=>r.host!=='api.cloudflare.com'||r.method==='GET'));});
for(const options of [{badManifest:true},{wrongCommit:true}])test('invalid hosted release rolls back and blocks production '+JSON.stringify(options),async()=>{
  const s=simulator(options);await assert.rejects(s.run());assert.equal(s.state.environments.staging.rollback,'verified');assert.ok(s.trace.every(r=>!r.path.includes('youripo-production')));
});
test('fresh accepted deployments are reused without builds',async()=>{
  const state=initialState();for(const e of ['staging','production'])state.environments[e].lastSuccess=manifest(e);
  const s=simulator({state});const result=await s.run();assert.ok(result.every(r=>r.outcome==='reused-fresh-accepted-publication'));assert.ok(s.trace.every(r=>r.method==='GET'));
});
test('cooldown, corrupt state, and rolling quota fail closed',()=>{
  assert.throws(()=>validateState({version:1,attempts:[],environments:{}}));
  const held=reserveAttempt(initialState(),'staging',commit,runId,now);
  assert.throws(()=>reserveAttempt(held,'staging',commit,'555',now+100),/cooldown/);
  const state=initialState();state.attempts=Array.from({length:4},()=>({environment:'staging',at:iso(now-1000)}));
  assert.throws(()=>reserveAttempt(state,'staging',commit,runId,now),/daily limit/);
});
test('publication rejects stale source data and non-gated production config',()=>{
  assert.throws(()=>validateManifest({...manifest('production'),sourceUpdatedAt:iso(now-37*3_600_000)},'production',commit,runId,now));
  const p=project('production');p.deployment_configs.production.env_vars.PRODUCTION_ACCOUNTS_ENABLED.value='true';assert.throws(()=>validateProject(p,'production'));
  assert.equal(canReuse({...manifest('staging'),sourceUpdatedAt:iso(now-37*3_600_000)},'staging',commit,now),false);
});
test('unrelated or malformed build log markers cannot release cooldown',()=>{
  assert.equal(captureResult({data:[{line:'YOURIPO_SEO_CAPTURE_RESULT={bad}'},{line:'YOURIPO_SEO_CAPTURE_RESULT='+JSON.stringify({version:1,environment:'production',runId,outcome:'prepared',retryAfter:iso(now)})}]},'staging',runId),null);
});

const approvedPlus={canonicalSeo:true,plus:true,plusSha:commit};
test('Plus still accepts staging first and never reuses a gated site for the same commit',async()=>{
  const state=initialState();
  state.environments.production.lastSuccess={...manifest('production'),indexable:true};
  const s=simulator({...approvedPlus,state});
  const results=await s.run();
  assert.deepEqual(results.map(row=>row.outcome),['accepted','accepted']);
  assert.equal(s.state.environments.production.lastSuccess.release,'plus');
  assert.equal(s.state.environments.staging.lastSuccess.release,undefined);
  assert.ok(s.trace.some(row=>row.host==='youripo.in' && row.path==='/sitemap.xml'));
  assert.ok(!canReuse(s.state.environments.production.lastSuccess,'production',commit,now,true));
});
test('Plus requires independent, exact approvals and all release controls before a production write',async()=>{
  for (const changes of [
    {plusSha:''},{plusSha:'f'.repeat(40)}, {canonicalSeo:false}, {plus:false,projectCanonicalSeo:true},
    ...Object.keys(plusSettings).map(key=>({settings:{[key]:undefined}})),
    {settings:{VITE_NOTIFICATION_PREFERENCES_ENABLED:'true'}},{settings:{VITE_NOTIFICATION_PREFERENCES_ENABLED:''}},
    {settings:{PRODUCTION_REMINDER_PILOT_ENABLED:'true'}},{settings:{PRODUCTION_ANNOUNCEMENT_PILOT_ENABLED:'true'}},
    {settings:{VITE_NEW_IPO_ANNOUNCEMENTS_ENABLED:'true'}},{settings:{VITE_MEMBERSHIP_EARLY_BIRD_PAISE:'29900'}},
    {settings:{PRODUCTION_ACCOUNT_PILOT_ENABLED:'true'}},{settings:{VITE_API_BASE_URL:'https://example.invalid'}}
  ]) {
    const s=simulator({...approvedPlus,...changes});
    await assert.rejects(s.run());
    assert.ok(!s.trace.some(row=>row.method!=='GET'&&row.path.includes('youripo-production')));
    assert.equal(s.state.attempts.filter(row=>row.environment==='production').length,0);
  }
});
test('Plus publisher rolls back on a mismatched manifest and respects the four-attempt ceiling',async()=>{
  const invalid=simulator({...approvedPlus,wrongMode:true});
  await assert.rejects(invalid.run(),/identity/);
  assert.equal(invalid.state.environments.production.rollback,'verified');
  const state=initialState();
  state.attempts=Array.from({length:4},()=>({environment:'staging',at:iso(now-100)}));
  const limited=simulator({...approvedPlus,state});
  await assert.rejects(limited.run(),/daily limit/);
  assert.ok(limited.trace.every(x=>x.method==='GET'));
});

test('adding a test offer rebuilds just staging once even with a fresh previous snapshot',async()=>{
  const ready=simulator();await ready.run();
  const first=simulator({state:ready.state,testOffer:true});
  assert.deepEqual((await first.run()).map(r=>r.outcome),['accepted','reused-fresh-accepted-publication']);
  assert.equal(first.state.environments.staging.lastSuccess.stagingOffer,true);
  assert.ok(first.trace.every(r=>r.method==='GET'||!r.path.includes('youripo-production')));
  const next=simulator({state:first.state,testOffer:true});
  await next.run();
  assert.ok(next.trace.every(r=>r.method==='GET'));
});
test('staging requires test offer and notice in both languages before production',async()=>{
  const s=simulator({testOffer:true,fault:{host:'youripo-staging.pages.dev',path:'/hi/',missingOffer:true}});
  await assert.rejects(s.run(),/failed testOffer/);
  assert.equal(s.state.environments.staging.rollback,'verified');
  assert.equal(s.state.attempts.length,1);
});
test('incorrect staging price or live mode cannot start a build',async()=>{
  for(const opts of [{price:'29900'},{live:'true'}]) {
    const s=simulator({testOffer:true,...opts});
    await assert.rejects(s.run(),/reviewed test offer/);
    assert.ok(s.trace.every(r=>r.method==='GET'));
  }
});

test('the guarded offer rollout requires staging test mode even before reservation',async()=>{
  const s=simulator({requireOffers:true});
  await assert.rejects(s.run(),/required staging test offer/);
  assert.ok(s.trace.every(r=>r.method==='GET'));
});

test('a cold or throttled API cannot reserve a build, write settings or reach production',async()=>{
  for(const option of [{health:429,healthHeaders:{'x-render-routing':'hibernate-rate-limited'}},
      {health:503},{healthBody:'Loading'}, {healthHeaders:{'Retry-After':'120'}}]){
    const s=simulator(option);
    await assert.rejects(s.run(),option.health===429?/hibernate-rate-limited/:/Staging API not ready/);
    assert.equal(s.trace.filter(x=>x.path==='/health').length,1);
    assert.ok(s.trace.every(x=>x.method==='GET' && !x.path.includes('youripo-production')));
    assert.equal(s.state.attempts.length,0);
  }
  const state=initialState();
  state.environments.staging.retryAfter=iso(now+60000);
  const blocked=simulator({state});
  await assert.rejects(blocked.run(),/cooldown/);
  assert.ok(blocked.trace.every(x=>x.path!=='/health'));
});

const publicPlan={testOffer:true,requireOffers:true,projectCanonicalSeo:true,canonicalSeo:true,displayPlan:'14900'};
test('approve staging Test Mode and public plan without enabling sales or reusing the free build',async()=>{
  const old=simulator({testOffer:true,projectCanonicalSeo:true,canonicalSeo:true});
  await old.run();
  const s=simulator({...publicPlan,state:old.state});
  const result=await s.run();
  assert.equal(result[0].outcome,'reused-fresh-accepted-publication');
  assert.equal(result[1].outcome,'accepted');
  assert.equal(s.state.environments.production.lastSuccess.displayPlan,true);
  assert.equal(s.state.environments.production.lastSuccess.release,undefined);
  const next=simulator({...publicPlan,state:s.state});
  await next.run();
  assert.ok(next.trace.every(x=>x.method==='GET' && x.path!=='/health'));
});
test('neither a missing public price nor a mismatched offer is eligible for promotion',async()=>{
  for(const value of [undefined,'149']){
    const s=simulator({...publicPlan,displayPlan:value});
    await assert.rejects(s.run(),/production plan|Public plan information/);
    assert.ok(!s.trace.some(x=>x.path.includes('youripo-production') && x.method!=='GET'));
  }
  const bad=simulator({...publicPlan,fault:{host:'youripo.in',path:'/hi/',missingOffer:true}});
  await assert.rejects(bad.run(),/publicPlan/);
  assert.equal(bad.state.environments.production.rollback,'verified');
});

for (const scope of ['OwnerLogin','OwnerRecovery','OwnerPurchase']) {
  const ownerCheck=scope+':'+commit+':'+(now/1000+1800);
  const context={GITHUB_REF:'refs/heads/main',GITHUB_REPOSITORY:'anish689/OnlyIPO.Scheduler',GITHUB_RUN_ID:runId,
    GITHUB_EVENT_NAME:'workflow_dispatch',GITHUB_RUN_ATTEMPT:'1',APPROVED_OWNER_CHECK:ownerCheck};
  const ownerSettings={PRODUCTION_OWNER_CHECK:ownerCheck,VITE_PASSWORD_RECOVERY_ENABLED:String(scope==='OwnerRecovery'||scope==='OwnerPurchase')};
  const options={...publicPlan,ownerCheck,context,scope,ownerSettings};
  test(scope+' requires staging first and cannot be reused as a normal publication',async()=>{
    const s=simulator(options);
    assert.deepEqual((await s.run()).map(r=>r.environment),['staging','production']);
    const prior=s.state.environments.production.lastSuccess;
    assert.equal(prior.release,scope);
    assert.equal(prior.displayPlan,true);
    assert.equal(canReuse(prior,'production',commit,now,true),false);
    const bad=simulator({...options,scope:undefined});
    await assert.rejects(bad.run(),/identity/);
    assert.equal(bad.state.environments.production.rollback,'verified');
  });
  test(scope+' fails closed on missing approvals, expiry, schedule, replay and mixed settings',async()=>{
    for (const delta of [
      {ownerCheck:''},{ownerSettings:{}},{context:{}},{plusSha:commit},
      {context:{...context,GITHUB_EVENT_NAME:'schedule'}},{context:{...context,GITHUB_RUN_ATTEMPT:'2'}},
      {context:{...context,APPROVED_OWNER_CHECK:'invalid'}},
      {ownerCheck:scope+':'+commit+':'+now/1000,context:{...context,APPROVED_OWNER_CHECK:scope+':'+commit+':'+now/1000}},
      {ownerSettings:{...ownerSettings,PRODUCTION_ACCOUNTS_ENABLED:'true'}},
      {ownerSettings:{...ownerSettings,VITE_PASSWORD_RECOVERY_ENABLED:String(scope==='OwnerLogin')}},
      {ownerSettings:{...ownerSettings,PRODUCTION_REMINDER_PILOT_ENABLED:'true'}},
      {ownerSettings:{...ownerSettings,PRODUCTION_MEMBERSHIP_LIVE_ENABLED:'true'}}]) {
      const s=simulator({...options,...delta});
      await assert.rejects(s.run());
      assert.ok(!s.trace.some(x=>x.path.includes('youripo-production')&&x.method!=='GET'));
    }
  });
}

test('manual choice never takes a free-form approval or infers consent from an existing variable',()=>{
  const approval='OwnerLogin:'+commit+':'+(now/1000+1800);
  const read=scope=>requestedOwnerCheck({REQUESTED_OWNER_CHECK:scope,APPROVED_OWNER_CHECK:approval});
  assert.equal(read(undefined),'');
  assert.equal(read('disabled'),'');
  assert.equal(read('OwnerLogin'),approval);
  assert.throws(()=>read('OwnerRecovery'));
  assert.throws(()=>read(approval));
  assert.throws(()=>requestedOwnerCheck({REQUESTED_OWNER_CHECK:'OwnerLogin'}));
});

test('a Plus manifest cannot substitute for working localized signup, pricing, trial and terms',async()=>{
  for(const [host,path,change] of [
    ['youripo.in','/hi/',{missingOffer:true}],['youripo.in','/',{remove:'₹149'}],
    ['youripo-production.pages.dev','/',{remove:'account#membership'}],
    ['youripo.in','/',{remove:'class="headerSignup"'}],['youripo.in','/hi/',{remove:'/hi/login'}],
    ['youripo-production.pages.dev','/hi/',{remove:'class="landingSecondary" href="/hi/register"'}],
    ['youripo.in','/hi/',{remove:'7 दिन मुफ़्त'}],['youripo.in','/',{remove:'terms#membership-policy'}],
    ['youripo.in','/',{extra:'No real charges'}],['youripo.in','/hi/',{extra:'अभी आप सदस्यता नहीं ले सकते'}]
  ]){
    const bad=simulator({...approvedPlus,fault:{host,path,...change}});
    await assert.rejects(bad.run(),/liveOffer/);
    assert.equal(bad.state.environments.production.rollback,'verified');
  }
});

test('December exception consumes exactly one audited attempt per target, in order',()=>{
  const time=Date.parse('2026-12-30T13:00:00Z'), sha='33d6b92ed687f4370d9e3d778fbebefbec942687';
  const state=initialState(), repo='anish689/OnlyIPO.Scheduler';
  for(const environment of ['staging','production']) for(let i=0;i<4;i++)
    state.attempts.push({environment,at:iso(time-i*60000),runId:String(i),commit});
  const context={GITHUB_REPOSITORY:repo,GITHUB_REF:'refs/heads/main',GITHUB_EVENT_NAME:'workflow_dispatch',
    GITHUB_WORKFLOW_REF:repo+'/.github/workflows/seo-publication.yml@refs/heads/main',
    GITHUB_RUN_ATTEMPT:'1',GITHUB_RUN_ID:'8',SEO_APPROVED_COMMIT:sha,SEO_CANONICAL_PUBLICATION_ENABLED:'true',
    SEO_PUBLICATION_TARGET:'staging',REQUESTED_OWNER_CHECK:'disabled'};
  const ledger='871a251a68ef305369ee961988d84610ce59b1a9';
  const stage=(overrides={},hash=ledger,at=time)=>reserveAttempt(state,'staging',sha,'8',at,{context:{...context,...overrides},ledger:hash});
  for(const invalid of [{GITHUB_EVENT_NAME:'schedule'},{GITHUB_RUN_ATTEMPT:'2'},{GITHUB_REF:'x'},
    {SEO_PLUS_RELEASE_SHA:sha},{SEO_APPROVED_COMMIT:commit},{SEO_PUBLICATION_TARGET:'both'},{GITHUB_WORKFLOW_REF:''}])
    assert.throws(()=>stage(invalid),/daily limit/);
  assert.throws(()=>stage({},'changed'),/daily limit/);
  assert.throws(()=>stage({},ledger,time+6*3600000),/daily limit/);
  const next=stage();
  assert.deepEqual(next.attempts.slice(0,8),state.attempts);
  assert.equal(next.attempts.at(-1).exception,'dec30');
  const prod=s=>reserveAttempt(s,'production',sha,'9',time,{context:{...context,GITHUB_RUN_ID:'9',
    SEO_PUBLICATION_TARGET:'both',REQUESTED_OWNER_CHECK:'OwnerPurchase'}});
  assert.throws(()=>prod(state),/daily limit/);
  assert.throws(()=>prod(next),/daily limit/);
  next.environments.staging={retryAfter:iso(time),lastOutcome:'failed'};
  assert.throws(()=>prod(next),/daily limit/);
  Object.assign(next.environments.staging,{lastOutcome:'accepted',lastSuccess:{commit:sha,runId:'8',stagingOffer:true}});
  next.environments.production.needsReview=true;
  assert.throws(()=>prod(next),/manual review/);
  delete next.environments.production.needsReview;
  const done=prod(next);
  assert.equal(done.attempts.length,10);
  done.environments.production={retryAfter:iso(time)};
  assert.throws(()=>prod(done),/daily limit/);
  assert.throws(()=>reserveAttempt(done,'staging',sha,'8',time,{context,ledger}),/daily limit/);
});
