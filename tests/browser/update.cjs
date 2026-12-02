const assert=require('node:assert/strict');
// Version line, Settings row and update dialog against mocked update states; ends by installing, which reloads the page.
module.exports=async page=>{
  const latest={version:'v1.3.0',page:'https://github.com/aiqinxuancai/Aria2Fast.Web/releases/tag/v1.3.0',published:'2026-12-01T08:00:00Z',notes:'- 自动更新'};
  const base={current:'v1.2.0',development:false,instance:'first',mode:'desktop',checkedAt:'2026-12-02T08:00:00Z',error:null,latest,
    hasUpdate:true,canInstall:true,installBlocker:null,package:{name:'Aria2Fast.Web-win-x64.zip',size:100},autoDownload:true,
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
    await render();
    assert.equal(await text(page.locator('#version-info')),'v1.2.0 发现新版本 v1.3.0');
    assert.equal(await page.locator('#logout').count(),0);
    assert.equal(await page.locator('#theme').count(),0);
    assert(await page.locator('#settings-version [name=autoDownloadUpdates]').isChecked());

    // Docker only explains how to update the image; nothing is downloaded or installed.
    status={...base,mode:'docker',canInstall:false,installBlocker:'Docker 部署请更新镜像',docker:{image:'ghcr.io/aiqinxuancai/aria2fast.web',command:'docker compose pull && docker compose up -d'}};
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
    assert.equal(await text(page.locator('#version-info')),'v1.2.0 已是最新版本');

    // Download shows progress; the dialog polls until the package is ready, then installs and reloads on the new instance.
    status=base;await render();
    await page.locator('#settings-version [data-update=download]').click();
    await page.locator('#modal .update-progress').filter({hasText:'40 B / 100 B'}).waitFor();
    status={...status,download:{state:'ready',message:'v1.3.0 已下载，重启后完成更新',received:0,total:null}};
    await page.locator('#modal [data-update=install]').waitFor();
    assert.equal(await page.locator('#modal .callout').count(),0);
    assert.equal(await text(page.locator('#version-info')),'v1.2.0 新版本 v1.3.0 已就绪');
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
