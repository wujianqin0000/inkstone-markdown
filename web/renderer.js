import mermaid from 'mermaid';

const article=document.getElementById('content');
const worker=new Worker('parser.js'),parsing=new Map(),pending=new Map();
const imageAssets=new WeakMap(),diagramAssets=new WeakMap();
const failedImages=new WeakMap();
const sourceBlocks=new WeakMap();
let requestId=0,generation=0,current=null,records=[],anchors=[],lineCount=1;
let expectedScroll=null,scrollFrame=0,layoutFrame=0,rendering=false,needsPatch=false,sourceAnchor=null;
const stats={receivedCharacters:0,parses:0,createdBlocks:0,reusedBlocks:0,diagramRenders:0,rasterizations:0,snapshots:0};
const post=m=>chrome.webview.postMessage(m);
worker.onmessage=({data})=>{const p=parsing.get(data.id);if(!p)return;parsing.delete(data.id);data.error?p.reject(Error(data.error)):p.resolve(data);};
worker.onerror=e=>{for(const p of parsing.values())p.reject(Error(e.message||'文档解析线程未完成'));parsing.clear();};
function parse(source){stats.parses++;return new Promise((resolve,reject)=>{const id=++requestId;parsing.set(id,{resolve,reject});worker.postMessage({id,source});});}
function nativeImage(src,baseDirectory){return new Promise((resolve,reject)=>{
 const id=++requestId,timer=setTimeout(()=>{pending.delete(id);reject(Error('图片读取超时：'+src));},25000);
 pending.set(id,{resolve,reject,timer});post({kind:'image',id,src,baseDirectory});
});}
chrome.webview.addEventListener('message',({data:m})=>{
 if(m.kind==='render'){
  stats.receivedCharacters+=m.source.length;
  if(m.prefix||m.tail){
   if(current?.revision!==m.baseRevision){post({kind:'renderFailed',revision:m.revision,error:'预览内容已变化，请重新加载'});return;}
   m.source=current.source.slice(0,m.prefix)+m.source+current.source.slice(current.source.length-m.tail);
  }
  window.ink.render(m);return;
 }
 if(m.kind==='invalidate'){generation++;return;}
 if(m.kind==='clearScrollAnchor'){sourceAnchor=null;return;}
 if(m.kind==='requestScroll'){sourceAnchor=null;requestAnimationFrame(()=>requestAnimationFrame(()=>{if(current&&!rendering){buildAnchors();post({kind:'previewScroll',revision:current.revision,...scrollPosition()});}}));return;}
 if(m.kind==='sourceScroll'){if(current?.revision===m.revision&&!rendering){sourceAnchor=m;scrollToLine(m.line,m.edge);}return;}
 if(m.kind!=='imageResult')return;const p=pending.get(m.id);if(!p)return;pending.delete(m.id);clearTimeout(p.timer);m.error?p.reject(Error(m.error)):p.resolve(m.data);
});
function check(ticket){if(ticket!==generation)throw new DOMException('预览已被更新的内容替代','AbortError');}
// Preview loads nearby links lazily. Export must also resolve links outside the viewport.
const linkedPictures=new WeakMap();
const pictureViewer=document.createElement('dialog');
pictureViewer.className='picture-viewer';
pictureViewer.setAttribute('aria-label','查看图片');
pictureViewer.innerHTML='<button type="button" aria-label="关闭图片">×</button><img alt="">';
document.body.append(pictureViewer);
pictureViewer.addEventListener('click',()=>pictureViewer.close());
pictureViewer.addEventListener('close',()=>pictureViewer.querySelector('img').removeAttribute('src'));
function localPicture(link){
 const path=link.getAttribute('href').split(/[?#]/,1)[0];
 let decoded;
 try{decoded=decodeURIComponent(path).replaceAll('\\','/');}catch{return;}
 if(!/\.(jpe?g|png|gif|webp|bmp|svg)$/i.test(decoded)||decoded.startsWith('/')||decoded.includes(':')||decoded.split('/').includes('..'))return;
 return path;
}
async function showPicture(link,expand,refresh=false){
 const item=linkedPictures.get(link);
 if(!item||!link.isConnected)return;
 const {thumb,path,directory}=item;
 try{
  if(refresh||!thumb.naturalWidth){
   item.pending??=nativeImage(path,directory).then(async data=>{
    if(!link.isConnected)return;
    if(thumb.src!==data)thumb.src=data;
    await thumb.decode();
    imageAssets.set(thumb,{src:link.getAttribute('href'),data,wordData:null,linked:true});
    thumb.alt='';
    thumb.title='点击放大';
   }).finally(()=>{item.pending=null;});
   await item.pending;
  }
  if(expand&&link.isConnected&&thumb.naturalWidth){
   const image=pictureViewer.querySelector('img');
   image.alt=link.textContent;
   image.src=thumb.src;
   pictureViewer.showModal();
  }
 }catch(error){
  imageAssets.delete(thumb);
  thumb.removeAttribute('src');
  thumb.alt='图片不可用';
  thumb.title=error.message+'，点击重试';
  if(refresh)throw error;
 }
}
const nearbyPictures=new IntersectionObserver(entries=>{
 for(const {target,isIntersecting} of entries){
  if(!isIntersecting)continue;
  nearbyPictures.unobserve(target);
  showPicture(target,false);
 }
},{rootMargin:'300px'});
function addPictureLinks(fragment,directory){
 for(const link of fragment.querySelectorAll('a[href]')){
  const path=localPicture(link);
  if(!path||link.querySelector('img'))continue;
  const thumb=document.createElement('img');
  thumb.className='link-thumbnail';
  thumb.alt='';
  link.append(thumb);
  linkedPictures.set(link,{thumb,path,directory,href:link.getAttribute('href')});
  nearbyPictures.observe(link);
 }
}
function patchBlocks(blocks,reset,directory){
 if(pictureViewer.open)pictureViewer.close();
 const available=new Map();
 if(!reset)for(const record of records){let pool=available.get(record.html);if(!pool)available.set(record.html,pool={items:[],index:0});pool.items.push(record);}
 const next=blocks.map(block=>{
  const pool=available.get(block.html),existing=pool?.items[pool.index++];
  if(existing){stats.reusedBlocks++;return {...existing,...block};}
  const template=document.createElement('template');template.innerHTML=block.html;stats.createdBlocks++;
  addPictureLinks(template.content,directory);
  return {...block,nodes:[...template.content.childNodes],mapped:[...template.content.querySelectorAll('[data-ink-start]')]};
 });
 const retained=new Set(next.flatMap(r=>r.nodes));
 for(const node of [...article.childNodes])if(!retained.has(node)){
  if(node.nodeType===Node.ELEMENT_NODE)for(const link of node.querySelectorAll('a[href]'))nearbyPictures.unobserve(link);
  node.remove();
 }
 let cursor=article.firstChild;
 for(const record of next)for(const node of record.nodes){if(node===cursor)cursor=cursor.nextSibling;else article.insertBefore(node,cursor);}
 records=next;
 // Reused nodes can move to other source lines after edits.
 for(const record of records)for(const node of record.nodes)sourceBlocks.set(node,record);
}
function buildAnchors(){
 const candidates=[{line:0,y:0}];
 for(const record of records){
  for(const element of record.mapped){const rect=element.getBoundingClientRect();if(rect.height===0)continue;
   const start=record.line+Number(element.dataset.inkStart),end=record.line+Number(element.dataset.inkEnd),span=end-start;
   candidates.push({line:start,span,priority:0,y:rect.top+scrollY});
   if(end>start)candidates.push({line:end,span,priority:1,y:rect.bottom+scrollY});
  }
 }
 candidates.sort((a,b)=>a.line-b.line||(a.priority??-1)-(b.priority??-1)||(a.span??0)-(b.span??0));anchors=[];
 for(const a of candidates)if((!anchors.length||a.line>anchors.at(-1).line)&&(!anchors.length||a.y>=anchors.at(-1).y))anchors.push(a);
 anchors.push({line:lineCount,y:Math.max(document.documentElement.scrollHeight,innerHeight)});
}
function interpolate(value,key,out){
 if(!anchors.length)return 0;let lo=0,hi=anchors.length-1;
 while(lo+1<hi){const mid=(lo+hi)>>1;if(anchors[mid][key]<=value)lo=mid;else hi=mid;}
 const a=anchors[lo],b=anchors[hi],fraction=Math.max(0,Math.min(1,(value-a[key])/Math.max(.001,b[key]-a[key])));
 return a[out]+fraction*(b[out]-a[out]);
}
function scrollToLine(line,edge){
 const max=Math.max(0,document.documentElement.scrollHeight-innerHeight);
 const y=edge==='top'?0:edge==='bottom'?max:Math.max(0,Math.min(max,interpolate(line,'line','y')));
 expectedScroll=y;window.scrollTo({top:y,behavior:'instant'});
}
function scrollPosition(){const max=Math.max(0,document.documentElement.scrollHeight-innerHeight);return {line:interpolate(scrollY,'y','line'),edge:scrollY<1?'top':max>0&&scrollY>=max-1?'bottom':null};}
window.addEventListener('scroll',()=>{
 if(scrollFrame)return;scrollFrame=requestAnimationFrame(()=>{scrollFrame=0;if(rendering||!current)return;
  if(expectedScroll!==null&&Math.abs(scrollY-expectedScroll)<2){expectedScroll=null;return;}expectedScroll=null;
  sourceAnchor=null;post({kind:'previewScroll',revision:current.revision,...scrollPosition()});
 });
},{passive:true});
for(const event of ['wheel','pointerdown','touchstart','keydown'])window.addEventListener(event,()=>{expectedScroll=null;sourceAnchor=null;},{passive:true});
new ResizeObserver(()=>{if(layoutFrame)return;layoutFrame=requestAnimationFrame(()=>{layoutFrame=0;if(!rendering){buildAnchors();if(sourceAnchor&&sourceAnchor.revision===current?.revision)scrollToLine(sourceAnchor.line,sourceAnchor.edge);}});}).observe(article);

mermaid.initialize({startOnLoad:false,securityLevel:'strict',suppressErrorRendering:true,theme:'base',themeVariables:{fontFamily:'Microsoft YaHei, Segoe UI, sans-serif',primaryColor:'#edf6f0',primaryTextColor:'#243c32',primaryBorderColor:'#72a78b',lineColor:'#6c8274',secondaryColor:'#f6f4eb',tertiaryColor:'#f0f5f2'},flowchart:{htmlLabels:false,useMaxWidth:true},sequence:{useMaxWidth:true}});
async function svgPng(svg){
 const doc=new DOMParser().parseFromString(svg,'image/svg+xml');const node=doc.documentElement;let vb=node.getAttribute('viewBox')?.split(/[ ,]+/).map(Number);
 if(!vb||vb.length!==4)vb=[0,0,800,500];const w=Math.max(1,vb[2]),h=Math.max(1,vb[3]);
 node.setAttribute('width',String(w));node.setAttribute('height',String(h));
 const scale=Math.min(2,4096/w,4096/h);const data='data:image/svg+xml;base64,'+btoa(unescape(encodeURIComponent(new XMLSerializer().serializeToString(node))));
 const img=new Image();img.src=data;await img.decode();const canvas=document.createElement('canvas');canvas.width=Math.ceil(w*scale);canvas.height=Math.ceil(h*scale);
 const ctx=canvas.getContext('2d');ctx.fillStyle='white';ctx.fillRect(0,0,canvas.width,canvas.height);ctx.drawImage(img,0,0,canvas.width,canvas.height);return canvas.toDataURL('image/png');
}
async function loadImages(baseDirectory,warnings,ticket,refresh){
 return Promise.all([...article.querySelectorAll('img:not(.link-thumbnail),[data-ink-image-error]')].map(async img=>{
  const failed=failedImages.get(img);
  let asset=imageAssets.get(img);const src=failed?.src??asset?.src??img.getAttribute('data-source');
  const alt=failed?.alt??img.alt??'';
  if(asset&&!refresh)return asset;
  try{
   const data=await nativeImage(src,baseDirectory);check(ticket);
   if(asset?.data===data)return asset;
   if(failed){const replacement=document.createElement('img');replacement.alt=alt;img.replaceWith(replacement);img=replacement;}
   img.src=data;img.removeAttribute('data-source');await img.decode();check(ticket);
   asset={src,data,wordData:null};imageAssets.set(img,asset);return asset;
  }catch(e){if(e.name==='AbortError')throw e;warnings.push(e.message);const warning=document.createElement('span');warning.className='render-warning';warning.setAttribute('data-ink-image-error','');warning.textContent='图片无法读取：'+src;failedImages.set(warning,{src,alt});img.replaceWith(warning);return null;}
 }));
}
async function prepareExport(ticket){
 const links=[...article.querySelectorAll('a')].filter(link=>linkedPictures.has(link));
 let next=0;
 async function loadNext(){
  while(next<links.length){
   check(ticket);
   const link=links[next++];
   nearbyPictures.unobserve(link);
   try{await showPicture(link,false,true);}
   catch(error){current.warnings.push('无法嵌入链接图片：'+linkedPictures.get(link).path+'（'+error.message+'）');}
  }
 }
 await Promise.all(Array.from({length:Math.min(4,links.length)},loadNext));
 check(ticket);
 // Canvas conversion and large base64 snapshots are only needed for an export.
 for(const img of article.querySelectorAll('img')){
  const asset=imageAssets.get(img);if(!asset||asset.wordData||!/^data:image\/(svg\+xml|webp)/i.test(asset.data))continue;
  try{const canvas=document.createElement('canvas'),scale=Math.min(1,4096/img.naturalWidth,4096/img.naturalHeight);
   canvas.width=Math.max(1,Math.round(img.naturalWidth*scale));canvas.height=Math.max(1,Math.round(img.naturalHeight*scale));
   canvas.getContext('2d').drawImage(img,0,0,canvas.width,canvas.height);asset.wordData=canvas.toDataURL('image/png');stats.rasterizations++;check(ticket);
  }catch(e){if(e.name==='AbortError')throw e;current.warnings.push('Word 图片无法转换：'+asset.src+'（'+e.message+'）');}
 }
 for(const host of article.querySelectorAll('[data-chart]')){const asset=diagramAssets.get(host);if(asset&&!asset.png&&asset.svg){
  try{asset.png=await svgPng(asset.svg);stats.rasterizations++;check(ticket);}
  catch(e){if(e.name==='AbortError')throw e;current.warnings.push('流程图 '+(Number(host.dataset.chart)+1)+' 无法渲染：'+e.message);}
 }}
 current.warnings=[...new Set(current.warnings)];
}
window.ink={
 // Chrome would otherwise write unusable https://inkstone.local/... actions into PDFs.
 printing(active){
  if(active&&pictureViewer.open)pictureViewer.close();
  for(const link of article.querySelectorAll('a')){
   const item=linkedPictures.get(link);
   if(!item)continue;
   if(active)link.removeAttribute('href');
   else link.setAttribute('href',item.href);
  }
 },
 async render(payload){
  const ticket=++generation,position=scrollPosition();rendering=true;
  const changed=needsPatch||!current||current.source!==payload.source||current.baseDirectory!==payload.baseDirectory;
  try{
   if(changed){
    const parsed=await parse(payload.source);check(ticket);
    needsPatch=true;
    patchBlocks(parsed.blocks,current?.baseDirectory!==payload.baseDirectory,payload.baseDirectory);lineCount=parsed.lineCount;
    const imageWarnings=[],diagramWarnings=[];
    await loadImages(payload.baseDirectory,imageWarnings,ticket,false);check(ticket);
    for(const host of article.querySelectorAll('[data-chart]')){
     const i=Number(host.dataset.chart),source=parsed.charts[i];let asset=diagramAssets.get(host);
     if(asset?.source===source){if(asset.error)diagramWarnings.push(asset.error);continue;}
     try{const {svg}=await mermaid.render('ink_'+payload.revision+'_'+i,source);check(ticket);host.innerHTML=svg;asset={source,svg,png:null};stats.diagramRenders++;}
     catch(e){if(e.name==='AbortError')throw e;const error='流程图 '+(i+1)+' 无法渲染：'+e.message;diagramWarnings.push(error);host.className='render-warning';host.textContent=source;asset={source,png:null,error};}
     diagramAssets.set(host,asset);check(ticket);
    }
    await document.fonts.ready;check(ticket);
    needsPatch=false;
    current={source:payload.source,baseDirectory:payload.baseDirectory,revision:payload.revision,headings:parsed.headings,parseWarnings:parsed.warnings,diagramWarnings,warnings:[...new Set([...parsed.warnings,...imageWarnings,...diagramWarnings])]};
   }else current.revision=payload.revision;
   if(payload.export){
    if(!changed){const imageWarnings=[];await loadImages(payload.baseDirectory,imageWarnings,ticket,true);current.warnings=[...new Set([...current.parseWarnings,...imageWarnings,...current.diagramWarnings])];}
    await prepareExport(ticket);
   }
   await new Promise(r=>requestAnimationFrame(r));check(ticket);buildAnchors();scrollToLine(position.line,position.edge);
   post({kind:'rendered',revision:payload.revision,headings:current.headings,warnings:current.warnings});
  }catch(e){post({kind:e.name==='AbortError'?'renderSuperseded':'renderFailed',revision:payload.revision,error:e.message});}
  finally{rendering=false;}
 },
 snapshot(){
  stats.snapshots++;const copy=article.cloneNode(true);
  for(const thumb of copy.querySelectorAll('.link-thumbnail')){
   const link=thumb.parentElement;
   thumb.className='linked-image';
   thumb.removeAttribute('title');
   if(!thumb.hasAttribute('src'))thumb.replaceWith(document.createTextNode('（图片不可用）'));
   link.replaceWith(...link.childNodes);
  }
  for(const node of copy.querySelectorAll('[data-ink-start]')){node.removeAttribute('data-ink-start');node.removeAttribute('data-ink-end');}
  for(const node of copy.querySelectorAll('[data-ink-image-error]'))node.removeAttribute('data-ink-image-error');
  return {revision:current.revision,html:copy.innerHTML,headings:current.headings,warnings:current.warnings,
   images:[...article.querySelectorAll('img')].map(img=>imageAssets.get(img)).filter(Boolean),
   diagrams:[...article.querySelectorAll('[data-chart]')].map(host=>{const asset=diagramAssets.get(host);return {source:asset.source,png:asset.png};})};
 },
 scrollTo(id){document.getElementById(id)?.scrollIntoView({behavior:'instant',block:'start'});},
 diagnostics(){return {...stats,revision:current?.revision,sourceLength:current?.source.length,lineCount,scrollY,maxScroll:Math.max(0,document.documentElement.scrollHeight-innerHeight),...scrollPosition()};}
};
article.addEventListener('click',e=>{
 if(!current||rendering||needsPatch||e.button!==0||e.defaultPrevented||e.ctrlKey||e.shiftKey||e.altKey||e.metaKey)return;
 if(e.target.closest('a,button,input,textarea,select')||!window.getSelection()?.isCollapsed)return;
 let root=e.target;
 while(root&&root.parentElement!==article)root=root.parentElement;
 const block=sourceBlocks.get(root);
 if(!block)return;
 const mapped=e.target.closest('[data-ink-start][data-ink-end]');
 const start=mapped?block.line+Number(mapped.dataset.inkStart):block.line;
 const end=mapped?block.line+Number(mapped.dataset.inkEnd):block.end;
 if(start>=block.line&&end>start&&end<=block.end)post({kind:'sourceClick',revision:current.revision,start,end});
});
document.addEventListener('click',e=>{
 const a=e.target.closest('a');
 if(!a)return;
 const href=a.getAttribute('href');
 e.preventDefault();
 if(linkedPictures.has(a)){if(window.getSelection()?.isCollapsed)showPicture(a,true);return;}
 if(href?.startsWith('#')){try{window.ink.scrollTo(decodeURIComponent(href.slice(1)));}catch{}}
 else post({kind:'link',href});
});
post({kind:'ready'});
