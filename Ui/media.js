'use strict';

const mediaKinds=[['','全部'],['image','图片'],['video','视频'],['audio','音频']];
const mediaState=Object.fromEntries(['output','asset'].map(role=>[role,{
  role,query:'',kind:'',source:'',stars:false,sort:'recent',page:1,selected:'',data:null,request:0,timer:0
}]));
let mediaPicker;

function isMediaPage(){return state.page==='outputs'||state.page==='assets';}
function currentMedia(){return mediaState[state.page==='assets'?'asset':'output'];}
function mediaName(item){return item.details.title||item.name;}
function mediaKindName(kind){return mediaKinds.find(k=>k[0]===kind)?.[1]||kind;}
function mediaSize(n){
  if(n<1024) return n+' B';
  if(n<1048576) return (n/1024).toFixed(0)+' KB';
  if(n<1073741824) return (n/1048576).toFixed(1)+' MB';
  return (n/1073741824).toFixed(1)+' GB';
}
function mediaUrl(item,thumb=false){
  return (thumb?'/assetthumb/':'/asset/')+encodeURIComponent(item.id)+'?v='+encodeURIComponent(item.updated);
}
function mediaAttributes(item){return 'data-id="'+esc(item.id)+'"';}
function mediaThumb(item){
  return '<span class="media-thumb '+item.kind+'">'+ico(item.kind)+
    (item.kind==='audio'?'':'<img src="'+mediaUrl(item,true)+'" alt="" loading="lazy">')+
    '<span class="media-type">'+esc(mediaKindName(item.kind))+'</span></span>';
}
function mediaSearch(id,value,placeholder){
  return '<label class="searchbar media-search">'+ico('search')+'<input id="'+id+'" type="search" autocomplete="off" aria-label="'+placeholder+'" placeholder="'+placeholder+'" value="'+esc(value)+'"></label>';
}
function mediaFilters(active,action){
  return mediaKinds.map(([kind,label])=>'<button type="button" data-action="'+action+'" data-id="'+kind+'" class="filter" aria-pressed="'+(active===kind)+'">'+label+'</button>').join('');
}
function mediaPagination(data,action){
  if(!data||data.total<=data.pageSize)return '';
  const last=Math.ceil(data.total/data.pageSize);
  return cmd(action,'上一页','','quiet small','data-id="'+(data.page-1)+'" '+(data.page===1?'disabled':''))+
    '<span>'+data.page+' / '+last+'</span>'+
    cmd(action,'下一页','','quiet small','data-id="'+(data.page+1)+'" '+(data.page===last?'disabled':''));
}
function renderMediaPage(){
  const view=currentMedia(), asset=view.role==='asset';
  $('#page').innerHTML='<div class="heading"><div><h1>'+(asset?'素材库':'生成产物')+'</h1><p id="media-summary"></p></div>'+
    '<div class="heading-actions">'+cmd('mediaRefresh','刷新','refresh','quiet')+cmd('mediaSources','管理目录','library')+
    (asset?'':cmd('jobsOutputSettings','输出设置','settings'))+
    (asset?cmd('mediaImport','导入素材','plus','primary'):'')+'</div></div>'+
    '<div class="media-layout"><section class="card" aria-label="媒体列表"><div class="catalog-top">'+
    mediaSearch('media-query',view.query,'搜索文件名、标签或备注')+'<div class="filters" id="media-filters"></div></div>'+
    '<div class="list-meta media-list-meta"><span id="media-count" aria-live="polite"></span><div class="media-selects">'+
    '<select id="media-source" aria-label="媒体来源"></select><select id="media-sort" aria-label="媒体排序"><option value="recent">最近修改</option><option value="name">文件名称</option><option value="size">文件大小</option></select></div></div>'+
    '<div id="media-grid" class="media-grid"></div><nav class="media-pagination" id="media-pagination" aria-label="媒体分页"></nav></section>'+
    '<section class="card media-detail" id="media-detail" aria-label="媒体详情"></section></div>';
  $('#media-sort').value=view.sort;
  renderMediaGrid(view);
  renderMediaDetail(view);
}
function renderMediaGrid(view){
  if(!isMediaPage()||view!==currentMedia()||!$('#media-grid'))return;
  const data=view.data;
  $('#media-summary').textContent=data?data.all.toLocaleString('zh-CN')+' 项文件 · '+data.sources.length+' 个目录':'读取本机媒体目录';
  $('#media-count').textContent=data?data.total.toLocaleString('zh-CN')+' 项结果':'正在读取…';
  $('#media-filters').innerHTML=mediaFilters(view.kind,'mediaKind')+
    '<button type="button" class="filter" data-action="mediaStars" aria-pressed="'+view.stars+'">'+ico('star')+' 收藏</button>';
  const sources=$('#media-source');
  sources.innerHTML='<option value="">全部来源</option>'+(data?.sources||[]).map(x=>'<option value="'+esc(x.id)+'">'+esc(x.label)+'</option>').join('');
  sources.value=view.source;
  $('#media-grid').innerHTML=(data?.items||[]).map(item=>'<div class="media-card '+(view.selected===item.id?'selected':'')+'">'+
    '<button type="button" class="media-tile" data-action="mediaSelect" '+mediaAttributes(item)+' aria-pressed="'+(view.selected===item.id)+'" title="'+esc(item.name)+'">'+mediaThumb(item)+
    '<span class="media-tile-copy"><strong>'+esc(mediaName(item))+'</strong><small>'+esc(item.source)+' · '+esc(mediaSize(item.bytes))+'</small></span></button>'+
    '<button type="button" class="flat media-star '+(item.details.favorite?'starred':'')+'" aria-label="收藏 '+esc(mediaName(item))+'" aria-pressed="'+item.details.favorite+'" data-action="mediaFavorite" '+mediaAttributes(item)+'>'+ico('star')+'</button></div>').join('')||
    empty(data?'search':'media',data?'没有匹配的文件':'正在读取…',data?'试试清除筛选、换个关键词或添加目录。':'');
  $('#media-pagination').innerHTML=mediaPagination(data,'mediaPage');
}
function renderMediaDetail(view){
  const panel=$('#media-detail');
  if(!panel||view!==currentMedia())return;
  const item=view.data?.items.find(x=>x.id===view.selected);
  if(!item){panel.innerHTML=empty('media','选择一个文件','在这里预览、收藏或编辑文件信息。');return;}
  const attrs=mediaAttributes(item), src=mediaUrl(item);
  const player=item.kind==='image'?'<img alt="'+esc(mediaName(item))+'" src="'+src+'">':
    '<'+item.kind+' controls preload="metadata" src="'+src+'"></'+item.kind+'>';
  panel.innerHTML='<div class="block-head"><h2>文件详情</h2><span class="pill">'+esc(mediaKindName(item.kind))+'</span></div>'+
    '<div class="media-detail-body"><div class="media-preview '+item.kind+'">'+player+
    '<span class="media-preview-error" hidden>预览不可用，可尝试打开原文件。</span></div>'+
    '<div class="media-identity"><h3>'+esc(mediaName(item))+'</h3><p>'+esc(item.source)+' · '+mediaSize(item.bytes)+' · '+esc(time(item.updated))+'</p>'+
    '<small title="'+esc(item.path)+'">'+esc(item.relative)+'</small></div>'+
    '<div class="media-actions">'+(view.role==='output'?cmd('mediaSaveAsset','加入素材库','plus','primary small',attrs):'')+
    cmd('mediaOpen','打开','link','small',attrs)+cmd('mediaReveal','定位','library','quiet small',attrs)+cmd('mediaExport','另存为','','quiet small',attrs)+'</div>'+
    '<form id="media-edit" class="media-edit" '+attrs+'><label class="field"><span class="name">素材名称</span>'+
    '<input name="title" maxlength="100" value="'+esc(item.details.title)+'" placeholder="'+esc(item.name)+'"></label>'+
    '<label class="field"><span class="name">标签</span><input name="tags" maxlength="320" value="'+esc(item.details.tags.join('，'))+'" placeholder="用逗号分隔多个标签"></label>'+
    '<label class="field"><span class="name">备注</span><textarea name="note" maxlength="1500" placeholder="记录用途或版本">'+esc(item.details.note)+'</textarea></label>'+
    '<button class="button small" type="submit">保存信息</button></form></div>';
}
async function loadMedia(view=currentMedia(),refresh=false){
  const request=++view.request;
  const before=view.data?.items.find(x=>x.id===view.selected);
  const data=await rpc('mediaList',{role:view.role,query:view.query,kind:view.kind,source:view.source,stars:view.stars,page:view.page,sort:view.sort,refresh});
  if(request!==view.request)return;
  view.data=data;view.page=data.page;
  const after=data.items.find(x=>x.id===view.selected);
  if(!after)view.selected='';
  renderMediaGrid(view);
  if(before!==after&&JSON.stringify(before)!==JSON.stringify(after))renderMediaDetail(view);
}
function queueMedia(view,query){
  window.clearTimeout(view.timer);
  view.query=query;view.page=1;view.request++;
  view.timer=setTimeout(()=>loadMedia(view).catch(failure),200);
}
function selectMedia(view,id){
  view.selected=id;
  document.querySelectorAll('.media-tile').forEach(tile=>{
    const selected=tile.dataset.id===id;
    tile.setAttribute('aria-pressed',String(selected));
    tile.parentElement.classList.toggle('selected',selected);
  });
  renderMediaDetail(view);
}
function replaceMedia(view,item){
  if(!view.data)return;
  const i=view.data.items.findIndex(x=>x.id===item.id);
  if(i!==-1)view.data.items[i]=item;
}
function renderMediaSources(view){
  const dialog=$('#media-sources');
  const list=(view.data?.sources||[]).map(s=>'<div class="source-row">'+glyph('other')+
    '<div class="row-copy"><strong>'+esc(s.label)+'</strong><small>'+esc(s.path)+'</small></div>'+
    (s.managed?'<span class="pill">工作台管理</span>':cmd('mediaRemoveFolder','取消索引','','quiet small','data-id="'+esc(s.id)+'"'))+'</div>').join('');
  dialog.innerHTML='<div class="media-dialog-head"><div><h2>'+(view.role==='asset'?'素材目录':'产物目录')+'</h2>'+
    '<p class="muted">目录内的图片、视频和音频会自动加入索引。</p></div>'+cmd('mediaCloseSources','关闭','x','quiet small')+'</div>'+
    '<div class="media-directory-list">'+(list||'<p class="muted">尚未添加目录。</p>')+'</div><div class="dialog-actions">'+cmd('mediaAddFolder','添加目录','plus','primary')+'</div>';
}
function pickerKind(p){
  if(p.kind!=='media')return '';
  const type=(p.name+' '+p.classType+' '+p.label).toLowerCase();
  return /audio|sound|voice|音乐|音频/.test(type)?'audio':/video|视频/.test(type)?'video':/image|images|图片|图像/.test(type)?'image':'';
}
function openMediaPicker(key){
  const p=state.detail?.parameters?.find(x=>x.key===key);
  if(!p)return;
  const dialog=$('#media-picker');
  mediaPicker={key,workflow:state.selected,kind:pickerKind(p),query:'',page:1,request:0,timer:0,uploading:false};
  dialog.innerHTML='<div class="media-dialog-head"><div><h2>从素材库选择</h2><p class="muted">'+esc(p.label)+' · 选中后上传到当前 ComfyUI</p></div>'+
    cmd('mediaClosePicker','关闭','x','quiet small')+'</div>'+mediaSearch('media-picker-query','','搜索素材名称、标签或备注')+
    '<div class="filters" id="media-picker-filters"></div><div class="media-picker-results" id="media-picker-results" aria-live="polite"></div>'+
    '<nav class="media-pagination" id="media-picker-pagination" aria-label="素材分页"></nav>';
  dialog.showModal();
  $('#media-picker-query').focus();
  return loadMediaPicker();
}
async function loadMediaPicker(){
  const picker=mediaPicker;
  if(!picker||!$('#media-picker').open)return;
  const request=++picker.request;
  $('#media-picker-filters').innerHTML=mediaFilters(picker.kind,'mediaPickerKind');
  const data=await rpc('mediaList',{role:'asset',query:picker.query,kind:picker.kind,page:picker.page,size:12});
  if(picker!==mediaPicker||request!==picker.request||!$('#media-picker').open)return;
  picker.page=data.page;
  $('#media-picker-results').innerHTML=data.items.map(item=>
    '<div class="media-picker-row">'+mediaThumb(item)+'<span class="row-copy"><strong title="'+esc(item.name)+'">'+esc(mediaName(item))+
    '</strong><small>'+esc(item.source)+' · '+mediaSize(item.bytes)+'</small></span>'+
    cmd('mediaPick','使用','','small',mediaAttributes(item)+(picker.uploading?' disabled':''))+'</div>').join('')||
    empty('search','没有匹配素材','可切换格式筛选，或在素材库导入文件。');
  $('#media-picker-pagination').innerHTML=mediaPagination(data,'mediaPickerPage');
}
async function usePickedMedia(id){
  const picker=mediaPicker;
  if(!picker||picker.uploading)return;
  picker.uploading=true;
  $('#media-picker').querySelectorAll('[data-action=mediaPick]').forEach(b=>b.disabled=true);
  try{
    const result=await rpc('mediaUse',{id});
    if(mediaPicker===picker&&$('#media-picker').open&&state.selected===picker.workflow){
      formDraft()[picker.key]=result.filename;
      $('#media-picker').close();
      renderInspector();toast('已填入 '+result.filename);
    }
  } finally {
    picker.uploading=false;
    if(mediaPicker===picker)$('#media-picker').querySelectorAll('[data-action=mediaPick]').forEach(b=>b.disabled=false);
  }
}
document.addEventListener('error',e=>{
  if(e.target.matches?.('.media-thumb img'))e.target.hidden=true;
  const player=e.target.closest?.('.media-preview');
  if(player&&e.target!==player){e.target.hidden=true;player.querySelector('.media-preview-error').hidden=false;}
},true);
document.addEventListener('input',e=>{
  if(e.target.id==='media-query')queueMedia(currentMedia(),e.target.value);
  if(e.target.id==='media-picker-query'&&mediaPicker){
    const picker=mediaPicker;
    window.clearTimeout(picker.timer);
    picker.query=e.target.value;picker.page=1;picker.request++;
    picker.timer=setTimeout(()=>{if(mediaPicker===picker)loadMediaPicker().catch(failure);},200);
  }
});
document.addEventListener('change',e=>{
  const field={'media-sort':'sort','media-source':'source'}[e.target.id];
  if(!field)return;
  const view=currentMedia();view[field]=e.target.value;view.page=1;
  loadMedia(view).catch(failure);
});
document.addEventListener('submit',async e=>{
  if(e.target.id!=='media-edit')return;
  e.preventDefault();
  const view=currentMedia(), id=e.target.dataset.id, button=e.submitter;
  const values=Object.fromEntries(new FormData(e.target));
  if(button)button.disabled=true;
  try{
    const saved=await rpc('mediaEdit',{id,...values});
    replaceMedia(view,saved);renderMediaGrid(view);
    if(isMediaPage()&&view===currentMedia()&&view.selected===id){
      const heading=$('.media-identity h3');
      if(heading)heading.textContent=mediaName(saved);
    }
    toast('文件信息已保存');
  }catch(err){failure(err);}
  finally{if(button)button.disabled=false;}
});
document.addEventListener('click',async e=>{
  const button=e.target.closest('[data-action^=media]');
  if(!button)return;
  const {action,id}=button.dataset, view=currentMedia();
  try{
    switch(action){
      case 'mediaSelect': selectMedia(view,id); break;
      case 'mediaKind': view.kind=id;view.page=1;await loadMedia(view); break;
      case 'mediaStars': view.stars=!view.stars;view.page=1;await loadMedia(view); break;
      case 'mediaPage': view.page=Number(id);await loadMedia(view); break;
      case 'mediaRefresh': await loadMedia(view,true);toast('媒体目录已刷新'); break;
      case 'mediaSources':
        renderMediaSources(view);$('#media-sources').showModal();
        if(!view.data){await loadMedia(view);renderMediaSources(view);}
        break;
      case 'mediaCloseSources': $('#media-sources').close(); break;
      case 'mediaAddFolder':
        if(await rpc(action,{role:view.role})){await loadMedia(view,true);renderMediaSources(view);toast('目录已加入索引');}
        break;
      case 'mediaRemoveFolder':
        await rpc(action,{id});
        if(view.source===id)view.source='';
        await loadMedia(view,true);renderMediaSources(view);toast('目录已从索引移除');
        break;
      case 'mediaFavorite': {
        const item=await rpc(action,{id});
        replaceMedia(view,item);
        if(view.stars)await loadMedia(view);else renderMediaGrid(view);
        break;
      }
      case 'mediaImport': {
        const result=await rpc(action);
        if(result){
          await loadMedia(view,true);
          toast(['已导入 '+result.added.length+' 项素材',...result.errors].join('\n'),result.errors.length>0);
        }
        break;
      }
      case 'mediaSaveAsset':
      case 'mediaKeepJob':
        button.disabled=true;
        try{
          await rpc(action,{id,index:Number(button.dataset.index||0)});
          toast('已加入素材库');
        }finally{button.disabled=false;}
        break;
      case 'mediaOpen':
      case 'mediaReveal': await rpc(action,{id}); break;
      case 'mediaExport': if(await rpc(action,{id}))toast('已另存媒体文件'); break;
      case 'mediaPicker': await openMediaPicker(button.dataset.key); break;
      case 'mediaClosePicker': $('#media-picker').close(); break;
      case 'mediaPickerKind': mediaPicker.kind=id;mediaPicker.page=1;await loadMediaPicker(); break;
      case 'mediaPickerPage': mediaPicker.page=Number(id);await loadMediaPicker(); break;
      case 'mediaPick': await usePickedMedia(id); break;
    }
  }catch(err){failure(err);}
});
