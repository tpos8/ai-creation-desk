'use strict';
const paths = {
  library:'M3 6l2-2h5l2 2h7a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M3 10h18',
  layers:'M12 3l9 5-9 5-9-5 9-5z M3 12l9 5 9-5 M3 16l9 5 9-5',
  star:'M12 3l2.8 5.6 6.2.9-4.5 4.4 1.1 6.2-5.6-2.9-5.6 2.9 1.1-6.2L3 9.5l6.2-.9z',
  runs:'M3 5h18v14H3z M6 9l3 3-3 3 M11 15h6',
  settings:'M4 7h16 M4 17h16 M8 4v6 M16 14v6',
  plus:'M12 5v14 M5 12h14', search:'M15.7 15.7l4.3 4.3 M17 11a6 6 0 1 1-12 0 6 6 0 0 1 12 0',
  refresh:'M20 11a8 8 0 1 0-2.5 6 M20 5v6h-6',
  video:'M3 6h14v12H3z M17 10l4-3v10l-4-3',
  image:'M3 4h18v16H3z M3 17l5-5 3 3 4-5 6 7 M8 8h.01',
  audio:'M9 18V6l11-2v12 M9 18a2.6 2 0 1 1-5.2 0 2.6 2 0 0 1 5.2 0 M20 16a2.6 2 0 1 1-5.2 0 2.6 2 0 0 1 5.2 0',
  run:'M7 4l13 8-13 8z', media:'M4 5h16v14H4z M7 14l3-3 3 3 3-4 4 6',
  text:'M5 6h14 M5 11h14 M5 16h8', file:'M6 3h8l4 4v14H6z M14 3v5h5',
  window:'M3 5h18v14H3z M3 9h18 M9 9v10', link:'M10 13l4-4 M8 15l-2 2a3 3 0 0 1-4-4l4-4a3 3 0 0 1 4 0 M14 9l2-2a3 3 0 0 1 4 4l-4 4a3 3 0 0 1-4 0',
  check:'M5 12l5 5L20 7', x:'M6 6l12 12 M18 6L6 18'
};
const ico = k => '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path d="'+(paths[k]||paths.layers)+'"/></svg>';
const esc = (x='') => String(x ?? '').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const $ = q => document.querySelector(q);
const native = window.chrome?.webview;
const waits = new Map();
let seq=0;
if(native) native.addEventListener('message',e=>{
  const p=waits.get(e.data.id);
  if(!p)return;
  waits.delete(e.data.id);
  window.clearTimeout(p.timer);
  if(e.data.error)p.reject(Error(e.data.error));else p.resolve(e.data.value);
});
function rpc(method,args={}){
  if(!native)return Promise.reject(Error('请在 AI 创作台桌面程序中打开。'));
  const id=String(++seq);
  return new Promise((resolve,reject)=>{
    const timer=setTimeout(()=>{waits.delete(id);reject(Error('操作超时，请重试。'));},95000);
    waits.set(id,{resolve,reject,timer});
    native.postMessage({id,method,args});
  });
}
const state={page:'library',workflows:[],sources:[],favorites:[],query:'',filter:'',sort:'recent',selected:null,detail:null,
  drafts:new Map(),loading:false,posting:false,engine:null,mcp:null,jobs:[],activeJob:null,jobKey:'',browse:false,busy:false,boot:true,
  outputDirectory:null,detecting:false,detection:null};
const categories=[['','全部'],['video','视频'],['image','图片'],['audio','音频'],['other','其他']];
const buttons=[['library','library','工作流库'],['favorites','star','收藏'],['jobs','runs','运行记录'],['outputs','video','生成产物'],['assets','media','素材库'],['models','layers','本地模型'],['settings','settings','连接与 MCP']];
const statuses={queued:'排队中',running:'运行中',success:'已完成',error:'失败',cancelled:'已取消',offline:'引擎离线',unknown:'暂无记录'};
function pill(k){return '<span class="pill '+esc(k)+'">'+esc(statuses[k]||k)+'</span>';}
function glyph(category){return '<span class="tileicon '+esc(category)+'">'+ico(category)+'</span>';}
function cmd(action,label,icon='',css='',attrs=''){return '<button type="button" class="button '+css+'" data-action="'+action+'" '+attrs+'>'+(icon?ico(icon):'')+esc(label)+'</button>';}
function empty(icon,title,copy=''){return '<div class="empty"><span class="tileicon">'+ico(icon)+'</span><strong>'+esc(title)+'</strong><p>'+esc(copy)+'</p></div>';}
function time(date){return date?new Intl.DateTimeFormat('zh-CN',{month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hour12:false}).format(new Date(date)):'';}
function toast(message,bad=false){
  const t=$('#toast');t.className='toast'+(bad?' bad':'');t.textContent=message;t.hidden=false;
  window.clearTimeout(toast.timer);toast.timer=setTimeout(()=>{t.hidden=true;},bad?8500:2750);
}
const failure=e=>toast(e.message||String(e),true);
function renderNav(){
  $('#nav').innerHTML=buttons.map(([key,icon,label])=>'<button type="button" data-action="page" data-id="'+key+'" class="nav '+(state.page===key?'active':'')+'" '+(state.page===key?'aria-current="page"':'')+' aria-label="'+label+'">'+ico(icon)+'<span>'+label+'</span>'+
    (key==='library'||key==='favorites'?'<span>'+ (key==='library'?state.workflows.length:state.favorites.length)+'</span>':
      key==='jobs'?'<span class="job-badge" hidden></span>':'')+'</button>').join('');
  renderJobBadge();
  $('#crumb').textContent=buttons.find(x=>x[0]===state.page)[2];
}
function renderSystem(){
  const engine=state.engine;
  const on=engine?.online;
  $('#engine-status').innerHTML='<span class="dot '+(on?'on':engine?'warn':'')+'"></span>'+esc(on?'ComfyUI 已连接':engine?'ComfyUI 离线':'检查连接中');
  $('#rail-dot').className='dot '+(on?'on':engine?'warn':'');
  $('#rail-host').textContent=on?'v'+(engine.version||'—')+' · '+new URL(engine.server).port:engine?.server||'正在检查连接';
  $('#rail-queue').textContent=on?(engine.running+' 运行 · '+engine.pending+' 等待'):'';
}
function listLayout(){
  const favorite=state.page==='favorites';
  $('#page').innerHTML='<div class="heading"><div><h1>'+ (favorite?'收藏':'工作流库')+'</h1><p id="library-count"></p></div><div class="heading-actions">'+cmd('refresh','刷新','refresh','quiet')+cmd('addSource','添加目录','library')+'</div></div>'+
    '<div class="workspace"><section class="card catalog" aria-label="工作流列表"><div class="catalog-top"><label class="searchbar">'+ico('search')+'<input id="search" type="search" autocomplete="off" aria-label="搜索工作流" placeholder="搜索名称、来源…" value="'+esc(state.query)+'"><span class="keys">Ctrl K</span></label><div class="filters" id="filters"></div></div>'+
    '<div class="list-meta"><span id="results-count"></span><select id="sort" aria-label="排序"><option value="recent">最近修改</option><option value="name">名称排序</option></select></div><div class="workflow-list" id="catalog-rows"></div></section>'+
    '<section class="card inspector" id="inspector" aria-label="工作流参数"></section></div>';
  $('#sort').value=state.sort;
  renderRows();renderInspector();
}
function listed(){
  const q=state.query.toLowerCase().trim();
  return state.workflows.filter(w=>(state.page!=='favorites'||state.favorites.includes(w.id))&&(!state.filter||w.category===state.filter)&&
    (!q||[w.name,w.source,w.relative].join(' ').toLowerCase().includes(q)))
    .sort((a,b)=>state.sort==='name'?a.name.localeCompare(b.name,'zh-CN'):new Date(b.updated)-new Date(a.updated));
}
function workflowNameButton(workflow){
  const label='重命名 '+esc(workflow.name);
  return '<button type="button" class="workflow-name" data-action="workflowName" data-id="'+esc(workflow.id)+
    '" title="'+label+'" aria-label="'+label+'">'+esc(workflow.name)+'</button>';
}
function renderRows(){
  if(!$('#catalog-rows'))return;
  $('#library-count').textContent=state.boot?'正在读取本机工作流':state.page==='favorites'?state.favorites.length+' 个收藏':state.workflows.length+' 个工作流 · '+state.sources.length+' 个来源';
  $('#filters').innerHTML=categories.map(([id,label])=>'<button type="button" class="filter" data-action="filter" data-id="'+id+'" aria-pressed="'+(state.filter===id)+'">'+label+'</button>').join('');
  const list=listed();const area=$('#catalog-rows');const y=area.scrollTop;
  $('#results-count').textContent=list.length+' 个结果';
  area.innerHTML=list.map(w=>{
    const starred=state.favorites.includes(w.id);
    const selected=state.selected===w.id;
    return '<div class="workflow-row '+(selected?'selected':'')+'" data-action="select" data-id="'+w.id+'" title="'+esc(w.path)+'">'+
      '<button type="button" class="workflow-select" aria-label="查看 '+esc(w.name)+' 的参数" aria-pressed="'+selected+'">'+glyph(w.category)+'</button>'+
      '<div class="row-copy">'+workflowNameButton(w)+'<small>'+esc(w.source)+'</small></div><span class="filetype">'+(w.kind==='api'?'API':'画布')+'</span>'+
      '<button type="button" class="flat '+(starred?'starred':'')+'" aria-label="'+(starred?'移除收藏':'收藏工作流')+'" data-action="favorite" data-id="'+w.id+'">'+ico('star')+'</button></div>';
  }).join('')||empty('search',state.boot?'正在读取…':'暂无匹配工作流',state.query?'试试更短的关键词或清除筛选。':'添加一个目录，或导入工作流 JSON。');
  area.scrollTop=y;
}
function field(p){
  const draft=state.drafts.get(state.selected)||{};
  const value=Object.hasOwn(draft,p.key)?draft[p.key]:p.value;
  const label=p.kind==='media'&&p.group!==p.classType&&!/^load (image|audio|video)$/i.test(p.group)?p.group:p.label;
  const data=' data-key="'+esc(p.key)+'" data-kind="'+p.kind+'" aria-label="'+esc(label)+'" ';
  const wide=['textarea','media','select','text'].includes(p.kind);
  let widget='';
  if(p.kind==='bool')widget='<input type="checkbox" '+data+(value?' checked':'')+'>';
  else if(p.kind==='textarea')widget='<textarea '+data+' spellcheck="false">'+esc(value)+'</textarea>';
  else if(p.kind==='select'){
    const opts=Array.from(new Set([String(value??''),...p.options])).filter(Boolean);
    widget='<select '+data+'>'+opts.map(o=>'<option '+(o===String(value??'')?'selected ':'')+'value="'+esc(o)+'">'+esc(o)+'</option>').join('')+'</select>';
  } else if(p.kind==='media'){
    widget='<div class="input-row"><input type="text" '+data+' value="'+esc(value)+'" placeholder="输入目录相对文件名">'+cmd('upload','选文件','','small','data-key="'+esc(p.key)+'"')+cmd('mediaPicker','素材库','media','small','data-key="'+esc(p.key)+'"')+'</div>';
  } else {
    widget='<input '+data+' type="'+(p.kind==='float'?'number':'text')+'" '+(p.kind==='int'?'inputmode="numeric" ':'')+
      (p.kind==='float'?'step="any" ':'')+'value="'+esc(value)+'">';
  }
  return '<label class="field '+(wide?'wide':'')+'" title="'+esc(p.hint||p.group+' · '+p.name)+'"><span class="name">'+esc(label)+'<small>#'+esc(p.node)+'</small></span>'+widget+'</label>';
}
function fieldGroup(list,head,icon){
  return list.length?'<div class="section-label">'+ico(icon)+esc(head)+'</div><div class="fieldgrid">'+list.map(field).join('')+'</div>':'';
}
function renderInspector(){
  const c=$('#inspector');if(!c)return;
  const w=state.workflows.find(w=>w.id===state.selected);
  if(!w){c.innerHTML=empty('layers','选择一个工作流','打开后可填写输入、保存参数预设，并提交给 ComfyUI。');return;}
  const d=state.detail;
  let content='';
  if(state.loading)content='<div class="notice" role="status">正在解析画布与节点参数…</div>';
  else if(d?.error)content='<div class="danger" role="alert">'+esc(d.error)+'</div>';
  else if(d){
    const fields=d.parameters;
    const assets=fields.filter(p=>p.kind==='media');
    const prompts=fields.filter(p=>p.primary&&p.kind!=='media'&&['textarea','text'].includes(p.kind));
    const common=fields.filter(p=>p.primary&&!assets.includes(p)&&!prompts.includes(p));
    const more=fields.filter(p=>!p.primary);
    const names=Object.keys(d.presets);
    const preset='<div class="preset-row"><select id="preset-select" class="flat-input" aria-label="参数预设"><option value="">选择预设</option>'+
      names.map(n=>'<option value="'+esc(n)+'">'+esc(n)+'</option>').join('')+'</select>'+cmd('savePreset','保存预设','','small')+cmd('resetParams','恢复默认','','small quiet')+'</div>';
    const warning=d.missingNodes.length?'<div class="warning" role="status">当前实例缺少节点\n'+esc(d.missingNodes.join('、'))+'</div>':'';
    content=warning+preset+fieldGroup(assets,'输入素材','media')+fieldGroup(prompts,'提示词','text')+fieldGroup(common,'生成参数','settings')+
      (more.length?'<details class="advanced" '+(state.browse?'open':'')+'><summary>高级参数 · '+more.length+' 项</summary><div class="fieldgrid">'+more.map(field).join('')+'</div></details>':'')+
      (!fields.length?'<p class="notice">此工作流使用画布内的默认参数。</p>':'')+runOutputControls();
  }
  const available=(!state.loading && d && !d.error && !d.missingNodes.length && state.engine?.online && !state.posting);
  const map=(state.drafts.get(w.id)||{});
  c.innerHTML='<div class="inspector-head"><div class="identity">'+glyph(w.category)+'<h2>'+workflowNameButton(w)+'</h2></div><p title="'+esc(w.path)+'">'+esc(w.relative)+' · '+w.nodes+' 节点</p>'+
    '<div class="detail-actions">'+cmd('canvas','原生画布','window','small')+cmd('reveal','源文件','library','small quiet')+
    cmd('workflowName','修改名称','text','small quiet')+'</div></div>'+
    '<div class="form-scroll">'+content+'</div><div class="inspector-foot"><small id="changes">'+(Object.keys(map).length?Object.keys(map).length+' 项已调整':'使用工作流默认参数')+'</small>'+
    cmd('run',state.posting?'正在提交…':'运行工作流','run','primary',available?'':'disabled')+'</div>';
  c.querySelector('details')?.addEventListener('toggle',e=>state.browse=e.target.open);
}
function renderSettings(){
  const eng=state.engine; const mcp=state.mcp;
  const dirs=state.sources.map(x=>'<div class="source-row">'+glyph('other')+'<div class="row-copy"><strong>'+esc(x.label)+'</strong><small>'+esc(x.path)+'</small></div>'+cmd('removeSource','取消索引','','small quiet','data-path="'+esc(x.path)+'"')+'</div>').join('');
  $('#page').innerHTML='<div class="heading"><div><h1>连接与 MCP</h1><p>管理本机引擎、工作流目录和 MCP 客户端连接</p></div></div><div class="settings">'+
    '<section class="card"><div class="block-head"><h2>ComfyUI 引擎</h2>'+pill(eng?.online?'success':'offline')+'</div><div class="settings-body"><form class="connection-form" id="server-form"><input class="flat-input" id="server-url" type="url" required aria-label="本机 ComfyUI 地址" value="'+esc(state.server||eng?.server||'http://127.0.0.1:8188')+'"><button type="submit" class="button primary">保存连接</button></form><p id="settings-engine">'+esc(eng?.online?[eng.version,eng.device].filter(Boolean).join(' · '):'请输入本机实例地址，然后检查连接。')+'</p><div class="service-actions">'+cmd('health','检查连接','refresh')+cmd('backend','启动 ComfyUI','run')+'</div></div></section>'+
    '<section class="card" id="discovery-card"></section>'+outputSettings()+'<section class="card"><div class="block-head"><h2>工作流来源</h2>'+cmd('addSource','添加目录','plus','small')+'</div><div class="settings-body">'+(dirs||'<p>添加保存工作流的目录。</p>')+'</div></section>'+
    '<section class="card"><div class="block-head"><h2>MCP 接口</h2><span class="pill '+(mcp?.ready?'success':'')+'">'+(mcp?.ready?'服务可用':'正在检查')+'</span></div><div class="settings-body"><code class="code">'+esc(mcp?.url||'http://127.0.0.1:8765/mcp')+'</code><p>Streamable HTTP · 工作台运行时可用。配置包含本机访问令牌。</p>'+(mcp?.error?'<div class="danger">'+esc(mcp.error)+'</div>':'')+cmd('mcpConfig','复制 MCP 连接配置','link')+'</div></section></div>';
  renderDiscovery();
}
function renderDiscovery(){
  const card=$('#discovery-card');
  if(!card)return;
  const d=state.detection;
  const summary=state.detecting?'正在识别本机 ComfyUI 安装和素材目录…':d?
    d.installations+' 个安装 · '+d.workflowFolders+' 个工作流目录 · '+d.modelFolders+' 个模型目录 · '+
    (d.inputFolders+d.outputFolders)+' 个素材和产物目录':'识别本机 ComfyUI 安装及其相关目录。';
  const other=d?.engines?.filter(x=>x.server!==state.server)||[];
  card.innerHTML='<div class="block-head"><h2>本机自动识别</h2>'+
    cmd('discoverLocal','重新识别','refresh','small',state.detecting?'disabled':'')+'</div><div class="settings-body"><p role="status">'+
    esc(summary)+'</p>'+(other.length?'<div class="service-actions">'+other.map(x=>
      cmd('useDiscoveredEngine','连接 '+x.server,'link','small','data-id="'+esc(x.server)+'"')).join('')+'</div>':'')+
    (d?.limited?'<p>已完成常见目录搜索，更深的自定义目录可以手动添加。</p>':'')+'</div>';
}
async function discoverLocal(refresh=false){
  if(state.detecting)return;
  state.detecting=true;renderDiscovery();
  try{
    state.detection=await rpc('discoverLocal',{refresh});
    await syncList();
    if(isMediaPage())await loadMedia(undefined,true);
    if(state.page==='models')await loadModels(true);
    if((state.page==='library'||state.page==='favorites')&&state.selected&&!state.detail&&!state.loading)
      await select(state.selected,true);
    await syncHealth();
    if(refresh)toast('本机目录已重新识别');
  }finally{state.detecting=false;renderDiscovery();}
}
function renderPage(){renderNav();renderSystem();if(isMediaPage())renderMediaPage();else if(state.page==='jobs')renderRuns();else if(state.page==='models')renderModelsPage();else if(state.page==='settings')renderSettings();else listLayout();}
async function syncList(refresh=false){
  const info=await rpc(refresh?'refresh':'list');
  Object.assign(state,info);state.boot=false;
  if(!state.selected||!state.workflows.some(x=>x.id===state.selected)){
    const preferred=state.workflows.find(w=>w.originalName?.includes('真人带货'));
    state.selected=(preferred||state.workflows[0])?.id||null;
    state.detail=null;
  }
  renderPage();
}
async function select(id,force=false){
  if(!id)return;
  if(!force&&state.selected===id&&(state.detail||state.loading))return;
  state.selected=id;state.detail=null;state.loading=true;state.browse=false;
  renderRows();renderInspector();
  const selected=id;
  try {
    const detail=await rpc('details',{id});
    if(state.selected===selected){state.detail=detail;}
  } catch(e){
    if(state.selected===selected)state.detail={error:e.message};
  } finally {
    if(state.selected===selected){state.loading=false;renderInspector();}
  }
}
async function syncHealth(redraw=false){
  const old=state.engine?.online;
  const result=await rpc('health');
  state.engine=result.engine;state.mcp=result.mcp;
  renderSystem();
  if(state.page==='settings' && redraw)renderSettings();
  if(old!==state.engine?.online && state.page==='library' && state.selected){
    if(state.engine.online&&state.detail?.error)await select(state.selected,true);
    else if(!state.loading)renderInspector();
  }
}
function formDraft(){if(!state.drafts.has(state.selected))state.drafts.set(state.selected,{});return state.drafts.get(state.selected);}
function openWorkflowName(id=state.selected){
  const workflow=state.workflows.find(w=>w.id===id);
  if(!workflow)return;
  const dialog=$('#workflow-rename');
  dialog.dataset.id=workflow.id;
  $('#workflow-original-name').textContent=workflow.relative;
  const input=$('#workflow-name');
  input.value=workflow.name;
  dialog.showModal();
  input.focus();input.select();
}
async function saveWorkflowName(name){
  const dialog=$('#workflow-rename');
  const saved=await rpc('renameWorkflow',{id:dialog.dataset.id,name});
  state.workflows=state.workflows.map(w=>w.id===saved.id?saved:w);
  if(state.detail?.workflow?.id===saved.id)state.detail.workflow=saved;
  dialog.close();
  renderRows();renderInspector();
  toast(name?'已保存工作流名称':'已恢复默认名称');
}
function edit(el){
  const key=el.dataset.key;
  if(!key||!state.selected)return;
  const k=el.dataset.kind;
  let val=el.value;
  if(k==='bool')val=el.checked;
  if(k==='float'&&val!=='')val=Number(val);
  const f=state.detail?.parameters?.find(p=>p.key===key);
  const obj=formDraft();
  if(f && String(val)===String(f.value??''))delete obj[key];else obj[key]=val;
  if($('#changes'))$('#changes').textContent=Object.keys(obj).length?Object.keys(obj).length+' 项已调整':'使用工作流默认参数';
}
document.addEventListener('input',e=>{
  if(e.target.id==='search'){state.query=e.target.value;renderRows();}
  else if(e.target.dataset.key)edit(e.target);
});
document.addEventListener('change',e=>{
  if(e.target.id==='sort'){state.sort=e.target.value;renderRows();}
  if(e.target.id==='preset-select'&&e.target.value){
    const name=e.target.value;
    state.drafts.set(state.selected,{...state.detail.presets[name]});
    renderInspector();$('#preset-select').value=name;toast('已载入预设 '+name);
  } else if(e.target.dataset.key)edit(e.target);
});
document.addEventListener('keydown',e=>{
  if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='k'){
    e.preventDefault();
    if(state.page==='models'&&!document.querySelector('dialog[open]')){
      $('#models-query')?.focus();$('#models-query')?.select();return;
    }
    if($('#media-picker').open||isMediaPage()){
      const search=$('#media-picker').open?$('#media-picker-query'):$('#media-query');
      search?.focus();search?.select();return;
    }
    if(!$('#search')){state.page='library';renderPage();}
    $('#search')?.focus();$('#search')?.select();
  }
});
document.addEventListener('submit',async e=>{
  e.preventDefault();
  try{
    if(e.target.id==='preset-form'){
      const name=$('#preset-name').value.trim();
      state.detail.presets=await rpc('preset',{id:state.selected,name,values:formDraft()});
      $('#preset-dialog').close();renderInspector();toast('参数预设已保存');
    } else if(e.target.id==='workflow-name-form'){
      const name=$('#workflow-name').value.trim();
      if(name)await saveWorkflowName(name);
    } else if(e.target.id==='server-form'){
      state.server=await rpc('saveServer',{url:$('#server-url').value});
      state.detail=null;await syncHealth(true);toast('已更新本机连接');
    }
  }catch(err){failure(err);}
});
document.addEventListener('click',async e=>{
  const b=e.target.closest('[data-action]');if(!b)return;
  const a=b.dataset.action,id=b.dataset.id;
  try{
    if(a==='page'||a==='settings'){
      state.page=a==='settings'?'settings':id;
      if(state.page==='favorites'){state.filter='';state.query='';}
      renderPage();
      if(state.page==='jobs')await syncJobs(true);else if(state.page==='settings')await syncHealth(false);
      else if(state.page==='models')await loadModels();
      else if(isMediaPage())await loadMedia();
      else if(!state.detail&&!state.loading)await select(state.selected,true);
    } else if(a==='filter'){state.filter=id;renderRows();}
    else if(a==='select')await select(id);
    else if(a==='favorite'){state.favorites=await rpc('favorite',{id});renderRows();renderNav();}
    else if(a==='refresh'){await syncList(true);await select(state.selected,true);toast('工作流库已刷新');}
    else if(a==='addSource'){if(await rpc('addSource')){await syncList();toast('目录已加入工作流库');if(!state.detail)await select(state.selected,true);}}
    else if(a==='removeSource'){await rpc('removeSource',{path:b.dataset.path});await syncList();toast('目录已从索引移除');}
    else if(a==='import'){
      const result=await rpc('import');
      if(result){
        state.page='library';state.filter='';state.query='';
        await syncList();
        if(result.added.length)await select(result.added[0].id,true);
        toast((result.added.length?'已导入 '+result.added.length+' 个工作流':'')+(result.errors.length?'\n'+result.errors.join('\n'):''),result.errors.length>0);
      }
    } else if(a==='canvas'||a==='reveal')await rpc(a,{id:state.selected});
    else if(a==='workflowName')openWorkflowName(id);
    else if(a==='closeWorkflowName')$('#workflow-rename').close();
    else if(a==='restoreWorkflowName')await saveWorkflowName('');
    else if(a==='upload'){
      const current=state.selected;const key=b.dataset.key;b.disabled=true;
      try{const file=await rpc('upload');if(file&&state.selected===current){formDraft()[key]=file.filename;renderInspector();toast('已上传 '+file.filename);}}
      finally{b.disabled=false;}
    } else if(a==='run'){
      const selected=state.selected, workflow=state.workflows.find(x=>x.id===selected);
      state.posting=true;renderInspector();
      try {
        const job=await rpc('run',{id:selected,values:formDraft(),outputDirectory:runFolders.get(selected)});
        runFolders.delete(selected);
        state.activeJob=job.id;state.page='jobs';state.jobs=[job,...state.jobs.filter(x=>x.id!==job.id)];
        state.posting=false;renderPage();toast('已提交给 ComfyUI');
        syncJobs().catch(failure);
      } catch(err){
        state.posting=false;renderInspector();
        enqueueJobFailure('工作流提交失败',workflow?.name||'',err.message);
      }
    } else if(a==='job'){state.activeJob=id;renderRuns(true);}
    else if(a==='refreshJobs')await syncJobs(true);
    else if(a==='cancel'){await rpc('cancel',{id});await syncJobs(true);toast('已取消排队任务');}
    else if(a==='stop'){await rpc('stop',{id});await syncJobs(true);toast('已向 ComfyUI 请求停止');}
    else if(a==='openResult')await rpc('openResult',{id,url:b.dataset.url});
    else if(a==='savePreset'){$('#preset-name').value='';$('#preset-dialog').showModal();}
    else if(a==='closePreset')$('#preset-dialog').close();
    else if(a==='resetParams'){state.drafts.delete(state.selected);renderInspector();}
    else if(a==='mcpConfig'){await rpc('mcpConfig');toast('已复制 Streamable HTTP 连接配置');}
    else if(a==='health'){await syncHealth(true);toast(state.engine.online?'ComfyUI 已连接':'ComfyUI 暂时离线',!state.engine.online);}
    else if(a==='discoverLocal')await discoverLocal(true);
    else if(a==='useDiscoveredEngine'){
      state.server=await rpc('saveServer',{url:id});state.detail=null;
      await syncHealth(true);toast('已切换本机 ComfyUI');
    }
    else if(a==='backend'){
      b.disabled=true;
      try{await rpc('backend');toast('ComfyUI 已启动或正在初始化');await syncHealth(true);} finally{b.disabled=false;}
    }
  } catch(err){failure(err);}
});
$('#import-icon').innerHTML=ico('plus');
renderPage();
(async()=>{
  setInterval(()=>syncJobs().catch(()=>{}),800);
  try{
    await syncList();
    const discovery=discoverLocal().catch(failure);
    await syncHealth();
    await select(state.selected,true);
    await discovery;
  }
  catch(e){failure(e);}
  let busy=false;
  setInterval(async()=>{
    if(busy)return;busy=true;
    try{await syncHealth();}
    catch{}finally{busy=false;}
  },4400);
})();
