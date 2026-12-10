const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');

module.exports=async function verifySubscriptionDirectory(page,fixture){
  const directoryHistory=await page.evaluate(()=>Object.entries(localStorage).filter(([key])=>key.startsWith('aelora.directories.')));
  const subscriptions=()=>page.evaluate(()=>fetch('/api/subscriptions').then(r=>r.json()));
  const initial=await subscriptions();
  const input=name=>page.locator('#sub-form [name='+name+']');
  const save=()=>page.locator('#sub-form [type=submit]').click();
  const confirm=page.locator('#feed-preview [data-confirm]');
  const choice=page.locator('#feed-preview [data-use-feed-name]');
  const output=page.locator('#feed-preview [data-save-directory]');
  const url=fixture+'/feed?directory-confirmation=1';
  await page.locator('#new-sub').click();
  await input('url').fill(url);
  await input('nodeId').selectOption('fixture');
  await input('directory').fill('/confirmation/root');
  await input('season').fill('2');
  await input('enabled').uncheck();
  await save();
  await confirm.waitFor();
  assert(await choice.isChecked());
  assert.match(await page.locator('.subscription-save-directory').textContent(),/作品目录名未填写.*RSS 名称：测试订阅.*使用「测试订阅」/s);
  assert.equal(await output.textContent(),'/confirmation/root/测试订阅/Season 2');
  assert.equal((await subscriptions()).length,initial.length,'Opening confirmation cannot save');
  await page.locator('#feed-preview [data-back]').click();
  assert.equal(await input('namePath').inputValue(),'');
  assert.equal(await input('name').inputValue(),'');
  await save();
  await confirm.waitFor();
  await page.keyboard.press('Escape');
  assert.equal(await input('namePath').inputValue(),'');
  assert.equal((await subscriptions()).length,initial.length,'Escape cannot save');
  await save();
  await choice.uncheck();
  assert.equal(await output.textContent(),'/confirmation/root/Season 2');
  await choice.check();

  const viewport=page.viewportSize();
  fs.mkdirSync(path.resolve(__dirname,'../../artifacts/screenshots'),{recursive:true});
  for(const width of [1440,390]){
    await page.setViewportSize({width,height:844});
    assert(await page.locator('#feed-preview').evaluate(el=>el.scrollWidth<=el.clientWidth+1),'Confirmation should fit the viewport');
    // iOS Safari resolves a 0% flex-basis (flex:1) against the auto-height dialog as zero, leaving only the header and one line.
    assert.equal(await page.locator('#feed-preview .preview-body').evaluate(el=>getComputedStyle(el).flexBasis),'auto');
    assert(await page.locator('#feed-preview').evaluate(el=>el.querySelector('.preview-body').clientHeight>=Math.min(el.querySelector('.preview-body').scrollHeight,200)),'The preview body is not collapsed');
    await page.screenshot({path:path.resolve(__dirname,'../../artifacts/screenshots/subscription-directory-'+width+'.png')});
  }
  await page.setViewportSize(viewport);
  await confirm.click();
  await page.locator('#sub-form').waitFor({state:'hidden'});
  let saved=(await subscriptions()).find(s=>s.url===url);
  assert.equal(saved.name,'测试订阅');
  assert.equal(saved.namePath,'测试订阅');
  assert.equal(saved.autoDir,false);
  assert.equal(saved.season,2);

  // Existing work names stay intact; clearing one allows an explicit empty directory.
  const edit=()=>page.locator('[data-edit="'+saved.id+'"]').click();
  await page.locator('[data-edit="'+saved.id+'"]').waitFor();
  await edit();
  await save();
  await confirm.waitFor();
  assert.equal(await choice.count(),0);
  assert.equal(await output.textContent(),'/confirmation/root/测试订阅/Season 2');
  await page.locator('#feed-preview [data-back]').click();
  await input('namePath').fill('   ');
  await input('name').fill('自定义订阅名称');
  await save();
  await choice.uncheck();
  assert.equal(await output.textContent(),'/confirmation/root/Season 2');
  await confirm.click();
  await page.locator('#sub-form').waitFor({state:'hidden'});
  saved=(await subscriptions()).find(s=>s.id===saved.id);
  assert.equal(saved.name,'自定义订阅名称');
  assert.equal(saved.namePath.trim(),'');
  await page.locator('[data-edit="'+saved.id+'"]').waitFor();
  await edit();
  await input('namePath').fill('手工:作品/名');
  await save();
  await confirm.waitFor();
  assert.equal(await choice.count(),0);
  assert.equal(await output.textContent(),'/confirmation/root/手工_作品_名/Season 2');
  await confirm.click();
  await page.locator('#sub-form').waitFor({state:'hidden'});
  saved=(await subscriptions()).find(s=>s.id===saved.id);
  assert.equal(saved.namePath,'手工_作品_名');

  // A failed feed request leaves the editable form intact and cannot save.
  await page.locator('#new-sub').click();
  await input('url').fill(fixture+'/feed?directory-error=1');
  await input('enabled').uncheck();
  const fail=route=>route.fulfill({status:502,contentType:'application/json',body:JSON.stringify({error:'RSS 测试读取失败'})});
  await page.route('**/api/subscriptions/preview',fail);
  await save();
  await page.locator('.toast.error').filter({hasText:'RSS 测试读取失败'}).waitFor();
  assert.equal(await page.locator('#feed-preview').count(),0);
  assert.equal(await input('namePath').inputValue(),'');
  assert.equal((await subscriptions()).length,initial.length+1);
  await page.unroute('**/api/subscriptions/preview',fail);
  await page.locator('#modal-close').click();

  await page.evaluate(async id=>{
    await fetch('/api/subscriptions/'+id,{method:'DELETE',headers:{'X-Aelora':'1'}});
    const {subscriptions}=await import('/js/subscriptions.js');
    await subscriptions();
  },saved.id);
  await page.evaluate(history=>{
    for(const key of Object.keys(localStorage))if(key.startsWith('aelora.directories.'))localStorage.removeItem(key);
    for(const [key,value] of history)localStorage.setItem(key,value);
  },directoryHistory);
  assert.equal((await subscriptions()).length,initial.length);
};
