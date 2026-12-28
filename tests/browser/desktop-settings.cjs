const assert=require('node:assert/strict');
module.exports=async page=>{
  assert.equal(await page.locator('#desktop').count(),0);
  let enabled=false,legacyAutoStart=false,autostartCalls=[],shortcuts=0,opened=[],quits=0;
  await page.route('**/api/desktop/autostart',async route=>{
    const requested=route.request().postDataJSON().enabled;
    autostartCalls.push(requested);
    enabled=requested;
    if(!requested)legacyAutoStart=false;
    await route.fulfill({json:{available:true,autoStart:enabled,legacyAutoStart,tray:true}});
  });
  await page.route('**/api/desktop/shortcut',async route=>{shortcuts++;await route.fulfill({json:{path:'fixture'}});});
  await page.route('**/api/desktop/open-folder',async route=>{
    opened.push(route.request().postDataJSON().target);
    await route.fulfill({json:{path:'fixture'}});
  });
  await page.route('**/api/desktop/quit',async route=>{quits++;await route.fulfill({json:{ok:true}});});
  let consent=false, lanRequests=0;
  const address='http://192.168.10.11:8083';
  await page.route('**/api/desktop/lan',async route=>{
    if(route.request().method()==='GET') return route.fulfill({json:{enabled:true,urls:[address]}});
    const {enabled}=route.request().postDataJSON();
    if(++lanRequests===1) return route.fulfill({status:400,json:{error:'无法保存开关'}});
    await route.fulfill({json:{enabled,urls:[],warning:enabled?'等待网络连接':null}});
  });
  const onDialog=dialog=>dialog.message().includes('尚未设置访问密码')&&!consent?dialog.dismiss():dialog.accept();
  page.on('dialog',onDialog);
  try{
    await page.evaluate(async()=>{
      const module=await import('/js/desktop-settings.js');
      document.querySelector('#settings-form').insertAdjacentHTML('afterbegin',module.desktopSettings({available:true,url:'http://localhost:8083/',lan:{enabled:false,urls:[]},autoStart:false,legacyAutoStart:true,tray:true,dataDirectory:'D:\\Aelora\\data'}));
      module.bindDesktopSettings();
    });
    assert((await page.locator('#desktop').textContent()).includes('系统托盘'));
    assert((await page.locator('#desktop').textContent()).includes('D:\\Aelora\\data'));
    const viewport=page.viewportSize();
    const directory=page.locator('.desktop-actions code');
    const original=await directory.textContent();
    await directory.evaluate(el=>el.textContent+='very-long-path'.repeat(12));
    for(const width of [320,390,761,960]){
      await page.setViewportSize({width,height:844});
      assert(await page.locator('#desktop').evaluate(el=>el.scrollWidth<=el.clientWidth));
      assert(await page.locator('.source-config .hint').first().evaluate(el=>el.clientWidth>=140));
      const switches=page.locator('#settings-form input[role=switch]');
      assert(await switches.evaluateAll(items=>items.every(el=>el.offsetWidth===42&&el.offsetHeight===24)));
    }
    await directory.evaluate((el,text)=>el.textContent=text,original);
    await page.setViewportSize(viewport);
    const lan=page.getByRole('switch',{name:'局域网访问'});
    assert.equal(await lan.isChecked(),false);
    assert(await page.locator('#desktop-lan-password').isVisible());
    await lan.click();
    assert.equal(lanRequests,0,'cancel leaves LAN off');
    consent=true;
    await lan.click();
    await page.getByText('无法保存开关',{exact:true}).waitFor();
    assert.equal(await lan.isChecked(),false);
    await lan.click();
    await page.getByText('等待网络连接',{exact:true}).waitFor();
    assert.equal(await lan.isChecked(),true);
    await page.locator('#desktop-lan-refresh').click();
    await page.locator('.lan-address').waitFor();
    assert.equal(await page.locator('.lan-address code').textContent(),address);
    await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async url=>window.copiedLan=url}}));
    await page.locator('.lan-address button').click();
    assert.equal(await page.evaluate(()=>window.copiedLan),address);
    await page.evaluate(()=>{delete navigator.clipboard;delete window.copiedLan;});
    await lan.click();
    await page.locator('#desktop-lan:not(:checked):enabled').waitFor();
    assert.equal(await page.locator('.lan-address').count(),0);
    assert((await page.locator('#desktop-lan-summary').textContent()).includes('localhost:8083'));
    assert.equal(lanRequests,3);
    assert(await page.locator('#desktop-legacy-autostart').isVisible());
    await page.locator('#desktop-clear-legacy-autostart').click();
    await page.waitForFunction(()=>!document.querySelector('#desktop-clear-legacy-autostart').disabled);
    assert.deepEqual(autostartCalls,[false]);
    assert.equal(await page.locator('#desktop-legacy-autostart').isHidden(),true);
    assert.equal(await page.locator('#desktop-autostart').isChecked(),false);
    const startup=page.getByRole('switch',{name:'开机自动启动'});
    await startup.focus();
    await startup.press('Space');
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
          dataDirectory:'/Users/fixture/Library/Application Support/Aelora'
        });
        bindDesktopSettings();
      },bundle);
      const text=await page.locator('#desktop').textContent();
      assert(text.includes('菜单栏'));
      assert(text.includes('监听地址由启动参数或服务配置指定'));
      assert.equal(await page.locator('#desktop-lan').count(),0);
      assert(text.includes('下次登录时生效'));
      assert.equal(text.includes('拖到「应用程序」或 Dock'),bundle);
      assert.equal(await page.locator('#desktop-shortcut').count(),bundle?0:1);
    }
  }finally{
    page.off('dialog',onDialog);
    await page.evaluate(()=>document.querySelector('#desktop').remove());
    await page.unroute('**/api/desktop/lan');
    await page.unroute('**/api/desktop/autostart');
    await page.unroute('**/api/desktop/shortcut');
    await page.unroute('**/api/desktop/open-folder');
    await page.unroute('**/api/desktop/quit');
  }
};
