const assert=require('node:assert/strict');
// Version line, Settings row and update dialog against mocked update states; ends by installing, which reloads the page.
module.exports=async page=>{
  const latest={version:'v1.3.0',page:'https://github.com/aiqinxuancai/Aelora/releases/tag/v1.3.0',published:'2026-12-01T08:00:00Z',notes:'- 自动更新'};
  const base={current:'v1.2.0',development:false,instance:'first',mode:'desktop',checkedAt:'2026-12-02T08:00:00Z',error:null,latest,
    hasUpdate:true,canInstall:true,installBlocker:null,package:{name:'Aelora-win-x64.zip',size:100},autoDownload:true,
    download:{state:'idle',message:'',received:0,total:null},releasesUrl:latest.page,docker:null};
  let status=base;const calls=[];
  const routes=/\/api\/update(\/(check|download|install))?$/;
  await page.route(routes,async route=>{
    const action=new URL(route.request().url()).pathname.split('/')[3];
    if(action)calls.push(action);
    if(action==='download')status={...status,download:{state:'downloading',message:'正在下载 v1.3.0',received:40,total:100}};
    if(action==='install')status={...status,download:{state:'installing',message:'正在安装更新，程序将自动重启…'}};
    await route.fulfill({json:status});
  });
  const render=()=>page.evaluate(async s=>(await import('/js/update.js')).render(s),status);
  const text=locator=>locator.innerText().then(value=>value.replace(/\s+/g,' ').trim());
  try{
    const info=page.locator('#version-info');
    const chipStatus=info.locator('.version-status');
    status={...base,checking:true,checkedAt:null,latest:null,hasUpdate:false};
    await render();
    assert.equal(await text(chipStatus),'检查中');
    assert.equal(await page.locator('#settings-version [data-update=check]').count(),0);
    status=base;
    await chipStatus.filter({hasText:'有更新'}).waitFor({timeout:4000});
    assert.equal(await text(info.locator('.version-current')),'v1.2.0');
    assert((await info.getAttribute('title')).includes('上次检查'));
    assert((await info.getAttribute('aria-label')).includes('发现新版本 v1.3.0'));
    assert.deepEqual(calls,[],'Reading the startup result must not trigger another release check');
    const viewport=page.viewportSize();
    for(const [width,height] of [[1440,900],[1024,768],[931,681],[880,720],[1440,650],[390,844]]){
      await page.setViewportSize({width,height});
      if(width<=760){
        assert(await info.isHidden());
        continue;
      }
      const {box,catGap,overflow}=await info.evaluate(el=>{
        const cat=el.parentElement.querySelector('img').getBoundingClientRect();
        const rect=el.getBoundingClientRect();
        const rail=el.closest('.sidebar');
        return {box:rect.toJSON(),catGap:cat.height?rect.top-cat.bottom:null,overflow:rail.scrollWidth>rail.clientWidth};
      });
      assert(box.height<=32&&box.bottom<=height&&!overflow,JSON.stringify({width,height,box,overflow}));
      if(width>930&&height>680)assert(catGap>=18,JSON.stringify({width,height,catGap}));
    }
    await page.setViewportSize(viewport);
    status={...base,current:'v1.0.0-long-prerelease-version.25',hasUpdate:false,latest:null,error:'连接超时'};
    await render();
    assert.equal(await text(chipStatus),'检查失败');
    assert(await chipStatus.evaluate(el=>el.scrollWidth<=el.clientWidth));
    assert((await info.getAttribute('aria-label')).includes(status.current));
    status=base;
    await render();
    assert.equal(await page.locator('#logout').count(),0);
    assert.equal(await page.locator('#theme').count(),0);
    assert(await page.locator('#settings-version [name=autoDownloadUpdates]').isChecked());

    // Docker only explains how to update the image; nothing is downloaded or installed.
    status={...base,mode:'docker',canInstall:false,installBlocker:'Docker 部署请更新镜像',docker:{image:'ghcr.io/aiqinxuancai/aelora',command:'docker compose pull && docker compose up -d'}};
    await render();
    assert.equal(await page.locator('#settings-version [name=autoDownloadUpdates]').count(),0);
    assert.equal(await page.locator('#settings-version [data-update=download]').count(),0);
    await page.locator('#settings-version [data-update=details]').click();
    assert.equal(await text(page.locator('#modal .update-command code')),'docker compose pull && docker compose up -d');
    assert.equal(await page.locator('#modal [data-update=download]').count(),0);
    await page.locator('#modal-close').click();

    // A desktop build that cannot replace itself links to the release instead.
    status={...base,canInstall:false,installBlocker:'程序目录不可写入，请手动下载新版'};
    await render();
    await page.locator('#version-info').click();
    assert((await text(page.locator('#modal .update-panel'))).includes('程序目录不可写入'));
    assert.equal(await text(page.locator('#modal .update-actions a')),'前往下载 ↗');
    await page.locator('#modal-close').click();

    status={...base,hasUpdate:false,latest:{...latest,version:'v1.2.0'}};
    await page.locator('#settings-version [data-update=check]').click();
    await page.locator('#settings-version').filter({hasText:'已是最新版本'}).waitFor();
    assert.equal(await text(chipStatus),'已是最新');

    // Download shows progress; the dialog polls until the package is ready, then installs and reloads on the new instance.
    status=base;await render();
    await page.locator('#settings-version [data-update=download]').click();
    await page.locator('#modal .update-progress').filter({hasText:'40 B / 100 B'}).waitFor();
    status={...status,download:{state:'ready',message:'v1.3.0 已下载，重启后完成更新',received:0,total:null}};
    await page.locator('#modal [data-update=install]').waitFor();
    assert.equal(await page.locator('#modal .callout').count(),0);
    assert.equal(await text(chipStatus),'更新就绪');
    assert((await info.getAttribute('title')).includes('新版本 v1.3.0 已就绪'));
    page.once('dialog',dialog=>dialog.accept());
    const reloaded=page.waitForEvent('load');
    await page.locator('#modal [data-update=install]').click();
    await page.locator('#modal .progress.indeterminate').waitFor();
    status={...base,instance:'second',current:'v1.3.0',hasUpdate:false,latest,download:{state:'idle',message:'',received:0,total:null}};
    await reloaded;
    await page.locator('#general').waitFor();
    assert.deepEqual(calls,['check','download','install']);
  }finally{
    await page.unroute(routes);
  }
};
