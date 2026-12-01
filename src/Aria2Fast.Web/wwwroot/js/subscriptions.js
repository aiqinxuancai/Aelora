import {directoryField,bindDirectory,rememberDirectory,previewDialog} from './directory-picker.js';
import {$,esc,state,api,toast,run,modal,closeModal,heading,empty,field,check,bindForm,nodeOptions,time,maskSecrets,bytes} from './core.js';
let list=[];
let removeMenuListeners=()=>{};
function ago(value){
  if(!value)return '尚未检查';
  const minutes=Math.floor((Date.now()-new Date(value))/60000);
  if(minutes<1)return '刚刚检查';
  if(minutes<60)return minutes+' 分钟前检查';
  if(minutes<1440)return Math.floor(minutes/60)+' 小时前检查';
  if(minutes<43200)return Math.floor(minutes/1440)+' 天前检查';
  return time(value)+' 检查';
}
// Mikan posters come at the thumbnail's own size (2x / 3x of its 46 px box, cropped to 2:3): a 400 px poster shrunk by the browser looks jagged.
const posterAttributes=url=>/^\/api\/anime\/\d+\/poster$/.test(url)
  ?'src="'+esc(url)+'?w=96" srcset="'+esc(url)+'?w=96 96w, '+esc(url)+'?w=144 144w" sizes="(max-width: 760px) 40px, 46px"'
  :'src="'+esc(url)+'"';
function subscriptionCard(s,showNode){
  const id=esc(s.id);
  const submitted=s.history.filter(h=>!h.skipped).length;
  const node=showNode?state.config.nodes.find(n=>n.id===s.nodeId)?.name||s.nodeId:'';
  const rules=[s.filter?['包含',s.filter,s.isFilterRegex]:null,s.excludeFilter?['排除',s.excludeFilter,s.isExcludeFilterRegex]:null].filter(Boolean);
  const extra=s.lastError?['<span class="sub-error" title="'+esc(s.lastError)+'">检查失败：'+esc(s.lastError)+'</span>']
    :rules.map(([label,value,regex])=>'<span class="sub-rule" title="'+label+(regex?'（正则）':'')+'：'+esc(value)+'"><small>'+label+(regex?' .*':'')+'</small><span>'+esc(value)+'</span></span>');
  const meta=['<span>已提交 <b>'+submitted+'</b></span>','<span title="最近检查：'+esc(time(s.lastChecked))+'">'+esc(ago(s.lastChecked))+'</span>',node?'<span title="下载节点">↓ '+esc(node)+'</span>':'',...extra].join('');
  // Mikan's poster first, then the media library's; the image is removed when none loads.
  const poster=s.posters?.length?'<div class="sub-poster" aria-hidden="true"><img alt="" loading="lazy" data-poster="0" '+posterAttributes(s.posters[0])+'></div>':'';
  return '<article class="sub-card'+(s.enabled?'':' paused')+(poster?' has-poster':'')+'" data-sub-id="'+id+'">'+poster+'<div class="sub-main">'+
    '<div class="sub-title"><h3 title="'+esc(s.name+'\n'+maskSecrets(s.url))+'">'+esc(s.name)+'</h3>'+(s.enabled?'':'<span class="badge paused">已暂停</span>')+'</div>'+
    '<div class="sub-meta">'+meta+'</div>'+
    '</div><div class="sub-actions"><button data-edit="'+id+'" aria-label="编辑：'+esc(s.name)+'" title="编辑">✎</button><details class="sub-more"><summary aria-label="'+esc(s.name)+'：更多操作" title="更多操作">⋯</summary><div class="sub-menu"><button data-history="'+id+'">查看历史</button><button data-check="'+id+'">立即检查</button><button data-redownload="'+id+'">重新下载全部</button><button data-toggle="'+id+'">'+(s.enabled?'暂停订阅':'启用订阅')+'</button><button data-delete="'+id+'" class="danger">删除订阅</button></div></details></div></article>';
}

export async function subscriptions(){
  removeMenuListeners();
  list=await api('/subscriptions');if(state.page!=='subscriptions')return;
  const active=list.filter(s=>s.enabled).length,showNode=new Set(list.map(s=>s.nodeId)).size>1;
  $('#content').innerHTML=heading('我的订阅','每 '+state.config.settings.subscriptionIntervalMinutes+' 分钟自动检查'+(list.length?' · '+active+' 个追更中'+(list.length>active?'，'+(list.length-active)+' 个已暂停':''):''),'<button id="check-subs">↻ 立即检查</button><button id="new-sub" class="primary">＋ 添加订阅</button>')+'<div class="card-grid sub-grid">'+list.map(s=>subscriptionCard(s,showNode)).join('')+'</div>'+(!list.length?'<div class="panel">'+empty('开始你的第一份订阅','添加 RSS 地址，或前往「发现番剧」选择喜欢的作品。','◉')+'</div>':'');
  $('#content').querySelectorAll('.sub-poster img').forEach(img=>img.addEventListener('error',()=>{
    const s=list.find(x=>x.id===img.closest('.sub-card').dataset.subId);const next=Number(img.dataset.poster)+1;
    if(s?.posters?.[next]){img.dataset.poster=next;img.removeAttribute('srcset');img.removeAttribute('sizes');img.src=s.posters[next];return;}
    img.closest('.sub-card').classList.remove('has-poster');img.parentElement.remove();
  }));
  $('#new-sub').onclick=()=>editSubscription();$('#check-subs').onclick=e=>run(async()=>{showCheck(await api('/subscriptions/check','POST',{}));await subscriptions();},e.target);
  $('#content').querySelectorAll('[data-edit]').forEach(b=>b.onclick=()=>editSubscription(list.find(x=>x.id===b.dataset.edit)));
  $('#content').querySelectorAll('[data-check]').forEach(b=>b.onclick=()=>run(async()=>{showCheck(await api('/subscriptions/check','POST',{id:b.dataset.check}));await subscriptions();},b));
  $('#content').querySelectorAll('[data-redownload]').forEach(b=>b.onclick=()=>run(async()=>{
    if(!confirm('重新提交此订阅源当前全部匹配资源？将忽略首次跳过和已提交历史，仍遵守包含/排除条件。可能产生重复任务；不会删除或强制覆盖现有文件。'))return;
    showCheck(await api('/subscriptions/'+encodeURIComponent(b.dataset.redownload)+'/redownload','POST'));
    await subscriptions();
  },b));
  $('#content').querySelectorAll('[data-toggle]').forEach(b=>b.onclick=()=>run(async()=>{const s=list.find(x=>x.id===b.dataset.toggle);await api('/subscriptions','POST',{...s,enabled:!s.enabled});await subscriptions();},b));
  $('#content').querySelectorAll('[data-delete]').forEach(b=>b.onclick=()=>deleteSubscription(list.find(x=>x.id===b.dataset.delete)));
  $('#content').querySelectorAll('[data-history]').forEach(b=>b.onclick=()=>{const s=list.find(x=>x.id===b.dataset.history);modal(s.name+' · 订阅历史',s.history.length?s.history.slice().reverse().map(h=>'<div class="file-row"><span>'+esc(h.title)+'<br><small class="muted">'+time(h.time)+' · '+(h.skipped?'首次检查跳过（未下载）':'已提交下载')+'</small></span></div>').join(''):empty('暂无记录','等待下一次订阅检查。','◉'));});
  const closeMenus=event=>{
    if(event.type==='keydown'&&event.key!=='Escape')return;
    const current=event.target.closest('.sub-more');
    document.querySelectorAll('.sub-more[open]').forEach(menu=>{
      if(event.type==='click'&&menu===current&&!event.target.closest('.sub-menu button'))return;
      menu.open=false;
      if(event.type==='keydown')menu.querySelector('summary').focus();
    });
  };
  document.addEventListener('click',closeMenus);document.addEventListener('keydown',closeMenus);
  removeMenuListeners=()=>{document.removeEventListener('click',closeMenus);document.removeEventListener('keydown',closeMenus);};
}

// Files are only listed for the local node: the server cannot reach a remote node's disk.
function deleteSubscription(s){
  const local=s.nodeId==='local';const path='/subscriptions/'+encodeURIComponent(s.id);
  const node=state.config.nodes.find(n=>n.id===s.nodeId)?.name||s.nodeId;
  modal('删除订阅','<form id="delete-sub-form" class="stack"><p>确定删除订阅「<b>'+esc(s.name)+'</b>」吗？删除后不再检查更新，订阅历史一并移除。</p>'+
    (local?'<div class="delete-files"><label class="check"><input type="checkbox" name="deleteFiles" disabled>同时删除本机已下载的文件</label><p class="hint" id="delete-files-summary" role="status" aria-live="polite">正在查找此订阅下载的文件…</p><div class="delete-file-list" id="delete-file-list" hidden></div></div><p class="hint">只删除此订阅提交的下载任务中的文件，以及媒体库记录为此订阅下载的视频和同名字幕、NFO，其他订阅放在同一目录的文件不受影响。未完成的任务会先停止并从下载列表移除。删除的文件无法恢复。</p>'
      :'<p class="hint">已下载的任务和文件会保留。此订阅下载到远程节点「'+esc(node)+'」，无法从这里删除那里的文件。</p>')+
    '<div class="form-actions"><button type="button" id="cancel-delete-sub">取消</button><button type="submit" class="primary danger-solid">删除订阅</button></div></form>');
  const form=$('#delete-sub-form');const submit=form.querySelector('[type=submit]');
  $('#cancel-delete-sub').onclick=closeModal;
  if(local){
    const box=form.elements.deleteFiles;const summary=$('#delete-files-summary');const files=$('#delete-file-list');
    box.onchange=()=>{submit.textContent=box.checked?'删除订阅和文件':'删除订阅';};
    api(path+'/files').then(r=>{
      if(!form.isConnected)return;
      if(!r.files.length){summary.textContent='没有找到此订阅在本机下载的文件。';return;}
      box.disabled=false;
      summary.textContent='共 '+r.files.length+' 个文件，'+bytes(r.totalSize)+'。';
      files.hidden=false;
      files.innerHTML=r.files.slice(0,200).map(f=>'<div><span title="'+esc(f.path)+'">'+esc(f.path)+'</span><small>'+bytes(f.size)+'</small></div>').join('')+(r.files.length>200?'<div class="muted">… 另有 '+(r.files.length-200)+' 个文件</div>':'');
    }).catch(error=>{if(form.isConnected)summary.textContent='无法查找已下载的文件：'+error.message;});
  }
  bindForm('#delete-sub-form',async data=>{
    const deleteFiles=local&&data.deleteFiles;
    const r=await api(path+(deleteFiles?'?deleteFiles=true':''),'DELETE');
    closeModal();
    if(!deleteFiles)toast('订阅已删除');
    else toast('已删除订阅和 '+r.deleted+' 个文件'+(r.failed.length?'；'+r.failed.length+' 个文件未能删除，可能正被占用：\n'+r.failed.slice(0,5).join('\n'):''),r.failed.length>0);
    await subscriptions();
  });
}

function filterField(label,name,value,regexName,enabled){
  return '<div class="filter-field"><label for="sub-'+name+'">'+esc(label)+'</label><div class="filter-input"><input id="sub-'+name+'" name="'+name+'" value="'+esc(value)+'"><button type="button" class="regex-toggle" data-regex="'+regexName+'" aria-label="'+esc(label)+'：使用正则表达式" title="使用正则表达式" aria-pressed="'+!!enabled+'"><span aria-hidden="true">.*</span></button></div></div>';
}
function regexOptions(form){
  return Object.fromEntries([...form.querySelectorAll('[data-regex]')].map(button=>[button.dataset.regex,button.getAttribute('aria-pressed')==='true']));
}

export function editSubscription(source={}){
  const s={name:'',url:'',nodeId:state.config.selectedNodeId,directory:'',namePath:'',season:0,filter:'',excludeFilter:'',isFilterRegex:false,autoDir:false,enabled:true,skipExisting:false,...source};
  modal(source.id?'编辑订阅':'添加订阅','<form id="sub-form"><div class="form-grid">'+field('订阅名称','name',s.name,'text','maxlength="120" placeholder="留空则根据订阅源自动生成"')+'<label>下载节点<select name="nodeId">'+nodeOptions(s.nodeId)+'</select></label><div class="full">'+field('RSS / Atom 地址','url',s.url,'url','required')+'</div>'+'<div class="full subscription-directory">'+directoryField('下载目录',s.directory)+'<div class="hint directory-path"><span data-final-directory></span><span data-ai-path-note hidden>（AI 作品名将在每条资源下载时确定）</span></div></div>'+field('作品目录名','namePath',s.namePath)+field('季度（0 = 不分季）','season',s.season,'number','min="0" max="999"')+'<div class="full form-grid">'+filterField('包含关键词（多个用 | 分隔）','filter',s.filter,'isFilterRegex',s.isFilterRegex)+filterField('排除关键词','excludeFilter',s.excludeFilter,'isExcludeFilterRegex',s.isExcludeFilterRegex??s.isFilterRegex)+'</div><div class="full stack">'+check('AI 按作品分目录', 'autoDir',s.autoDir)+check('启用自动检查','enabled',s.enabled)+(!source.id?check('仅追更：首次检查跳过已有资源，不下载','skipExisting',s.skipExisting):'')+'</div></div><div class="form-actions"><button type="button" id="preview-sub">预览匹配</button><button type="submit" class="primary">保存订阅</button></div></form>');
  bindDirectory($('#sub-form'),true);
  $('#sub-form').querySelectorAll('[data-regex]').forEach(button=>button.onclick=()=>button.setAttribute('aria-pressed',String(button.getAttribute('aria-pressed')!=='true')));
  async function preview(data,confirmSave=false){
    const form=$('#sub-form');
    const result=await api('/subscriptions/preview','POST',data);
    if(!form.isConnected)return false;
    return previewDialog('订阅匹配预览','<p class="hint">'+esc(result.title)+' · '+result.items.filter(x=>x.matches).length+' / '+result.items.length+' 条匹配</p><div class="file-list">'+(result.items.length?result.items.map(x=>'<div class="file-row"><span class="badge '+(x.matches?'':'paused')+'">'+(x.matches?'匹配':'忽略')+'</span><span>'+esc(x.item.title)+'</span></div>').join(''):empty('暂无资源','此订阅源还没有发布内容。'))+'</div>',confirmSave?'确认保存订阅':'');
  }
  $('#preview-sub').onclick=e=>run(async()=>{
    const form=$('#sub-form');
    await preview({url:form.elements.url.value,filter:form.elements.filter.value,excludeFilter:form.elements.excludeFilter.value,...regexOptions(form)});
  },e.target);
  bindForm('#sub-form',async(data,form)=>{
    const payload={...s,...data,...regexOptions(form)};
    if(!await preview(payload,true))return;
    const saved=await api('/subscriptions','POST',payload);
    rememberDirectory(data.nodeId,data.directory);closeModal();toast('订阅已保存');
    if(!source.id&&data.enabled)showCheck(await api('/subscriptions/check','POST',{id:saved.id}));
    if(state.page==='subscriptions')await subscriptions();
  });
}

function showCheck(result){
  toast('检查完成：提交 '+result.submitted+' 个任务，首次跳过 '+result.skipped+' 条');
  if(result.errors?.length)toast(result.errors.join('\n'),true);
}
