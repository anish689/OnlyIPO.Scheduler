import process from 'node:process';
import { pathToFileURL } from 'node:url';
import { ACCOUNT, REPOSITORY, STATE_BRANCH, STATE_PATH, projects, validateState, reserveAttempt,
  captureResult, canReuse, validateManifest, validateProject, unchangedProjectSettings, iso } from './seo-publication-policy.mjs';

// Owner-approved exception for one gated public UI update. No general production selector.
const singleTarget='catalogue-54a1623';
const approvedSite='54a162330ef2e97b6d6feb45b3be45ab8ce0d525';
const sourceLedger='dbdf5383bc49d7f17667d850a981f94d35c6ca47';
const rollbackId='87eaf959-9a78-4049-9609-ff6bbae03026';

function authorizeCatalogue({context,commit,runId,canonicalSeo,plusSha,requireOffers,state,sha,at}) {
  if (context.GITHUB_REPOSITORY!==REPOSITORY || context.GITHUB_REF!=='refs/heads/main' ||
      context.GITHUB_EVENT_NAME!=='workflow_dispatch' || context.GITHUB_RUN_ATTEMPT!=='1' ||
      context.GITHUB_RUN_ID!==runId || commit!==approvedSite || !canonicalSeo || plusSha || !requireOffers ||
      sha!==sourceLedger || !Number.isFinite(at) || at<Date.parse('2026-12-29T07:48:00Z') || at>=Date.parse('2026-12-29T10:00:00Z') ||
      state.environments.production.lastSuccess?.deployment!==rollbackId ||
      state.environments.production.lastOutcome!=='accepted' ||
      Object.values(state.environments).some(e=>e.active || e.needsReview))
    throw new Error('One-time production catalogue authorization is absent or expired.');
  reserveAttempt(state,'production',commit,runId,at);
}

export async function publishSeo({ environment='both', commit, runId, githubToken, cloudflareToken,
  canonicalSeo=false, plusSha='', requireOffers=false, context=process.env, preflight, fetchImpl=globalThis.fetch, now=()=>Date.now(),
  sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms)), log=console.log }={}) {
  const single=environment===singleTarget;
  if(!['staging','both',singleTarget].includes(environment) || !/^[a-f0-9]{40}$/.test(commit??'') || !/^\d+$/.test(runId??'') || !githubToken || !cloudflareToken)
    throw new Error('Missing or invalid publication configuration.');
  if (environment==='both' && plusSha && (plusSha !== commit || !canonicalSeo))
    throw new Error('Plus approval must match the canonical production commit.');
  async function request(base, path, token, method='GET', body) {
    const headers={Accept:'application/json',Authorization:`Bearer ${token}`};
    const isForm=body instanceof FormData;
    if(body && !isForm)headers['Content-Type']='application/json';
    const response=await fetchImpl(base+path,{method,headers,body:body?(isForm?body:JSON.stringify(body)):undefined,redirect:'error',signal:AbortSignal.timeout(60_000)});
    if(!response.ok)throw new Error(`Publication control request failed with HTTP ${response.status}; no retry.`);
    const result=await response.json();
    if(base.includes('cloudflare') && result.success!==true)throw new Error('Cloudflare rejected publication control request.');
    return base.includes('cloudflare')?result.result:result;
  }
  const gh=(path,method,body)=>request('https://api.github.com',`/repos/${REPOSITORY}${path}`,githubToken,method,body);
  const cf=(environment,path='',method,body)=>request('https://api.cloudflare.com/client/v4',`/accounts/${ACCOUNT}/pages/projects/${projects[environment]}${path}`,cloudflareToken,method,body);
  let stored=await gh(`/contents/${STATE_PATH}?ref=${STATE_BRANCH}`);
  let state=validateState(JSON.parse(Buffer.from(stored.content,'base64').toString('utf8')));
  // The one-time window checks the same ledger version used by the first conditional write.
  if (preflight) preflight(state,stored.sha,now());
  if (single) authorizeCatalogue({context,commit,runId,canonicalSeo,plusSha,requireOffers,state,sha:stored.sha,at:now()});
  async function save(next) {
    validateState(next);
    const result=await gh(`/contents/${STATE_PATH}`,'PUT',{branch:STATE_BRANCH,sha:stored.sha,
      message:`Record bounded SEO publication ${runId}`,content:Buffer.from(JSON.stringify(next,null,2)+'\n').toString('base64')});
    stored={sha:result.content.sha};state=next;
  }
  async function hosted(environment,path,canonical=false) {
    const host=canonical?'youripo.in':`${projects[environment]}.pages.dev`;
    return fetchImpl(`https://${host}${path}`,{cache:'no-store',headers:{'Cache-Control':'no-cache',Accept:path.endsWith('.json')?'application/json':'text/html'},redirect:'manual',credentials:'omit',signal:AbortSignal.timeout(30_000)});
  }
  async function checkPages(environment,manifest,canonical=false,stagingOffer=false,displayPlan=false) {
    for(const path of ['/','/hi/','/ipos','/hi/ipos','/allotments','/hi/allotments']) {
      const label=canonical?'Canonical public page':'Hosted page';
      const where=`${label} ${environment} ${path}`;
      const response=await hosted(environment,path,canonical);
      if(response.status!==200)throw new Error(`${where} HTTP ${response.status}.`);
      const html=await response.text();
      const robots=response.headers.get('X-Robots-Tag');
      const expiry=html.match(/<meta[^>]*name="seo-snapshot-valid-until"[^>]*content="([^"]+)"/i)?.[1];
      const checks={
        robots:canonical ? robots==='index,follow' : robots?.includes('noindex'),
        language:html.includes(`<html lang="${path.startsWith('/hi')?'hi':'en'}"`),
        data:html.includes('id="seo-query-state"'),
        expiry:expiry===manifest.validUntil && Date.parse(expiry)>now(),
        canonical:!canonical || html.includes(`<link rel="canonical" href="https://youripo.in${path}">`)
      };
      if(environment==='staging' && (path==='/' || path==='/hi/')) {
        const offer=html.includes('class="offerHanger"');
        checks.testOffer=stagingOffer
          ? offer && html.includes('₹149') && html.includes('₹299') &&
            html.includes(path==='/'?'No real charges':'पैसे नहीं कटेंगे')
          : !offer;
      }
      if (displayPlan && (path==='/' || path==='/hi/')) {
        const hindi=path==='/hi/';
        checks.publicPlan=html.includes('class="offerHanger"') && html.includes('₹149') && html.includes('₹299') &&
          html.includes(hindi?'अभी आप सदस्यता नहीं ले सकते':'Subscriptions are not open yet') &&
          html.includes((hindi?'/hi':'')+'/terms#membership-policy') &&
          !html.includes(hindi?'पैसे नहीं कटेंगे':'No real charges') && !html.includes('payment-simulator.');
      }
      // Only report fixed paths and check names. Never include response data.
      const failed=Object.keys(checks).filter(key=>!checks[key]);
      if(failed.length)throw new Error(`${where} HTTP 200 failed ${failed.join(', ')}.`);
    }
    if(canonical)return checkCanonicalResources(environment);
    const robots=await hosted(environment,'/robots.txt');
    if(robots.status!==200 || !(await robots.text()).includes('Disallow: /'))throw new Error('Preview crawler protection changed.');
    const missing=await hosted(environment,'/hi/seo-publication-missing-page');
    if(missing.status!==404)throw new Error('Hosted Hindi 404 acceptance failed.');
  }
  async function checkCanonicalResources(environment) {
    const robots=await hosted(environment,'/robots.txt',true);
    const rules=await robots.text();
    if (robots.status!==200 || !rules.includes('Allow: /') || rules.includes('Disallow: /')
        || !rules.includes('Sitemap: https://youripo.in/sitemap.xml')) {
      throw new Error('Canonical robots does not permit crawling and advertise the sitemap.');
    }
    const sitemap=await hosted(environment,'/sitemap.xml',true);
    if (sitemap.status!==200 || !(await sitemap.text()).includes('<loc>https://youripo.in/allotments</loc>'))
      throw new Error('Canonical sitemap is unavailable or incomplete.');
    const account=await hosted(environment,'/account',true);
    if (!account.headers.get('X-Robots-Tag')?.includes('noindex'))
      throw new Error('Private routes must remain excluded from search.');
  }
  const results=[];
  for(const target of single?['production']:environment==='both'?['staging','production']:['staging']) {
    const indexable=canonicalSeo && target==='production';
    const approvedPlus = target==='production' ? plusSha : '';
    const release = approvedPlus ? 'plus' : undefined;
    const project=validateProject(await cf(target),target,indexable,approvedPlus);
    // A test offer changes the staging bundle even for the same web commit.
    // Read the approved Pages configuration. The publisher never sets these flags.
    const vars=project.deployment_configs.production.env_vars;
    const stagingOffer=target==='staging' && vars.VITE_MEMBERSHIP_ENABLED?.value==='true';
    if(target==='staging' && requireOffers && !stagingOffer)
      throw new Error('The required staging test offer is unavailable.');
    if(stagingOffer && (vars.VITE_MEMBERSHIP_EARLY_BIRD_PAISE?.value!=='14900' ||
        vars.VITE_MEMBERSHIP_LIVE?.value==='true' || vars.PRODUCTION_MEMBERSHIP_LIVE_ENABLED?.value==='true'))
      throw new Error('Staging requires the reviewed test offer with live billing disabled.');
    const displayPlan=target==='production' && vars.PRODUCTION_PLUS_OFFER_PAISE?.value==='14900';
    if (target==='production' && requireOffers && !approvedPlus && !displayPlan)
      throw new Error('Expected the production plan with enrollment closed.');
    if (single) {
      if(project.canonical_deployment?.id!==rollbackId || !displayPlan)
        throw new Error('Production rollback target or plan changed.');
      const response=await fetchImpl('https://youripo-production-api.onrender.com/health',{
        method:'GET',redirect:'error',credentials:'omit',cache:'no-store',signal:AbortSignal.timeout(30_000)
      });
      if (response.status!==200 || response.headers.has('Retry-After') || (await response.text()).trim()!=='Healthy')
        throw new Error('Production is not ready. No publication reserved.');
      authorizeCatalogue({context,commit,runId,canonicalSeo,plusSha,requireOffers,state,sha:stored.sha,at:now()});
    }
    const last=state.environments[target].lastSuccess;
    const sameOffer=target==='staging' ? (last?.stagingOffer===true)===stagingOffer
      : (last?.displayPlan===true)===displayPlan;
    if(sameOffer && !state.environments[target].needsReview && canReuse(last,target,commit,now(),indexable,release)) {
      const response=await hosted(target,'/seo-publication.json');
      const live=response.ok?await response.json():null;
      if(canReuse(live,target,commit,now(),indexable,release) && live.runId===last.runId) {
        await checkPages(target,live,false,stagingOffer,displayPlan);
        if (indexable) await checkPages(target,live,true,false,displayPlan);
        results.push({environment:target,outcome:'reused-fresh-accepted-publication',commit,validUntil:live.validUntil});
        continue;
      }
    }
    if (target==='staging') {
      // Check capacity without mutating the ledger. A hibernating service can
      // reject requests before the application sees them. Do not spend a slot.
      reserveAttempt(state,target,commit,runId,now());
      const response=await fetchImpl('https://onlyipo-staging-api.onrender.com/health',{
        method:'GET',redirect:'error',credentials:'omit',cache:'no-store',signal:AbortSignal.timeout(90_000)
      });
      if (response.status!==200 || response.headers.has('Retry-After') || (await response.text()).trim()!=='Healthy') {
        const reason=response.headers.get('x-render-routing')==='hibernate-rate-limited'?' (hibernate-rate-limited)':'';
        throw new Error(`Staging API not ready. HTTP ${response.status}${reason}. No build reserved.`);
      }
      // Do not cross the end of a bounded window during a slow startup.
      if (preflight) preflight(state,stored.sha,now());
    }
    const retryAfter=state.environments[target].retryAfter;
    await save(reserveAttempt(state,target,commit,runId,now())); // Durable CAS before any native build/capture.
    let deployment, result, submitted=false, accepted=false, rollback='not-needed';
    const previous=project.canonical_deployment?.id;
    try {
      const variables={SEO_PUBLICATION_APPROVED_SHA:commit,SEO_PUBLICATION_RUN_ID:runId,
        SEO_PUBLICATION_LEASE_UNTIL:iso(now()+25*60_000),SEO_CAPTURE_RETRY_AFTER:retryAfter};
      await cf(target,'','PATCH',{deployment_configs:{production:{env_vars:Object.fromEntries(Object.entries(variables).map(([key,value])=>[key,{type:'plain_text',value}]))}}});
      const checked=validateProject(await cf(target),target,indexable,approvedPlus);
      if(unchangedProjectSettings(checked)!==unchangedProjectSettings(project))throw new Error('Unrelated provider configuration changed; stopped before build.');
      for(const [key,value] of Object.entries(variables))if(checked.deployment_configs.production.env_vars[key]?.value!==value)throw new Error('Publication lease configuration did not persist.');
      const body=new FormData();body.set('branch','main');
      submitted=true;
      deployment=await cf(target,'/deployments','POST',body);
      if(!/^[a-f0-9-]{36}$/.test(deployment.id??''))throw new Error('Provider returned an invalid deployment identity.');
      log(JSON.stringify({environment:target,outcome:'building',deployment:deployment.id,commit}));
      for(let poll=0;poll<40;poll++) {
        if(['failure','canceled'].includes(deployment.latest_stage?.status))break;
        if(deployment.latest_stage?.name==='deploy' && deployment.latest_stage?.status==='success')break;
        await sleep(30_000);
        deployment=await cf(target,`/deployments/${deployment.id}`);
      }
      const logs=await cf(target,`/deployments/${deployment.id}/history/logs?size=10000000`);
      result=captureResult(logs,target,runId);
      if(deployment.latest_stage?.name!=='deploy' || deployment.latest_stage?.status!=='success' || result?.outcome!=='prepared')
        throw new Error('Native build failed, timed out or lacks capture evidence; no retry.');
      if(deployment.deployment_trigger?.metadata?.commit_hash!==commit)throw new Error('Deployed revision differs from approval.');
      // A successful native build can precede propagation to the site's aliases.
      // Wait once before the first read. No retries or extra build reservations.
      await sleep(60_000);
      const response=await hosted(target,'/seo-publication.json');
      if(response.status!==200)throw new Error(`Publication manifest ${target} HTTP ${response.status}.`);
      const manifest=validateManifest(await response.json(),target,commit,runId,now(),indexable,release);
      await checkPages(target,manifest,false,stagingOffer,displayPlan);
      if (indexable) await checkPages(target,manifest,true,false,displayPlan);
      const next=structuredClone(state);
      next.environments[target]={retryAfter:iso(now()),lastSuccess:{...manifest,deployment:deployment.id,...(target==='staging'?{stagingOffer}:{displayPlan})},lastOutcome:'accepted'};
      await save(next);
      accepted=true;
      const record={environment:target,outcome:'accepted',deployment:deployment.id,commit,counts:manifest.counts,sourceUpdatedAt:manifest.sourceUpdatedAt,validUntil:manifest.validUntil};
      results.push(record);log(JSON.stringify(record));
    } catch(error) {
      if(deployment?.id && !result) {
        try {result=captureResult(await cf(target,`/deployments/${deployment.id}/history/logs?size=10000000`),target,runId);}catch { /* Keep the crash reservation. */ }
      }
      if(deployment?.latest_stage?.name==='deploy' && deployment.latest_stage.status==='success' && previous && !accepted) {
        try {await cf(target,`/deployments/${previous}/rollback`,'POST');rollback=(await cf(target)).canonical_deployment?.id===previous?'verified':'unverified';}
        catch {rollback='failed';}
      }
      const next=structuredClone(state),current=next.environments[target];
      current.lastOutcome='failed';current.rollback=rollback;
      const terminal=deployment && (['failure','canceled'].includes(deployment.latest_stage?.status) ||
        (deployment.latest_stage?.name==='deploy' && deployment.latest_stage?.status==='success'));
      current.needsReview=(submitted && !terminal) || ['failed','unverified'].includes(rollback) ||
        (deployment?.latest_stage?.name==='deploy' && deployment.latest_stage?.status==='success' && !previous);
      if(deployment?.id)current.lastDeployment=deployment.id;
      current.retryAfter=result?iso(Math.max(now()+30*60_000,Date.parse(result.retryAfter))):current.retryAfter;
      if(!current.needsReview)delete current.active;
      await save(next);
      log(JSON.stringify({environment:target,outcome:'failed',retryAfter:current.retryAfter,rollback,needsReview:current.needsReview}));
      throw error;
    }
  }
  return results;
}

if(process.argv[1] && import.meta.url===pathToFileURL(process.argv[1]).href) {
  try {
    const result=await publishSeo({environment:process.env.SEO_PUBLICATION_TARGET??'both',commit:process.env.SEO_APPROVED_COMMIT,
      runId:process.env.GITHUB_RUN_ID,githubToken:process.env.GITHUB_TOKEN,cloudflareToken:process.env.CLOUDFLARE_API_TOKEN,
      requireOffers:true,plusSha:process.env.SEO_PLUS_RELEASE_SHA,canonicalSeo:process.env.SEO_CANONICAL_PUBLICATION_ENABLED==='true'});
    console.log(JSON.stringify({publication:'accepted',results:result}));
  }catch(error){console.error(error.message);process.exitCode=1;}
}
