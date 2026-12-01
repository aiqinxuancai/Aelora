const assert=require('node:assert/strict');

// Subscription posters, names from the feed, the delete dialog, and the Mikan site list with the floating save bar.
module.exports=async function verifySubscriptionManagement(page,fixture){
  const create=body=>page.evaluate(async body=>{
    const r=await fetch('/api/subscriptions',{method:'POST',headers:{'Content-Type':'application/json','X-Aria2Fast':'1'},body:JSON.stringify(body)});
    if(!r.ok)throw new Error(await r.text());
    return r.json();
  },body);
  const linked=await create({name:'海报订阅',url:fixture+'/RSS/Bangumi?bangumiId=123&subgroupid=1',nodeId:'fixture',enabled:false});
  const missing=await create({name:'无海报订阅',url:fixture+'/RSS/Bangumi?bangumiId=999999',nodeId:'fixture',enabled:false});
  const local=await create({name:'本机订阅',url:fixture+'/feed?local=1',nodeId:'local',enabled:false});

  // Already on this page: reload to list the subscriptions created above.
  await page.locator('nav a[data-page=subscriptions]').click();
  await page.reload();
  const card=id=>page.locator('.sub-card[data-sub-id="'+id+'"]');
  await card(linked.id).locator('.sub-poster img').waitFor();
  await page.waitForFunction(id=>document.querySelector('.sub-card[data-sub-id="'+id+'"] .sub-poster img')?.naturalWidth>0,linked.id);
  const thumb=card(linked.id).locator('.sub-poster img');
  assert.equal(await thumb.getAttribute('srcset'),'/api/anime/123/poster?w=96 96w, /api/anime/123/poster?w=144 144w');
  assert.match(await thumb.evaluate(img=>img.currentSrc),/\/api\/anime\/123\/poster\?w=96$/,'1x screens take the 2x thumbnail, not a full-size poster');
  assert.equal(await card(linked.id).evaluate(x=>x.classList.contains('has-poster')),true);
  await page.waitForFunction(id=>!document.querySelector('.sub-card[data-sub-id="'+id+'"] .sub-poster'),missing.id);
  assert.equal(await card(missing.id).evaluate(x=>x.classList.contains('has-poster')),false,'A poster that fails to load is removed');
  assert.equal(await card(local.id).locator('.sub-poster').count(),0,'Subscriptions without a Mikan work or library match have no poster');

  // A name left blank comes from the feed.
  await page.locator('#new-sub').click();
  assert.equal(await page.locator('#sub-form input[name=name]').getAttribute('required'),null);
  await page.locator('#sub-form input[name=url]').fill(fixture+'/RSS/Search?searchstr='+encodeURIComponent('测试命名'));
  await page.locator('#sub-form input[name=enabled]').uncheck();
  await page.locator('#sub-form button[type=submit]').click();
  await page.locator('#feed-preview [data-confirm]').click();
  const named=page.locator('.sub-card',{hasText:'测试命名 · Mikan'});
  await named.waitFor();

  // Delete: a dialog instead of confirm(); files can only be deleted for the local node.
  const remove=async id=>{await card(id).locator('summary').click();await card(id).locator('[data-delete]').click();await page.locator('#delete-sub-form').waitFor();};
  await remove(linked.id);
  assert.match(await page.locator('#delete-sub-form').textContent(),/海报订阅.*远程节点「测试节点」/s);
  assert.equal(await page.locator('#delete-sub-form [name=deleteFiles]').count(),0);
  await page.locator('#cancel-delete-sub').click();
  assert.equal(await card(linked.id).count(),1,'Cancel keeps the subscription');
  await remove(local.id);
  await page.locator('#delete-files-summary').filter({hasText:'没有找到'}).waitFor();
  assert.equal(await page.locator('#delete-sub-form [name=deleteFiles]').isDisabled(),true);
  await page.locator('#delete-sub-form [type=submit]').click();
  await page.locator('.toast').filter({hasText:'订阅已删除'}).waitFor();
  await card(local.id).waitFor({state:'detached'});
  await remove(linked.id);
  await page.locator('#delete-sub-form [type=submit]').click();
  await card(linked.id).waitFor({state:'detached'});
  for(const id of [missing.id,await named.getAttribute('data-sub-id')])
    await page.evaluate(id=>fetch('/api/subscriptions/'+id,{method:'DELETE',headers:{'X-Aria2Fast':'1'}}),id);

  // Settings: the Mikan site list with its status, and a save bar that stays in view and marks unsaved changes.
  await page.locator('nav a[data-page=settings]').click();
  assert.equal(await page.locator('[name=mikanSites]').inputValue(),fixture);
  await page.locator('#mikan-site-status .badge',{hasText:'使用中'}).waitFor();
  assert.deepEqual(await page.locator('#mikan-site-status .mikan-site-url').allTextContents(),[fixture],'The status belongs to the saved list, not an earlier check');
  const footer=page.locator('.settings-footer');
  const inView=async()=>{const box=await footer.boundingBox();const height=await page.evaluate(()=>innerHeight);return box.y>=0&&box.y+box.height<=height+1;};
  assert.equal(await inView(),true,'The save bar floats at the bottom');
  assert.equal(await page.locator('.settings-dirty').isHidden(),true);
  await page.locator('[name=mikanSites]').fill('http://127.0.0.1:1\n'+fixture+'/\n'+fixture);
  assert.equal(await page.locator('.settings-dirty').isVisible(),true);
  await page.locator('#mikan-check').click();
  await page.locator('#mikan-site-status li.failed').waitFor();
  assert.match(await page.locator('#mikan-site-status li.ok').textContent(),/使用中/);
  assert.equal(await page.locator('.settings-dirty').isHidden(),true,'Saving clears the unsaved mark');
  const saved=await page.evaluate(()=>fetch('/api/state').then(r=>r.json()).then(s=>s.settings.mikanSites));
  assert.deepEqual(saved,['http://127.0.0.1:1',fixture]);
  await page.locator('[name=mikanSites]').fill(fixture+'/mikan');
  await page.locator('#settings-form [type=submit]').click();
  await page.locator('.toast.error').filter({hasText:'只需填写协议和域名'}).waitFor();
  await page.locator('[name=mikanSites]').fill(fixture);
  await page.locator('#settings-form [type=submit]').click();
  await page.locator('.toast').filter({hasText:'设置已保存'}).waitFor();
  await page.setViewportSize({width:390,height:844});
  await page.waitForTimeout(150);
  const nav=await page.locator('.sidebar').boundingBox();const bar=await footer.boundingBox();
  assert.ok(bar.y+bar.height<=nav.y+1,'On phones the save bar sits above the navigation');
  await page.setViewportSize({width:1440,height:1000});
};
