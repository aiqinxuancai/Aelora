const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const root=path.resolve(__dirname,'../..');

// A few seconds of WebM (VP8) recorded with Playwright's bundled ffmpeg: a real, seekable video without extra downloads.
async function recordVideo(browser,target){
  const context=await browser.newContext({viewport:{width:320,height:180},recordVideo:{dir:path.dirname(target),size:{width:320,height:180}}});
  const page=await context.newPage();
  await page.setContent('<body style="margin:0;background:#123"><div id="b" style="width:80px;height:80px;background:#7de0c0"></div><script>let x=0;setInterval(()=>{x=(x+7)%240;b.style.transform="translateX("+x+"px)"},40)</script></body>');
  await page.waitForTimeout(3500);
  const video=page.video();
  await context.close();
  fs.renameSync(await video.path(),target);
}

module.exports=async(page,info,browser)=>{
  const downloads=path.join(info.data,'downloads');
  const folder=path.join(downloads,'测试番剧','Season 1');
  fs.mkdirSync(folder,{recursive:true});
  const first=path.join(folder,'[Fixture] 测试番剧 - 01 [1080p].webm');
  await recordVideo(browser,first);
  fs.copyFileSync(first,path.join(folder,'[Fixture] 测试番剧 - 02 [1080p].webm'));
  fs.writeFileSync(path.join(folder,'[Fixture] 测试番剧 - 01 [1080p].sc.ass'),'\ufeff[Script Info]\nTitle: test\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:00.00,0:00:30.00,Default,,0,0,0,,{\\an8}简体字幕\\N第二行\n');
  fs.writeFileSync(path.join(folder,'[Fixture] 测试番剧 - 01 [1080p].tc.srt'),'1\n00:00:00,000 --> 00:00:30,000\n<i>繁體字幕</i>\n');
  fs.writeFileSync(first.replace(/\.webm$/,'.danmaku.xml'),'<i><d p="0.12,1,25,16777215,0,0,0,1">滚动弹幕</d><d p="2.05,5,25,65280,0,0,0,2">&lt;b&gt;顶部弹幕&lt;/b&gt;</d></i>');
  fs.writeFileSync(first.replace(/\.webm$/,'.json'),JSON.stringify([{time:0.2,text:'另一组弹幕',mode:'top'}]));
  fs.writeFileSync(path.join(downloads,'[ANi] Broken Show - 01 [1080P].mp4'),'not a video');
  const api=async(p,method='GET',data)=>{const r=await page.request.fetch(info.base+'/api'+p,{method,headers:{'X-Aelora':'1'},data});assert(r.ok(),p+' '+r.status());return r.json().catch(()=>null);};
  const original=(await api('/state')).settings;
  await api('/settings','PUT',{...original,library:{...original.library,autoDanmaku:true,danmakuServer:info.fixture}});
  const onlineRoute='**/api/library/episodes/*/danmaku/online';
  let onlineRequests=0;
  await page.route(onlineRoute,route=>{
    onlineRequests++;
    return route.fulfill({contentType:'text/plain',body:'<i><d p="0.3,5,25,16777215">在线弹幕</d></i>'});
  });
  // The subscription's Mikan page links Bangumi subject 9001, which has episode titles.
  const sub=await api('/subscriptions','POST',{name:'测试番剧',url:info.fixture+'/RSS/123?group=player',nodeId:'local',namePath:'测试番剧',season:1,mikanId:'123',enabled:false});
  await api('/library/scan','POST');
  for(let i=0;i<80;i++){const o=await api('/library');if(o.series.length===2&&o.series.every(s=>s.status!=='Pending'))break;await page.waitForTimeout(250);}

  await page.locator('nav a[data-page=library]').click();
  const card=page.locator('.library-card',{hasText:'测试番剧中文名'});
  await card.waitFor();
  assert.equal(await page.locator('nav a[data-page=library]').getAttribute('class'),'active');
  // Home: a tile per kind and the latest works; nothing played yet, so no continue watching or up next.
  assert.deepEqual(await page.locator('.shelf-head h2').allInnerTexts(),['我的媒体','最近添加的番剧 ›']);
  assert.equal(await page.locator('.media-tile',{hasText:'番剧'}).locator('small').innerText(),'2 部作品');
  assert.equal(await page.locator('.media-thumb:not(.media-tile)').count(),0);
  await page.locator('#library-search').fill('不存在的作品');
  await page.locator('#library-home .empty').waitFor();
  await page.locator('#library-search').fill('');
  await page.locator('.shelf').first().waitFor();
  // Every work, with sorting and filters; the work page leads back there.
  await page.locator('a.button[href="#library/all"]').click();
  await page.locator('#library-filter').selectOption('unmatched');
  await page.locator('.library-card',{hasText:'Broken Show'}).waitFor();
  assert.equal(await card.count(),0);
  await page.locator('#library-filter').selectOption('all');
  await card.click();
  await page.locator('.library-hero h1',{hasText:'测试番剧中文名'}).waitFor();
  assert.equal(await page.locator('.back-link').getAttribute('href'),'#library/all');
  assert.deepEqual(await page.locator('.episode-row strong').allInnerTexts(),['第一集','第二集']);
  assert.match(await page.locator('.library-source').innerText(),/Bangumi #9001.*Mikan/);
  // The 更多 menu opens over the panels below instead of being clipped by its own.
  await page.locator('.library-actions .sub-more summary').click();
  const more=await page.locator('.library-actions .sub-menu').boundingBox();
  assert.equal(await page.evaluate(([x,y])=>!!document.elementFromPoint(x,y)?.closest('.sub-menu'),[more.x+more.width/2,more.y+more.height-4]),true);
  await page.keyboard.press('Escape');

  // Manual match dialog: Bangumi search results with a choose button.
  await page.locator('#series-match').click();
  await page.locator('#match-results .hint, #match-results .match-row').first().waitFor();
  await page.locator('#match-search input').fill('Search Show');
  await page.locator('#match-search button').click();
  await page.locator('.match-row',{hasText:'Search Show'}).locator('[data-pick="9002"]').waitFor();
  await page.locator('#modal-close').click();

  // Play: autoplay after the click, Simplified Chinese subtitles first, top-aligned ASS line with its line break.
  await page.evaluate(()=>{
    localStorage.setItem('aria2fast.subtitle',JSON.stringify({language:'zh-Hans',label:'简体中文'}));
    localStorage.removeItem('aelora.subtitle');
    localStorage.setItem('aria2fast.danmaku',JSON.stringify({enabled:true,opacity:75}));
    localStorage.removeItem('aelora.danmaku');
  });
  await page.locator('.library-actions a.primary',{hasText:'播放 第 1 集'}).click();
  await page.waitForFunction(()=>{const v=document.querySelector('#player');return v&&v.readyState>=2&&!v.paused&&v.videoWidth===320;},null,{timeout:15000});
  assert.equal(await page.locator('nav a[data-page=library]').getAttribute('class'),'active');
  assert.deepEqual(await page.evaluate(()=>[...document.querySelector('#player').textTracks].map(t=>t.label+'|'+t.mode)),['简体中文 · ASS|showing','繁體中文 · SRT|disabled']);
  assert.equal(await page.evaluate(()=>localStorage.getItem('aelora.subtitle')),JSON.stringify({language:'zh-Hans',label:'简体中文'}));
  assert.equal(await page.evaluate(()=>localStorage.getItem('aelora.danmaku')),JSON.stringify({enabled:true,opacity:75}));
  await page.waitForFunction(()=>[...document.querySelector('#player').textTracks].find(t=>t.mode==='showing')?.cues?.length>0);
  assert.deepEqual(await page.evaluate(()=>{const c=[...document.querySelector('#player').textTracks].find(t=>t.mode==='showing').cues[0];return [c.text,c.line];}),['简体字幕\n第二行',0]);
  await page.locator('#player-subtitle').selectOption('t1');
  assert.equal(await page.evaluate(()=>localStorage.getItem('aelora.subtitle')),JSON.stringify({language:'zh-Hant',label:'繁體中文'}));
  assert.deepEqual(await page.evaluate(()=>{
    const frame=document.querySelector('.player-frame'), video=document.querySelector('#player');
    return [getComputedStyle(frame).backgroundColor,getComputedStyle(frame).borderTopLeftRadius,getComputedStyle(video).borderTopLeftRadius];
  }),['rgba(0, 0, 0, 0)','16px','16px']);
  fs.mkdirSync(path.join(root,'artifacts/screenshots'),{recursive:true});
  await page.screenshot({path:path.join(root,'artifacts/screenshots/library-player.png')});

  // Keyboard shortcuts and progress saved on pause.
  await page.evaluate(()=>document.activeElement?.blur());
  const saved=page.waitForRequest(r=>r.url().endsWith('/progress')&&r.method()==='POST');
  await page.keyboard.press('k');
  const progress=(await saved).postDataJSON();
  assert(progress.position>0&&progress.duration>3,JSON.stringify(progress));
  await page.keyboard.press('m');
  assert.equal(await page.evaluate(()=>document.querySelector('#player').muted),true);

  // Sidecars load automatically and the overlay follows the actual video clock.
  const toggle=page.locator('#player-danmaku');
  const settings=page.locator('#player-danmaku-settings');
  const layer=page.locator('#player-danmaku-layer');
  const comments=layer.locator('.danmaku-comment');
  async function seek(time){
    await page.locator('#player').evaluate((video,time)=>{video.currentTime=time;},time);
    await page.waitForFunction(time=>{const video=document.querySelector('#player');return !video.seeking&&Math.abs(video.currentTime-time)<0.1;},time);
  }
  await page.locator('#player-danmaku[aria-checked=true]').waitFor();
  assert.equal(await toggle.isEnabled(),true);
  assert.equal(onlineRequests,0,'A local sidecar has priority over the online source');
  await seek(0.55);
  const rolling=comments.filter({hasText:'滚动弹幕'});
  await rolling.waitFor({state:'attached'});
  const pausedAt=await rolling.evaluate(el=>el.style.transform);
  await page.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
  assert.equal(await rolling.evaluate(el=>el.style.transform),pausedAt);
  await page.locator('#player').evaluate(video=>{video.playbackRate=2;return video.play();});
  await page.waitForFunction(({position})=>{
    const rolling=[...document.querySelectorAll('.danmaku-comment')].find(el=>el.textContent==='滚动弹幕');
    return document.querySelector('#player').currentTime>0.8&&rolling&&rolling.style.transform!==position;
  },{position:pausedAt});
  await page.locator('#player').evaluate(video=>{video.pause();video.playbackRate=1;});
  await seek(0.02);
  await comments.first().waitFor({state:'detached'});
  await seek(2.2);
  const fixed=comments.filter({hasText:'<b>顶部弹幕</b>'});
  await fixed.waitFor({state:'attached'});
  assert.equal(await fixed.textContent(),'<b>顶部弹幕</b>');
  assert.equal(await fixed.locator('b').count(),0);
  await page.locator('#player-fullscreen').click();
  await page.waitForFunction(()=>document.fullscreenElement===document.querySelector('.player-frame'));
  assert.equal(await layer.evaluate(el=>document.fullscreenElement.contains(el)),true);
  await page.evaluate(()=>document.exitFullscreen());
  const fullscreen=page.locator('#player-fullscreen');
  const frame=page.locator('.player-frame');
  await page.setViewportSize({width:390,height:844});
  await frame.evaluate(el=>{el.requestFullscreen=el.webkitRequestFullscreen=undefined;});
  await fullscreen.click();
  assert.equal(await frame.evaluate(el=>el.classList.contains('player-fullscreen-fallback')),true);
  await fixed.waitFor({state:'attached'});
  await fullscreen.click();
  assert.equal(await frame.evaluate(el=>el.classList.contains('player-fullscreen-fallback')),false);
  await frame.evaluate(el=>{delete el.requestFullscreen;delete el.webkitRequestFullscreen;});
  await page.setViewportSize({width:1440,height:1000});
  await toggle.click();
  assert.equal(await toggle.getAttribute('aria-checked'),'false');
  assert.equal(await comments.count(),0);
  await toggle.click();
  await fixed.waitFor({state:'attached'});
  await settings.locator('summary').click();
  const sources=page.locator('#player-danmaku-source');
  const alternate=await sources.locator('option').evaluateAll(options=>options.map(o=>o.value).filter(value=>value.startsWith('/api/')).at(-1));
  assert(alternate);
  await sources.selectOption(alternate);
  await comments.filter({hasText:'另一组弹幕'}).waitFor({state:'attached'});
  assert.equal(await fixed.count(),0);
  await settings.locator('summary').click();

  // External players: the link opens without logging in; the M3U names the signed link.
  await page.locator('.player-actions .ext-menu summary').click();
  await page.locator('.ext-list [data-m3u]').waitFor();
  const download=page.waitForEvent('download');
  await page.locator('.ext-list [data-m3u]').click();
  const playlist=fs.readFileSync(await (await download).path(),'utf8');
  const url=playlist.split('\n').find(line=>line.startsWith(info.base+'/media/'));
  assert(playlist.startsWith('#EXTM3U\n#EXTINF:-1,[Fixture] 测试番剧 - 01 [1080p].webm\n')&&url,playlist);
  const anonymous=await fetch(url,{headers:{Range:'bytes=0-3'}});
  assert.equal(anonymous.status,206);
  assert.deepEqual([...new Uint8Array(await anonymous.arrayBuffer())],[0x1a,0x45,0xdf,0xa3]); // EBML header
  for(const link of await page.locator('.ext-list a').evaluateAll(list=>list.map(a=>a.getAttribute('href'))))
    assert.match(link,/^(potplayer|iina|infuse|vlc-x-callback|intent|nplayer-)[:/a-z-]*.*media/);

  // The end of an episode marks it watched and offers the next one.
  await page.evaluate(()=>{const v=document.querySelector('#player');v.currentTime=v.duration-0.2;v.play();});
  await page.locator('#player-next:not([hidden])',{hasText:'第 2 集 · 第二集'}).waitFor({timeout:10000});
  assert.equal(await page.locator('#player-watched').getAttribute('aria-pressed'),'true');
  await page.locator('#player-next a.primary').click();
  await page.locator('.player-title h1',{hasText:'第 2 集 · 第二集'}).waitFor();
  await page.waitForFunction(()=>{const v=document.querySelector('#player');return v&&v.readyState>=2&&!v.paused;},null,{timeout:15000});
  assert.equal(await page.locator('.player-episodes a.active b').innerText(),'第二集');
  assert.match(await page.locator('.player-episodes a').first().innerText(),/✓ 已看/);
  assert.equal(await page.locator('#player-subtitle').count(),0); // no subtitles for episode 2
  await page.locator('#player').evaluate(video=>video.pause());
  await seek(0.6);
  await comments.filter({hasText:'在线弹幕'}).waitFor({state:'attached'});
  assert.equal(onlineRequests,1,'The second episode has no sidecar and fetches online danmaku');
  await settings.locator('summary').click();
  await page.locator('#player-danmaku-file').setInputFiles({
    name:'本地弹幕.json',mimeType:'application/json',
    buffer:Buffer.from(JSON.stringify([{time:0.3,text:'本地导入弹幕',mode:'bottom'}]))
  });
  await comments.filter({hasText:'本地导入弹幕'}).waitFor({state:'attached'});
  assert.equal(await toggle.isEnabled(),true);
  assert.equal(await comments.filter({hasText:'在线弹幕'}).count(),0);
  assert.equal(await comments.filter({hasText:'另一组弹幕'}).count(),0);
  await page.locator('#player-danmaku-opacity').evaluate(input=>{
    input.value='50';
    input.dispatchEvent(new Event('input',{bubbles:true}));
  });
  assert.equal(await layer.evaluate(el=>getComputedStyle(el).opacity),'0.5');
  await settings.locator('summary').click();
  await page.unroute(onlineRoute);
  await api('/settings','PUT',original);

  // Back on the wall: continue with episode 2; the first is watched.
  await page.locator('nav a[data-page=library]').click();
  await page.locator('.media-thumb',{hasText:'第 2 集 · 第二集'}).waitFor();
  await page.screenshot({path:path.join(root,'artifacts/screenshots/library-wall.png'),fullPage:true});
  await card.click();
  await page.locator('.episode-row.watched',{hasText:'第一集'}).waitFor();
  await page.locator('.episode-row',{hasText:'第二集'}).locator('[data-watched]').click();
  await page.locator('.episode-row.watched',{hasText:'第二集'}).waitFor();
  await page.screenshot({path:path.join(root,'artifacts/screenshots/library-detail.png'),fullPage:true});

  await require('./player-screen.cjs')(browser,page.url());

  // A file the browser cannot decode explains why and points to external players; unknown IDs explain too.
  const broken=(await api('/library')).series.find(s=>s.folderTitle==='Broken Show');
  const episode=(await api('/library/'+broken.id)).episodes[0];
  await page.goto(info.base+'/#play/'+episode.id);
  await page.locator('#player-notice .callout.error',{hasText:'外部播放器'}).waitFor({timeout:10000});
  await page.goto(info.base+'/#play/0123456789abcdef');
  await page.locator('.callout.error',{hasText:'视频不存在'}).waitFor();
  await api('/subscriptions/'+sub.id,'DELETE');

  // A movie in the default movies folder: category tabs on the wall, a file list instead of episodes, the movie title in the player.
  const movieFolder=path.join(downloads,'movies','测试电影 (2021)');
  fs.mkdirSync(movieFolder,{recursive:true});
  fs.copyFileSync(first,path.join(movieFolder,'Test.Movie.2021.1080p.webm'));
  await api('/library/scan','POST');
  await page.goto(info.base+'/#library');
  await page.locator('.media-tile',{hasText:'电影'}).click();
  const movieCard=page.locator('.library-card',{hasText:'测试电影'});
  await movieCard.waitFor();
  assert.equal(await page.locator('#library-categories a.active').innerText(),'电影 1');
  assert.equal(await page.locator('.library-card').count(),1);
  assert.match(await movieCard.locator('small').innerText(),/^电影 · 2021/);
  await page.screenshot({path:path.join(root,'artifacts/screenshots/library-movies.png'),fullPage:true});
  await movieCard.click();
  await page.locator('.library-hero h1',{hasText:'测试电影'}).waitFor();
  assert.equal(await page.locator('.panel-head h2',{hasText:'视频文件'}).count(),1);
  assert.equal(await page.locator('[data-number]').count(),0);
  await page.locator('.library-actions a.primary').click();
  await page.locator('.player-title h1',{hasText:'测试电影'}).waitFor();
  assert.equal(await page.locator('.player-title .eyebrow').innerText(),'电影');
  // A shelf per kind on the home page; its heading opens the full list. No horizontal overflow on phones.
  await page.goto(info.base+'/#library');
  await page.locator('.shelf-head a',{hasText:'最近添加的电影'}).click();
  await page.locator('#library-categories a.active',{hasText:'电影'}).waitFor();
  await page.locator('#library-categories a',{hasText:'全部'}).click();
  // The rescan above fetches the anime again, so it may briefly carry its folder name.
  await page.locator('.library-card',{hasText:'测试番剧'}).waitFor();
  assert.equal(await page.locator('.library-card').count(),3);
  await page.setViewportSize({width:390,height:844});
  await page.goto(info.base+'/#library');
  await page.locator('.media-tile').first().waitFor();
  assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),true,'Library home overflows on mobile');
  await page.setViewportSize({width:1440,height:1000});
};
