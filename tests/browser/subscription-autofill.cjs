const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');

module.exports=async function verifySubscriptionAutofill(page,fixture){
  const input=name=>page.locator('#sub-form [name='+name+']');
  const button=()=>page.locator('#sub-ai-fill');
  const status=()=>page.locator('#sub-ai-status');
  const values=()=>page.locator('#sub-form').evaluate(form=>Object.fromEntries(['namePath','season','name','url','directory','filter','excludeFilter','nodeId','enabled'].map(name=>[name,form.elements[name].type==='checkbox'?form.elements[name].checked:form.elements[name].value])));
  const subscriptions=()=>page.evaluate(()=>fetch('/api/subscriptions').then(r=>r.json()));
  const initial=await subscriptions();
  const directoryHistory=await page.evaluate(()=>Object.entries(localStorage).filter(([key])=>key.startsWith('aria2fast.directories.')));
  const viewport=page.viewportSize();
  const result={namePath:'AI 测试作品',season:2,name:'AI 测试订阅'};
  let profile,saved,receive,pending;
  const endpoint='**/api/subscriptions/autofill';
  const routeHandler=route=>new Promise(resolve=>{
    const request=route.request();
    pending={
      body:request.postDataJSON(),
      headers:request.headers(),
      respond:async(body,statusCode=200)=>{
        pending=null;
        await route.fulfill({status:statusCode,contentType:'application/json',body:JSON.stringify(body)});
        resolve();
      }
    };
    receive(pending);
  });
  const start=async()=>{
    const request=new Promise(resolve=>{receive=resolve;});
    await button().click();
    return request;
  };
  const idle=()=>page.waitForFunction(()=>document.querySelector('#sub-ai-fill')?.getAttribute('aria-busy')==='false');
  try{
    await page.locator('nav a[data-page=subscriptions]').click();
    await page.locator('#new-sub').click();
    await input('url').fill(fixture+'/feed?autofill=1');
    assert.equal(await button().isDisabled(),true,'An RSS address alone cannot enable AI without a configured model');
    assert.match(await status().textContent(),/设置.*AI/);

    profile=await page.evaluate(async fixture=>{
      const {api,refreshConfig}=await import('/js/core.js');
      const profile=await api('/ai/profiles','POST',{name:'浏览器补全测试',baseUrl:fixture,modelName:'autofill-browser-model',apiKey:'test-key',protocol:'OpenAIChatCompletions'});
      await refreshConfig();
      return profile;
    },fixture);
    for(const url of ['not-a-url','ftp://example.test/feed','https://user:password@example.test/feed']){
      await input('url').fill(url);
      assert.equal(await button().isDisabled(),true,'Only an HTTP(S) RSS address without credentials enables AI');
    }
    await input('url').fill(fixture+'/feed?autofill=1');
    assert.equal(await button().isEnabled(),true);
    await input('nodeId').selectOption('fixture');
    await input('directory').fill('/autofill/root');
    await input('filter').fill('1080p');
    await input('excludeFilter').fill('HEVC');
    await input('enabled').uncheck();
    const original=await values();
    await page.route(endpoint,routeHandler);

    let previewRequests=0;
    const observePreview=request=>{if(request.url().endsWith('/api/subscriptions/preview'))previewRequests++;};
    page.on('request',observePreview);

    let request=await start();
    assert.deepEqual(request.body,{url:fixture+'/feed?autofill=1'});
    assert.equal(request.headers['x-aria2fast'],'1');
    assert.equal(await button().getAttribute('aria-busy'),'true');
    assert.equal(await button().isDisabled(),true);
    assert.equal(await page.locator('#sub-form [type=submit]').isDisabled(),true,'Saving waits for the requested information');
    assert.equal(await button().evaluate(el=>el.classList.contains('working')),true);
    await page.locator('#preview-sub').click();
    await page.locator('#sub-form').evaluate(form=>form.requestSubmit());
    assert.equal(previewRequests,0,'Preview and Enter cannot submit while AI information is pending');
    fs.mkdirSync(path.resolve(__dirname,'../../artifacts/screenshots'),{recursive:true});
    await page.screenshot({path:path.resolve(__dirname,'../../artifacts/screenshots/subscription-autofill-working.png')});
    await request.respond(result);
    await idle();
    const filled=await values();
    assert.equal(filled.namePath,result.namePath);
    assert.equal(filled.season,'2');
    assert.equal(filled.name,result.name);
    for(const name of ['url','directory','filter','excludeFilter','nodeId','enabled'])assert.equal(filled[name],original[name],name+' must be preserved');
    assert.equal(await page.locator('[data-final-directory]').textContent(),'/autofill/root/AI 测试作品/Season 2');
    assert.equal(await page.locator('#sub-form .ai-field-filled').count(),3);
    assert.equal(await button().evaluate(el=>el.classList.contains('completed')),true);
    assert.equal((await subscriptions()).length,initial.length,'Filling information cannot save a subscription');
    await page.locator('#preview-sub').click();
    await page.locator('#feed-preview [data-back]').waitFor();
    assert.equal(await button().isDisabled(),true,'A preview prevents starting a concurrent AI request');
    await page.locator('#feed-preview [data-back]').click();
    await page.waitForFunction(()=>document.querySelector('#sub-ai-fill')?.disabled===false);
    assert.equal(await button().isEnabled(),true,'Returning from preview restores AI availability');
    page.off('request',observePreview);
    for(const width of [1440,390]){
      await page.setViewportSize({width,height:844});
      assert(await page.locator('#modal').evaluate(el=>el.scrollWidth<=el.clientWidth+1),'AI controls fit the dialog');
      await button().scrollIntoViewIfNeeded();
      await page.screenshot({path:path.resolve(__dirname,'../../artifacts/screenshots/subscription-autofill-'+width+'.png')});
    }
    await page.setViewportSize(viewport);

    await input('namePath').fill('手工微调');
    assert.equal(await button().evaluate(el=>el.classList.contains('completed')),false);
    const beforeError=await values();
    request=await start();
    await request.respond({error:'模型测试失败，请稍后重试'},502);
    await idle();
    assert.match(await status().textContent(),/模型测试失败/);
    assert.equal(await status().evaluate(el=>el.classList.contains('error-text')),true);
    assert.deepEqual(await values(),beforeError,'Failed requests preserve every form field');

    request=await start();
    await request.respond({namePath:'部分结果',season:3,name:''});
    await idle();
    assert.match(await status().textContent(),/信息不完整/);
    assert.deepEqual(await values(),beforeError,'An incomplete response cannot partially overwrite the form');

    request=await start();
    await input('namePath').fill('请求期间手动修改');
    await request.respond(result);
    await idle();
    assert.equal(await input('namePath').inputValue(),'请求期间手动修改');
    assert.match(await status().textContent(),/内容已更改.*忽略/);
    request=await start();
    await input('url').fill(fixture+'/feed?autofill=changed');
    await request.respond(result);
    await idle();
    assert.equal(await input('namePath').inputValue(),'请求期间手动修改');
    assert.match(await status().textContent(),/内容已更改.*忽略/);

    request=await start();
    await page.locator('#modal-close').click();
    await page.locator('#new-sub').click();
    await input('url').fill(fixture+'/feed?autofill=reopened');
    await request.respond(result);
    await page.waitForTimeout(100);
    assert.equal(await input('namePath').inputValue(),'');
    assert.equal(await input('name').inputValue(),'');
    assert.equal(await input('season').inputValue(),'0','A response for a closed form cannot fill its replacement');

    request=await start();
    await request.respond(result);
    await idle();
    await input('name').fill('补全后手动修改的订阅');
    await input('enabled').uncheck();
    await page.locator('#sub-form [type=submit]').click();
    await page.locator('#feed-preview [data-confirm]').waitFor();
    assert.equal((await subscriptions()).length,initial.length,'A completed AI request still requires save confirmation');
    await page.locator('#feed-preview [data-confirm]').click();
    await page.locator('#sub-form').waitFor({state:'hidden'});
    saved=(await subscriptions()).find(s=>s.url===fixture+'/feed?autofill=reopened');
    assert(saved,'The user can save after reviewing the completed information');
    assert.equal(saved.name,'补全后手动修改的订阅');
    assert.equal(saved.namePath,result.namePath);
    assert.equal(saved.season,result.season);
  }finally{
    if(pending)await pending.respond({error:'测试结束'},500);
    await page.unroute(endpoint,routeHandler);
    await page.setViewportSize(viewport);
    await page.evaluate(async({profile,saved,directoryHistory})=>{
      const {api,refreshConfig}=await import('/js/core.js');
      if(saved)await api('/subscriptions/'+saved.id,'DELETE');
      if(profile)await api('/ai/profiles/'+profile.id,'DELETE');
      for(const key of Object.keys(localStorage))if(key.startsWith('aria2fast.directories.'))localStorage.removeItem(key);
      for(const [key,value] of directoryHistory)localStorage.setItem(key,value);
      await refreshConfig();
    },{profile,saved,directoryHistory});
  }
};
