import { chromium, webkit } from 'playwright';
import { strict as assert } from 'node:assert';
import { pathToFileURL } from 'node:url';
import { revision } from '../web-window.mjs';

const sites = {
  staging: ['https://youripo-staging.pages.dev','https://onlyipo-staging-api.onrender.com'],
  production: ['https://youripo.in','https://youripo-production-api.onrender.com']
};
const publicPaths = new Set(['/api/v1/home','/api/v1/ipos','/api/v1/ipos/summary',
  '/api/v1/ipos/search','/api/v1/allotments']);
const sessions = new Set(['/api/auth/session-hint','/api/auth/refresh']);

export async function browse(browser, site, width, height, prefix) {
  const [origin,api] = sites[site];
  const mobile = width < 1000;
  const context = await browser.newContext({viewport:{width,height},isMobile:mobile,hasTouch:mobile,
    timezoneId:'Asia/Kolkata',serviceWorkers:'block'});
  let step='initial HTML', failed=false, calls=0, home=0, allotments=0, sessionsSeen=0;
  let firstError='none';
  try {
    const page=await context.newPage();
    page.setDefaultTimeout(12000);
    page.on('pageerror',()=>{if (!failed) firstError='page error'; failed=true;});
    page.on('response',r=>{
      const url=new URL(r.url());
      if (r.status()===429 || (publicPaths.has(url.pathname) && r.status()>=400)) {
        if (!failed) firstError=(publicPaths.has(url.pathname)?url.pathname:'other')+' HTTP '+r.status();
        failed=true;
      }
    });
    await context.route('**/*',async route=>{
      const req=route.request(),url=new URL(req.url());
      if (failed) return route.abort();
      const same=url.origin===origin;
      if (same || url.origin===api) {
        if (url.pathname==='/api/v1/home') home++;
        if (url.pathname==='/api/v1/allotments') allotments++;
        if (sessions.has(url.pathname)) {
          sessionsSeen++;
          if (site==='production') {
            failed=true;
            firstError='unexpected session request';
            return route.abort();
          }
        }
      }
      if (same && req.method()==='GET' && !url.pathname.startsWith('/api/')) return route.continue();
      if ((same || url.origin===api) && req.method()==='GET' && publicPaths.has(url.pathname) && ++calls<=15)
        return route.continue();
      // Permit only an anonymous, bodyless session probe in a new context.
      if (same && req.method()==='POST' && sessions.has(url.pathname) && !req.postData() &&
          !await req.headerValue('cookie') && !await req.headerValue('authorization')) return route.continue();
      return route.abort();
    });
    const tap=async selector=>{
      const loc=page.locator(selector).first();
      await (mobile?loc.tap():loc.click());
    };
    const layout=async()=>{
      assert.ok(!failed);
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
      assert.equal(await page.locator('iframe[src*="razorpay"]').count(),0);
    };
    const response=await page.goto(origin+prefix+'/',{waitUntil:'domcontentloaded',timeout:25000});
    assert.equal(response.status(),200);
    assert.equal(await page.locator('html').getAttribute('lang'),prefix?'hi':'en');
    await page.locator('.landingStats strong').first().filter({hasText:/\d/}).waitFor();
    step='search suggestions';
    const input=page.locator('.landingHero .ipoSearch input');
    await tap('.landingHero .ipoSearch input');
    await input.fill('India');
    await page.locator('.landingHero [role="option"]').first().waitFor();
    assert.equal(await input.inputValue(),'India');
    await input.press('Escape');
    step='guest account controls';
    if (site==='staging') {
      const menu='header .mobileAccountMenu summary:visible';
      const compact=await page.locator(menu).isVisible();
      if (compact) await tap(menu);
      for (const path of ['/login','/register'])
        await page.locator('header a[href="'+prefix+path+'"]:visible').first().waitFor();
      if (compact) await tap(menu);
    } else {
      assert.equal(await page.locator('header a[href$="/login"],header a[href$="/register"],header a[href$="/account"]').count(),0);
    }
    assert.equal(home,1);
    step='offer isolation';
    const header=page.locator('header .plusSubscribe');
    await header.waitFor({state:'visible'});
    await tap('.offerHanger');
    const dialog=page.locator('.homeOfferDialog[open]');
    await dialog.waitFor();
    const details=await dialog.innerText();
    assert.match(details,/149/);
    assert.match(details,/299/);
    const closed=prefix?'अभी आप सदस्यता नहीं ले सकते':'Subscriptions are not open yet';
    const testNotice=prefix?'पैसे नहीं कटेंगे':'No real charges';
    assert.ok(details.includes(site==='staging'?testNotice:closed));
    assert.ok(!details.includes(site==='staging'?closed:testNotice));
    await tap('.homeOfferDialog .landingPrimary');
    await page.locator('.homeOfferDialog').waitFor({state:'detached'});
    if (site==='production') {
      assert.equal(await header.getAttribute('href'),prefix+'/terms#membership-policy');
      await tap('header .plusSubscribe');
      const terms=page.locator('#membership-policy');
      await terms.waitFor();
      assert.ok((await terms.innerText()).includes(closed));
      assert.match(await terms.innerText(),/149/);
      assert.equal(await page.locator('a[href*="payment-simulator"]').count(),0);
      await layout();
      await page.goBack();
      await page.locator('.offerHanger').waitFor();
    } else {
      assert.equal(await header.getAttribute('href'),prefix+'/account#membership');
    }
    await layout();
    step='market filters';
    await tap('.landingActions .landingPrimary');
    await page.locator('.ipoBrowseDetails:visible').first().waitFor();
    for (const [market,index] of [['mainboard',2],['sme',3]]) {
      const card=page.locator('.ipoBrowseSummary button').nth(index);
      await (mobile?card.tap():card.click());
      await page.waitForURL(url=>url.searchParams.get('marketType')===market);
      await layout();
    }
    step='allotment directory';
    await tap('header a[href="'+prefix+'/allotments"]:visible');
    await page.locator('article.allotmentCard').first().waitFor();
    await layout();
    step='anonymous details and sign-in';
    await tap('header a[href="'+prefix+'/ipos"]:visible');
    await tap('.ipoBrowseDetails:visible');
    await page.waitForURL(url=>url.pathname===prefix+'/login');
    if (site==='staging') {
      await page.locator('.authForm input[type="password"]').first().waitFor();
      await page.locator('.authForm input[type="email"]').first().waitFor();
      await layout();
    } else {
      // The approved catalogue build must explain the gate before collecting credentials.
      for (const [route,title] of [
        ['/login',prefix?'अभी साइन इन नहीं कर सकते':'Sign-in isn’t open yet'],
        ['/register',prefix?'अभी नया खाता नहीं बना सकते':'Registration isn’t open yet']
      ]) {
        step='closed account page '+route;
        if (route==='/register') {
          const response=await page.goto(origin+prefix+route,{waitUntil:'domcontentloaded',timeout:25000});
          assert.equal(response.status(),200);
          assert.equal(new URL(page.url()).pathname,prefix+route);
        }
        const panel=page.locator('.accountUnavailable');
        await panel.getByRole('heading',{name:title,exact:true}).waitFor();
        for (const path of ['/ipos','/allotments'])
          await panel.locator('a[href="'+prefix+path+'"]').waitFor();
        assert.equal(await page.locator('.authPage :is(form,input,iframe),a[href$="/forgot-password"]').count(),0);
        assert.equal(await page.locator('header a[href$="/login"],header a[href$="/register"]').count(),0);
        await layout();
      }
    }
    step='recovery access';
    const recovery=await page.locator('a[href$="/forgot-password"]').count()>0;
    assert.equal(recovery,site==='staging');
    if (recovery) {
      await tap('a[href$="/forgot-password"]');
      await page.waitForURL(url=>url.pathname===prefix+'/forgot-password');
      await page.locator('input[type="email"]').first().waitFor();
      await layout();
    }
    console.log(site,width,height,prefix||'en','passed, recovery link',recovery?'visible':'closed');
  } catch (error) {
    // Never include URLs with query data, raw page text, browser traces or credentials.
    throw new Error([site,width,height,prefix||'en','failed at',step,
      error?.name==='TimeoutError'?'timeout':'check failed',firstError,
      'home',home,'allotments',allotments,'session probes',sessionsSeen].join(' '));
  } finally {await context.close();}
}

async function verify() {
  for (const [site,[origin]] of Object.entries(sites)) {
    const res=await fetch(origin+'/seo-publication.json',{redirect:'error',signal:AbortSignal.timeout(15000)});
    assert.equal(res.status,200);
    const manifest=await res.json();
    assert.ok(manifest.commit===revision && manifest.environment===site &&
      manifest.indexable===(site==='production') && !manifest.release &&
      Date.parse(manifest.validUntil)>Date.now() && Date.parse(manifest.sourceUpdatedAt)>Date.now()-36*3600000);
    for(const [engine,w,h,prefix] of [[chromium,1440,900,''],[webkit,390,844,'/hi'],[chromium,412,915,'']]){
      const browser=await engine.launch();
      try {await browse(browser,site,w,h,prefix);} finally {await browser.close();}
    }
  }
}

if(process.argv[1] && import.meta.url===pathToFileURL(process.argv[1]).href) {
  verify().catch(error=>{console.error(error.message);process.exitCode=1;});
}
