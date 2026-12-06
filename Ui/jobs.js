'use strict';

const runFolders=new Map();
const failureQueue=[];
const notifiedFailures=new Set();
const jobsOpened=Date.now();
let shownFailure=null;
let jobsRequest;
let trayJob=null;

function outputControls(folder,mode){
  const local=mode==='run';
  const inherited=local&&!runFolders.has(state.selected);
  const canChangeMode=local&&(state.outputDirectory||!inherited);
  return '<div class="output-location"><div class="output-location-copy"><span>'+(local?'本次输出目录':'默认输出目录')+'</span>'+
    '<strong title="'+esc(folder||'ComfyUI 原输出目录')+'">'+esc(folder||'ComfyUI 原输出目录')+'</strong></div>'+
    cmd(local?'jobsRunFolder':'jobsDefaultFolder','选择目录','library','small')+
    (local?(canChangeMode?cmd('jobsRunOutputMode',inherited?'用引擎目录':'用默认设置','','quiet small'):''):
      folder?cmd('jobsDefaultReset','恢复引擎目录','','quiet small'):'')+'</div>';
}
function runOutputControls(){
  const folder=runFolders.has(state.selected)?runFolders.get(state.selected):state.outputDirectory;
  return outputControls(folder,'run');
}
function outputSettings(){
  return '<section class="card" id="output-settings"><div class="block-head"><h2>输出保存</h2></div><div class="settings-body">'+
    outputControls(state.outputDirectory,'default')+
    '<p>设置后，新任务会把已生成的文件另存到所选目录下的任务文件夹。每次运行都可以单独选择目录。</p>'+
    (state.outputDirectory?'<div class="service-actions">'+cmd('jobsOpenOutput','打开默认目录','link','small')+'</div>':'')+'</div></section>';
}
function stepPercent(progress){
  if(!progress?.max||progress.value==null)return null;
  return Math.max(0,Math.min(100,Math.round(100*progress.value/progress.max)));
}
function jobMeter(r){
  if(r.state!=='running')return '';
  const p=r.progress;
  const percent=stepPercent(p);
  const node=p?.label||(p?.node?'节点 #'+p.node:'正在执行');
  const steps=percent==null?'等待节点报告进度':percent+'%';
  return '<div class="job-meter"><div class="job-meter-head"><strong>'+esc(node)+'</strong><span>'+esc(steps)+'</span></div>'+
    '<progress max="100" '+(percent==null?'':'value="'+percent+'" ')+'aria-label="'+esc(node+'执行进度')+'"></progress>'+
    (p?.completedNodes?'<small>已处理 '+p.completedNodes+' 个节点</small>':'')+'</div>';
}
function jobArchive(job){
  const o=job.output;
  if(!o)return '';
  const id='data-id="'+esc(job.id)+'"';
  const status={configured:'保存目录',saving:'正在保存产物',saved:'已保存 '+o.saved+' 项',empty:'无可另存的输出',error:'另存失败'}[o.state];
  return '<div class="job-output"><div><strong>'+esc(status)+'</strong><small title="'+esc(o.directory)+'">'+esc(o.directory)+'</small></div>'+
    (o.error?'<p class="warning">'+esc(o.error)+'</p>':'')+'<div class="media-actions">'+
    (o.state==='saved'?cmd('jobsOpenOutput','打开保存目录','library','small',id):'')+
    (o.state==='error'?cmd('jobsRetryOutput','重试保存','refresh','small',id):'')+'</div></div>';
}
function jobDetails(r){
  if(!r)return empty('runs','任务详情','选择任务以查看运行进度和产物。');
  const id='data-id="'+esc(r.id)+'"';
  const previews=r.files.map((f,i)=>{
    const src='/media/'+encodeURIComponent(r.id)+'/'+i;
    const media=f.kind==='image'?'<img src="'+src+'" alt="'+esc(f.name)+'" loading="lazy">':
      ['video','audio'].includes(f.kind)?'<'+f.kind+' controls preload="metadata" src="'+src+'"></'+f.kind+'>':'';
    const keep=['image','video','audio'].includes(f.kind)?cmd('mediaKeepJob','加入素材库','plus','small',id+' data-index="'+i+'"'):'';
    return '<div class="output-item">'+media+'<div class="output-label"><span>'+esc(f.name)+'</span><div class="media-actions">'+
      keep+cmd('openResult','打开','link','quiet small',id+' data-url="'+esc(f.url)+'"')+'</div></div></div>';
  });
  return '<div class="block-head"><h2>'+esc(r.name)+'</h2>'+pill(r.state)+'</div><div class="task-side">'+
    '<div class="task-meta">'+esc(r.id)+'</div>'+
    (r.error?'<div class="'+(r.state==='error'?'danger':'warning')+'">'+esc(r.error)+'</div>':'')+
    (r.state==='queued'?'<p class="section-label">'+(r.position?'队列第 '+r.position+' 位':'等待 ComfyUI 执行')+'</p>'+
      cmd('cancel','取消排队','x','small',id):'')+
    (r.state==='running'?jobMeter(r)+cmd('stop','停止本次运行','x','small',id):'')+
    '<div id="job-output-card">'+jobArchive(r)+'</div>'+
    (previews.length?'<div class="files">'+previews.join('')+'</div>':
      r.state==='success'?'<p class="section-label">工作流未返回产物文件。</p>':'')+'</div>';
}
function activeJobs(){
  return state.jobs.filter(r=>r.state==='running'||r.state==='queued');
}
function renderJobBadge(){
  const nav=$('#nav [data-id=jobs]');
  if(!nav)return;
  const count=activeJobs().length;
  const badge=nav.querySelector('.job-badge');
  if(badge){badge.hidden=!count;badge.textContent=count;}
}
function renderRuns(force=false){
  let list=$('#job-list');
  if(!list){
    $('#page').innerHTML='<div class="heading"><div><h1>运行记录</h1><p id="run-summary"></p></div>'+
      '<div class="heading-actions">'+cmd('jobsOutputSettings','输出设置','library','quiet')+cmd('refreshJobs','刷新状态','refresh')+'</div></div>'+
      '<div class="tasks"><section class="card"><div class="block-head"><h2>任务列表</h2><span class="muted" id="run-total"></span></div>'+
      '<div class="runs-body" id="job-list"></div></section><section class="card task-detail" id="job-detail"></section></div>';
    list=$('#job-list');
  }
  const current=activeJobs();
  $('#run-summary').textContent=current.filter(x=>x.state==='running').length+' 运行中 · '+current.filter(x=>x.state==='queued').length+' 排队中';
  $('#run-total').textContent=state.jobs.length+' 项';
  if(!state.activeJob||!state.jobs.some(x=>x.id===state.activeJob))state.activeJob=(current[0]||state.jobs[0])?.id;
  const sorted=[...current,...state.jobs.filter(x=>!current.includes(x))];
  list.innerHTML=sorted.map(r=>{
    const percent=stepPercent(r.progress);
    const sub=r.state==='running'?(r.progress?.label||(r.progress?.node?'节点 #'+r.progress.node:'等待节点进度'))+
      (percent==null?'':' · '+percent+'%'):time(r.created)+(r.position?' · 队列第 '+r.position+' 位':'');
    return '<button type="button" aria-pressed="'+(r.id===state.activeJob)+'" class="run-row '+(r.id===state.activeJob?'selected':'')+
      '" data-action="job" data-id="'+esc(r.id)+'">'+glyph('other')+'<span class="row-copy"><strong>'+esc(r.name)+
      '</strong><small>'+esc(sub)+'</small></span>'+pill(r.state)+'</button>';
  }).join('')||empty('runs','还没有任务','从工作流库提交工作流后，会显示在这里。');
  const r=state.jobs.find(x=>x.id===state.activeJob);
  const detail=$('#job-detail');
  const key=JSON.stringify(r||null);
  if(detail.dataset.key===key&&!force)return;
  if(!force&&detail.dataset.id===r?.id&&detail.querySelector('video,audio')?.paused===false){
    $('#job-output-card').innerHTML=jobArchive(r);
    return;
  }
  detail.dataset.key=key;
  detail.dataset.id=r?.id||'';
  detail.innerHTML=jobDetails(r);
}
function notifyJobFailures(jobs,moment){
  for(const r of jobs){
    if(r.state==='error'&&!notifiedFailures.has(r.id)){
      notifiedFailures.add(r.id);
      if(moment.has(r.id)||new Date(r.finished||r.created).getTime()>=jobsOpened){
        enqueueJobFailure('工作流执行失败',r.name,r.error||'查看运行记录以了解详情。',r.id);
      }
    }
    const archiveId=r.id+':output';
    if(r.output?.state==='error'&&!notifiedFailures.has(archiveId)){
      notifiedFailures.add(archiveId);
      enqueueJobFailure('生成文件另存失败',r.name,r.output.error||'请检查输出目录。',r.id);
    }
  }
}
function enqueueJobFailure(title,name,info,id){
  failureQueue.push({title,name,info,id});
  showNextJobFailure();
}
function showNextJobFailure(){
  if(shownFailure||!failureQueue.length||document.querySelector('dialog[open]'))return;
  shownFailure=failureQueue.shift();
  const {title,name,info,id}=shownFailure, dialog=$('#job-failure');
  dialog.innerHTML='<div class="job-failure-heading">'+ico('x')+'<div><h2 id="job-failure-title">'+esc(title)+'</h2><p>'+esc(name)+
    '</p></div></div><div class="danger job-error-message">'+esc(info)+'</div><div class="dialog-actions">'+
    cmd('jobsDismissFailure','关闭','','',(!id?'autofocus':''))+(id?cmd('jobsViewFailure','查看任务','runs','primary','autofocus'):'')+'</div>';
  dialog.showModal();
}
function syncJobs(force=false){
  if(jobsRequest)return jobsRequest.then(()=>{if(force&&state.page==='jobs')renderRuns(true);});
  jobsRequest=(async()=>{
    const tracked=new Set(activeJobs().map(r=>r.id));
    const fresh=await rpc('jobs');
    const now=Date.now();
    const justSubmitted=state.jobs.filter(r=>r.state==='queued'&&now-new Date(r.created)<5000&&!fresh.some(x=>x.id===r.id));
    const pinned=trayJob&&state.page==='jobs'&&state.activeJob===trayJob.id&&!fresh.some(x=>x.id===trayJob.id)?[trayJob]:[];
    const next=[...justSubmitted,...fresh,...pinned];
    notifyJobFailures(next,tracked);
    const signature=JSON.stringify(next);
    state.jobs=next;
    renderJobBadge();
    if(state.page==='jobs'&&(force||signature!==state.jobKey))renderRuns(force);
    state.jobKey=signature;
  })().finally(()=>{jobsRequest=null;});
  return jobsRequest;
}

async function openTrayJobs(id){
  try{
    state.page='jobs';
    renderPage();
    await syncJobs();
    if(id){
      trayJob=state.jobs.find(j=>j.id===id)||await rpc('job',{id});
      if(!state.jobs.some(j=>j.id===id))state.jobs.push(trayJob);
      state.activeJob=id;
    }
    renderRuns();
  }catch(err){failure(err);}
}
document.addEventListener('close',e=>{
  if(e.target.id==='job-failure')shownFailure=null;
  showNextJobFailure();
},true);
document.addEventListener('click',async e=>{
  const button=e.target.closest('[data-action^=jobs]');if(!button)return;
  const {action,id}=button.dataset;
  try{
    if(action==='jobsOutputSettings'){
      state.page='settings';renderPage();
      $('#output-settings').scrollIntoView({block:'nearest'});
      $('#output-settings button').focus({preventScroll:true});
    }else if(action==='jobsDefaultFolder'||action==='jobsDefaultReset'){
      const path=action==='jobsDefaultReset'?'':await rpc('pickOutputDirectory',{path:state.outputDirectory});
      if(path===null)return;
      state.outputDirectory=await rpc('setOutputDirectory',{path});
      renderSettings();toast(path?'已更新默认输出目录':'已恢复 ComfyUI 原输出目录');
    }else if(action==='jobsRunFolder'){
      const workflow=state.selected;
      const path=await rpc('pickOutputDirectory',{path:runFolders.get(workflow)||state.outputDirectory});
      if(path){runFolders.set(workflow,path);renderInspector();}
    }else if(action==='jobsRunOutputMode'){
      if(runFolders.has(state.selected))runFolders.delete(state.selected);
      else runFolders.set(state.selected,'');
      renderInspector();
    }else if(action==='jobsOpenOutput')await rpc('openOutputDirectory',{id});
    else if(action==='jobsRetryOutput'){
      notifiedFailures.delete(id+':output');
      const updated=await rpc('retryOutput',{id});
      state.jobs=state.jobs.map(r=>r.id===id?updated:r);
      renderRuns();toast('已请求重试保存');
    }else if(action==='jobsDismissFailure')$('#job-failure').close();
    else if(action==='jobsViewFailure'){
      state.activeJob=shownFailure?.id;
      $('#job-failure').close();
      state.page='jobs';renderPage();
    }
  }catch(err){failure(err);}
});
