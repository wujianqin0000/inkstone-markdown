import MarkdownIt from 'markdown-it';
import katex from 'katex';
import hljs from 'highlight.js/lib/common';

// Parsing, syntax highlighting and equation layout run away from the visible page.
const cache=new Map();let cacheSize=0;
function memo(key,build){
 if(cache.has(key)){const hit=cache.get(key);cache.delete(key);cache.set(key,hit);return hit;}
 const value=build();const bytes=key.length+value.length;
 if(bytes<256000){cache.set(key,value);cacheSize+=bytes;while(cache.size>1500||cacheSize>4000000){const first=cache.keys().next().value;cacheSize-=first.length+cache.get(first).length;cache.delete(first);}}
 return value;
}
let warnings=[];
const escape=s=>s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
function mathHtml(source,display){try{return memo('math:'+display+':'+source,()=>katex.renderToString(source,{displayMode:display,throwOnError:true,strict:'error',trust:false,output:'htmlAndMathml',maxExpand:1000}));}catch(e){warnings.push('公式无法渲染：'+source.slice(0,120)+'（'+e.message+'）');return `<span class="render-warning">${escape(source)}</span>`;}}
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
 md.renderer.rules.ink_math_block=(tokens,i)=>'<div class="math-display"'+md.renderer.renderAttrs(tokens[i])+'>'+mathHtml(tokens[i].content,true)+'</div>\n';
}
const md=new MarkdownIt({html:false,linkify:true,typographer:false,highlight(code,lang){
 if(lang&&hljs.getLanguage(lang)){try{return memo('code:'+lang+':'+code,()=>hljs.highlight(code,{language:lang,ignoreIllegals:true}).value);}catch{}}
 return escape(code);
}}).use(mathPlugin);
md.renderer.rules.image=(tokens,i,opts,env,self)=>{
 const t=tokens[i];t.attrSet('data-source',t.attrGet('src'));t.attrSet('src','data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==');
 t.attrSet('alt',self.renderInlineAsText(t.children||[],opts,env));return self.renderToken(tokens,i,opts);
};
const fence=md.renderer.rules.fence;
md.renderer.rules.fence=(tokens,i,opts,env,self)=>tokens[i].info.trim().split(/\s+/)[0]==='mermaid'?`<div class="diagram"${self.renderAttrs(tokens[i])} data-chart="${env.charts.push(tokens[i].content)-1}"></div>`:fence(tokens,i,opts,env,self);

self.onmessage=({data:payload})=>{
 warnings=[];const charts=[],headings=[],env={charts};
 try{
  const tokens=md.parse(payload.source,env),slugs=new Map();
  for(let i=0;i<tokens.length;i++){
   const t=tokens[i];if(t.type!=='heading_open')continue;
   const text=tokens[i+1]?.content||'';let slug=text.toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu,'').trim().replace(/\s+/g,'-')||'section';
   const count=slugs.get(slug)||0;slugs.set(slug,count+1);if(count)slug+='-'+count;
   t.attrSet('id',slug);headings.push({id:slug,text,level:Number(t.tag.slice(1)),line:(t.map?.[0]||0)+1});
  }
  const blocks=[];let start=0,depth=0;
  for(let i=0;i<tokens.length;i++){
   depth+=tokens[i].nesting;
   if(depth!==0)continue;
   const group=tokens.slice(start,i+1),maps=group.filter(t=>t.map).map(t=>t.map);
   const line=maps.length?Math.min(...maps.map(m=>m[0])):0;
   const end=maps.length?Math.max(...maps.map(m=>m[1])):line+1;
   for(const t of group)if(t.map&&t.block&&t.nesting>=0){t.attrSet('data-ink-start',String(t.map[0]-line));t.attrSet('data-ink-end',String(t.map[1]-line));}
   blocks.push({html:md.renderer.render(group,md.options,env),line,end});start=i+1;
  }
  self.postMessage({id:payload.id,blocks,charts,headings,warnings:[...new Set(warnings)],lineCount:payload.source.split('\n').length});
 }catch(e){self.postMessage({id:payload.id,error:e.message});}
};
