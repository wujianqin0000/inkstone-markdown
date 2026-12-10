import MarkdownIt from 'markdown-it';
import katex from 'katex';
import mermaid from 'mermaid';
import hljs from 'highlight.js/lib/common';

const pending=new Map();let requestId=0;let current=null;let warnings=[];
function nativeImage(src){return new Promise((resolve,reject)=>{
 const id=++requestId;const timer=setTimeout(()=>{pending.delete(id);reject(Error('图片读取超时：'+src))},25000);
 pending.set(id,{resolve,reject,timer});window.chrome.webview.postMessage({kind:'image',id,src,baseDirectory:current.baseDirectory});
});}
window.chrome?.webview.addEventListener('message',e=>{const m=e.data;if(m.kind!=='imageResult')return;const p=pending.get(m.id);if(!p)return;pending.delete(m.id);clearTimeout(p.timer);if(m.error)p.reject(Error(m.error));else p.resolve(m.data);});
const escape=s=>s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
function mathHtml(source,display){try{return katex.renderToString(source,{displayMode:display,throwOnError:true,strict:'error',trust:false,output:'htmlAndMathml',maxExpand:1000});}catch(e){warnings.push('公式无法渲染：'+source.slice(0,120)+'（'+e.message+'）');return `<span class="render-warning">${escape(source)}</span>`;}}
function mathPlugin(md){
 md.inline.ruler.before('escape','ink_math',(state,silent)=>{
  const start=state.pos;const dollar=state.src[start]==='$'&&state.src[start+1]!=='$';const slash=state.src.slice(start,start+2)==='\\(';
  if(!dollar&&!slash)return false;
  const open=slash?2:1,close=slash?'\\)':'$';
  if(dollar&&/\s/.test(state.src[start+1]||''))return false;
  let end=start+open;
  while((end=state.src.indexOf(close,end))>=0){if(state.src[end-1]!=='\\'||slash)break;end+=close.length;}
  if(end<0||end===start+open)return false;
  if(dollar&&(/\s/.test(state.src[end-1])||/\d/.test(state.src[end+1]||'')))return false;
  if(!silent){const t=state.push('ink_math','math',0);t.content=state.src.slice(start+open,end);}
  state.pos=end+close.length;return true;
 });
 md.block.ruler.before('fence','ink_math_block',(state,startLine,endLine,silent)=>{
  const first=state.src.slice(state.bMarks[startLine]+state.tShift[startLine],state.eMarks[startLine]).trim();
  const marker=first.startsWith('$$')?'$$':first.startsWith('\\[')?'\\[':null;if(!marker)return false;
  const closing=marker==='$$'?'$$':'\\]';if(silent)return true;
  let text=first.slice(2),next=startLine+1;
  if(text.endsWith(closing)){text=text.slice(0,-2);}else{let found=false;for(;next<endLine;next++){
   const line=state.src.slice(state.bMarks[next]+state.tShift[next],state.eMarks[next]);
   if(line.trimEnd().endsWith(closing)){text+='\n'+line.trimEnd().slice(0,-2);next++;found=true;break;}text+='\n'+line;
  }if(!found){warnings.push('第 '+(startLine+1)+' 行数学公式缺少结束符 '+closing);}}
  const t=state.push('ink_math_block','math',0);t.block=true;t.content=text.trim();t.map=[startLine,next];state.line=next;return true;
 },{alt:['paragraph','reference','blockquote','list']});
 md.renderer.rules.ink_math=(tokens,i)=>mathHtml(tokens[i].content,false);
 md.renderer.rules.ink_math_block=(tokens,i)=>'<div class="math-display">'+mathHtml(tokens[i].content,true)+'</div>\n';
}
const md=new MarkdownIt({html:false,linkify:true,typographer:false,highlight(code,lang){
 if(lang&&hljs.getLanguage(lang)){try{return hljs.highlight(code,{language:lang,ignoreIllegals:true}).value;}catch{}}
 return escape(code);
}}).use(mathPlugin);
md.renderer.rules.image=(tokens,i,opts,env,self)=>{
 const t=tokens[i];t.attrSet('data-source',t.attrGet('src'));t.attrSet('src','data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==');
 t.attrSet('alt',self.renderInlineAsText(t.children||[],opts,env));return self.renderToken(tokens,i,opts);
};
const fence=md.renderer.rules.fence;
md.renderer.rules.fence=(tokens,i,opts,env,self)=>tokens[i].info.trim().split(/\s+/)[0]==='mermaid'?`<div class="diagram" data-chart="${env.charts.push(tokens[i].content)-1}"></div>`:fence(tokens,i,opts,env,self);
mermaid.initialize({startOnLoad:false,securityLevel:'strict',suppressErrorRendering:true,theme:'base',themeVariables:{fontFamily:'Microsoft YaHei, Segoe UI, sans-serif',primaryColor:'#edf6f0',primaryTextColor:'#243c32',primaryBorderColor:'#72a78b',lineColor:'#6c8274',secondaryColor:'#f6f4eb',tertiaryColor:'#f0f5f2'},flowchart:{htmlLabels:false,useMaxWidth:true},sequence:{useMaxWidth:true}});
async function svgPng(svg){
 const doc=new DOMParser().parseFromString(svg,'image/svg+xml');const node=doc.documentElement;let vb=node.getAttribute('viewBox')?.split(/[ ,]+/).map(Number);
 if(!vb||vb.length!==4)vb=[0,0,800,500];const w=Math.max(1,vb[2]),h=Math.max(1,vb[3]);
 node.setAttribute('width',String(w));node.setAttribute('height',String(h));
 const scale=Math.min(2,4096/w,4096/h);const data='data:image/svg+xml;base64,'+btoa(unescape(encodeURIComponent(new XMLSerializer().serializeToString(node))));
 const img=new Image();img.src=data;await img.decode();const canvas=document.createElement('canvas');canvas.width=Math.ceil(w*scale);canvas.height=Math.ceil(h*scale);
 const ctx=canvas.getContext('2d');ctx.fillStyle='white';ctx.fillRect(0,0,canvas.width,canvas.height);ctx.drawImage(img,0,0,canvas.width,canvas.height);return canvas.toDataURL('image/png');
}
window.ink={
 async render(payload){
  current=payload;warnings=[];const charts=[],headings=[],images=[];const env={charts};
  try{
   const tokens=md.parse(payload.source,env);const slugs=new Map();
   for(let i=0;i<tokens.length;i++){const t=tokens[i];if(t.type!=='heading_open')continue;
    const text=tokens[i+1]?.content||'';let slug=text.toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu,'').trim().replace(/\s+/g,'-')||'section';const count=slugs.get(slug)||0;slugs.set(slug,count+1);if(count)slug+='-'+count;
    t.attrSet('id',slug);headings.push({id:slug,text,level:Number(t.tag.slice(1)),line:(t.map?.[0]||0)+1});
   }
   const article=document.getElementById('content');article.innerHTML=md.renderer.render(tokens,md.options,env);
   await Promise.all([...article.querySelectorAll('img')].map(async img=>{
    const src=img.getAttribute('data-source');try{const data=await nativeImage(src);img.src=data;img.removeAttribute('data-source');await img.decode();let wordData=null;
     if(/^data:image\/(svg\+xml|webp)/i.test(data)){const canvas=document.createElement('canvas');const scale=Math.min(1,4096/img.naturalWidth,4096/img.naturalHeight);canvas.width=Math.max(1,Math.round(img.naturalWidth*scale));canvas.height=Math.max(1,Math.round(img.naturalHeight*scale));canvas.getContext('2d').drawImage(img,0,0,canvas.width,canvas.height);wordData=canvas.toDataURL('image/png');}
     images.push({src,data,wordData});}
    catch(e){warnings.push(e.message);const warning=document.createElement('span');warning.className='render-warning';warning.textContent='图片无法读取：'+src;img.replaceWith(warning);}
   }));
   const diagramResults=[];
   for(let i=0;i<charts.length;i++){
    const host=article.querySelector(`[data-chart="${i}"]`);
    try{const {svg}=await mermaid.render('ink_'+payload.revision+'_'+i,charts[i]);host.innerHTML=svg;const png=await svgPng(svg);diagramResults.push({source:charts[i],png});}
    catch(e){warnings.push('流程图 '+(i+1)+' 无法渲染：'+e.message);host.className='render-warning';host.textContent=charts[i];diagramResults.push({source:charts[i],png:null});}
   }
   await document.fonts.ready;await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
   window.ink.result={revision:payload.revision,html:article.innerHTML,headings,images,diagrams:diagramResults,warnings:[...new Set(warnings)]};
   chrome.webview.postMessage({kind:'rendered',revision:payload.revision,headings,warnings:window.ink.result.warnings});
  }catch(e){chrome.webview.postMessage({kind:'renderFailed',revision:payload.revision,error:e.message});}
 },
 snapshot(){return window.ink.result;},
 scrollTo(id){document.getElementById(id)?.scrollIntoView({behavior:'smooth',block:'start'});}
};
document.addEventListener('click',e=>{const a=e.target.closest('a');if(!a)return;const href=a.getAttribute('href');e.preventDefault();if(href?.startsWith('#')){try{window.ink.scrollTo(decodeURIComponent(href.slice(1)))}catch{}}else chrome.webview.postMessage({kind:'link',href});});
chrome.webview.postMessage({kind:'ready'});
