const assert=require('node:assert/strict');
module.exports=async page=>{
  assert.equal(await page.locator('#desktop').count(),0);
  let enabled=false,shortcuts=0,opened=[],quits=0;
  await page.route('**/api/desktop/autostart',async route=>{
    enabled=route.request().postDataJSON().enabled;
    await route.fulfill({json:{available:true,autoStart:enabled,tray:true}});
  });
  await page.route('**/api/desktop/shortcut',async route=>{shortcuts++;await route.fulfill({json:{path:'fixture'}});});
  await page.route('**/api/desktop/open-folder',async route=>{
    opened.push(route.request().postDataJSON().target);
    await route.fulfill({json:{path:'fixture'}});
  });
  await page.route('**/api/desktop/quit',async route=>{quits++;await route.fulfill({json:{ok:true}});});
  const onDialog=dialog=>dialog.accept();
  page.on('dialog',onDialog);
  try{
    await page.evaluate(async()=>{
      const module=await import('/js/desktop-settings.js');
      document.querySelector('#settings-form').insertAdjacentHTML('afterbegin',module.desktopSettings({available:true,autoStart:false,tray:true,dataDirectory:'D:\\Aria2Fast\\data'}));
      module.bindDesktopSettings();
    });
    assert((await page.locator('#desktop').textContent()).includes('系统托盘'));
    assert((await page.locator('#desktop').textContent()).includes('D:\\Aria2Fast\\data'));
    await page.locator('#desktop-autostart').check();
    await page.waitForFunction(()=>!document.querySelector('#desktop-autostart').disabled);
    assert(enabled);
    await page.locator('#desktop-autostart').uncheck();
    await page.waitForFunction(()=>!document.querySelector('#desktop-autostart').disabled);
    assert(!enabled);
    await page.locator('#desktop-shortcut').click();
    await page.waitForFunction(()=>!document.querySelector('#desktop-shortcut').disabled);
    assert.equal(shortcuts,1);
    await page.locator('#desktop-open-downloads').click();
    await page.waitForFunction(()=>!document.querySelector('#desktop-open-downloads').disabled);
    await page.locator('#desktop-open-data').click();
    await page.waitForFunction(()=>!document.querySelector('#desktop-open-data').disabled);
    assert.deepEqual(opened,['downloads','data']);
    await page.locator('#desktop-quit').click();
    await page.waitForFunction(()=>!document.querySelector('#desktop-quit').disabled);
    assert.equal(quits,1);

    for(const bundle of [true,false]){
      await page.evaluate(async bundle=>{
        const {desktopSettings,bindDesktopSettings}=await import('/js/desktop-settings.js');
        document.querySelector('#desktop').outerHTML=desktopSettings({
          available:true,platform:'macos',bundle,tray:true,
          dataDirectory:'/Users/fixture/Library/Application Support/Aria2Fast.Web'
        });
        bindDesktopSettings();
      },bundle);
      const text=await page.locator('#desktop').textContent();
      assert(text.includes('菜单栏'));
      assert(text.includes('下次登录时生效'));
      assert.equal(text.includes('拖到「应用程序」或 Dock'),bundle);
      assert.equal(await page.locator('#desktop-shortcut').count(),bundle?0:1);
    }
  }finally{
    page.off('dialog',onDialog);
    await page.evaluate(()=>document.querySelector('#desktop').remove());
    await page.unroute('**/api/desktop/autostart');
    await page.unroute('**/api/desktop/shortcut');
    await page.unroute('**/api/desktop/open-folder');
    await page.unroute('**/api/desktop/quit');
  }
};
