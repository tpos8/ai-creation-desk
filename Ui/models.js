'use strict';

const modelView={inventory:null,query:'',kind:'',source:'',sort:'size',request:0,deleting:false};
let modelToDelete=null;

function modelInventory(){return modelView.inventory||{sources:[],models:[]};}
function modelAttrs(model){return 'data-id="'+esc(model.id)+'"';}

function renderModelsPage(){
  $('#page').innerHTML='<div class="heading"><div><h1>本地模型</h1><p id="models-summary"></p></div><div class="heading-actions">'+
    cmd('modelsRefresh','刷新','refresh','quiet')+cmd('modelsFolders','管理目录','library')+'</div></div>'+
    '<section class="card" aria-label="本地模型列表"><div class="catalog-top">'+
    mediaSearch('models-query',modelView.query,'搜索模型文件名、类型或目录')+'</div>'+
    '<div class="list-meta model-toolbar"><span id="model-count" aria-live="polite"></span><div class="media-selects">'+
    '<select id="models-kind" aria-label="模型类型"></select><select id="models-source" aria-label="模型目录"></select>'+
    '<select id="models-sort" aria-label="模型排序"><option value="size">按大小</option><option value="name">按名称</option><option value="recent">最近修改</option></select>'+
    '</div></div><div class="models-list" id="models-list"></div></section>';
  $('#models-sort').value=modelView.sort;
  renderModelFilters();
  renderModelRows();
}
function renderModelFilters(){
  if(!$('#models-kind'))return;
  const inventory=modelInventory();
  const kinds=[...new Set(inventory.models.map(m=>m.kind))].sort((a,b)=>a.localeCompare(b,'zh-CN'));
  if(!kinds.includes(modelView.kind))modelView.kind='';
  if(!inventory.sources.some(s=>s.id===modelView.source))modelView.source='';
  $('#models-kind').innerHTML='<option value="">全部类型</option>'+kinds.map(k=>'<option value="'+esc(k)+'">'+esc(k)+'</option>').join('');
  $('#models-kind').value=modelView.kind;
  $('#models-source').innerHTML='<option value="">全部目录</option>'+inventory.sources.map(s=>'<option value="'+esc(s.id)+'">'+esc(s.label)+'</option>').join('');
  $('#models-source').value=modelView.source;
}
function renderModelRows(){
  if(!$('#models-list'))return;
  const inventory=modelInventory();
  const query=modelView.query.trim().toLowerCase();
  const matched=inventory.models.filter(m=>(!modelView.kind||m.kind===modelView.kind)&&
    (!modelView.source||m.sourceId===modelView.source)&&(!query||[m.name,m.kind,m.path,m.source].join(' ').toLowerCase().includes(query)));
  matched.sort((a,b)=>modelView.sort==='size'?b.bytes-a.bytes:modelView.sort==='recent'?
    new Date(b.modified)-new Date(a.modified):a.name.localeCompare(b.name,'zh-CN'));
  $('#models-summary').textContent=modelView.inventory?
    inventory.models.length.toLocaleString('zh-CN')+' 个模型文件 · '+mediaSize(inventory.models.reduce((bytes,m)=>bytes+m.bytes,0))+
      ' · '+inventory.sources.length+' 个目录':'正在读取本机模型目录';
  $('#model-count').textContent=modelView.inventory?matched.length.toLocaleString('zh-CN')+' 个结果':'正在读取…';
  $('#models-list').innerHTML=matched.map(m=>
    '<div class="model-row"><div class="model-name">'+glyph('layers')+'<span class="row-copy"><strong title="'+esc(m.name)+'">'+esc(m.name)+
    '</strong><small title="'+esc(m.path)+'">'+esc(m.path)+'</small></span></div><span class="pill">'+esc(m.kind)+
    '</span><span class="model-size">'+mediaSize(m.bytes)+'</span><div class="model-actions">'+
    cmd('modelsReveal','定位','library','quiet small',modelAttrs(m))+cmd('modelsDelete','删除','','small model-delete',modelAttrs(m))+
    '</div></div>').join('')||empty('layers',modelView.inventory?'没有匹配的模型':'正在读取…','可以清除筛选，或添加模型目录。');
}
async function loadModels(refresh=false){
  const request=++modelView.request;
  const result=await rpc('modelList',{refresh});
  if(request!==modelView.request)return;
  modelView.inventory=result;
  renderModelFilters();
  renderModelRows();
}
function renderModelFolders(){
  const dialog=$('#model-folders');
  dialog.innerHTML='<div class="media-dialog-head"><div><h2>模型目录</h2><p class="muted">模型文件按所属目录建立索引。</p></div>'+
    cmd('modelsCloseFolders','关闭','x','quiet small')+'</div><div class="media-directory-list">'+
    modelInventory().sources.map(s=>'<div class="source-row">'+glyph('library')+'<div class="row-copy"><strong>'+esc(s.label)+'</strong><small>'+
      esc(s.path)+'</small></div>'+(s.added?cmd('modelsRemoveFolder','取消索引','','quiet small','data-id="'+esc(s.id)+'"'):
        '<span class="pill">自动索引</span>')+'</div>').join('')+'</div>'+
    '<div class="dialog-actions">'+cmd('modelsAddFolder','添加目录','plus','primary')+'</div>';
}
function openModelDelete(id){
  const m=modelInventory().models.find(x=>x.id===id);
  if(!m)return;
  modelToDelete=m;
  const dialog=$('#model-delete-confirm');
  dialog.innerHTML='<h2 id="model-delete-heading">确认删除模型？</h2>'+
    '<p>所选文件将移入 Windows 回收站。依赖它的工作流再次加载时可能需要恢复或更换模型。</p>'+
    '<div class="model-delete-file"><strong>'+esc(m.name)+'</strong><span>'+esc(m.kind)+' · '+mediaSize(m.bytes)+'</span>'+
    '<small>'+esc(m.path)+'</small></div><p class="danger" id="model-delete-error" role="alert" hidden></p><div class="dialog-actions">'+
    cmd('modelsCancelDelete','取消','','','autofocus')+cmd('modelsConfirmDelete','确认删除','','model-delete-primary')+'</div>';
  dialog.showModal();
  dialog.querySelector('[data-action=modelsCancelDelete]').focus();
}
async function confirmModelDelete(){
  const entry=modelToDelete;
  if(!entry||modelView.deleting)return;
  const dialog=$('#model-delete-confirm');
  modelView.deleting=true;
  dialog.querySelectorAll('button').forEach(button=>button.disabled=true);
  $('#model-delete-error').hidden=true;
  try{
    await rpc('modelRecycle',{id:entry.id,revision:entry.revision});
    modelView.request++;
    modelView.inventory.models=modelView.inventory.models.filter(m=>m.id!==entry.id);
    renderModelFilters();
    renderModelRows();
    dialog.close();
    toast('模型已移入回收站');
  }catch(err){
    const warning=$('#model-delete-error');
    warning.textContent=err.message;
    warning.hidden=false;
  }finally{
    modelView.deleting=false;
    dialog.querySelectorAll('button').forEach(button=>button.disabled=false);
  }
}
$('#model-delete-confirm').addEventListener('cancel',e=>{if(modelView.deleting)e.preventDefault();});
$('#model-delete-confirm').addEventListener('close',()=>{modelToDelete=null;});
document.addEventListener('input',e=>{
  if(e.target.id==='models-query'){modelView.query=e.target.value;renderModelRows();}
});
document.addEventListener('change',e=>{
  const filter={'models-kind':'kind','models-source':'source','models-sort':'sort'}[e.target.id];
  if(filter){modelView[filter]=e.target.value;renderModelRows();}
});
document.addEventListener('click',async e=>{
  const button=e.target.closest('[data-action^=models]');
  if(!button)return;
  const {action,id}=button.dataset;
  try{
    switch(action){
      case 'modelsRefresh': await loadModels(true);toast('已刷新本地模型');break;
      case 'modelsFolders': renderModelFolders();$('#model-folders').showModal();break;
      case 'modelsCloseFolders': $('#model-folders').close();break;
      case 'modelsAddFolder':
        if(await rpc('modelAddFolder')){await loadModels(true);renderModelFolders();toast('模型目录已加入索引');}
        break;
      case 'modelsRemoveFolder':
        await rpc('modelRemoveFolder',{id});await loadModels(true);renderModelFolders();break;
      case 'modelsReveal': await rpc('modelReveal',{id});break;
      case 'modelsDelete': openModelDelete(id);break;
      case 'modelsCancelDelete': $('#model-delete-confirm').close();break;
      case 'modelsConfirmDelete': await confirmModelDelete();break;
    }
  }catch(err){failure(err);}
});
