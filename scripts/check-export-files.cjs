const {createRequire}=require('node:module');
const fs=require('node:fs/promises');const path=require('node:path');const {pathToFileURL}=require('node:url');
(async()=>{
 const qaRequire=process.env.INKSTONE_QA_NODE_MODULES?createRequire(path.join(process.env.INKSTONE_QA_NODE_MODULES,'package.json')):require;
 const {chromium}=qaRequire('playwright');const record=JSON.parse(await fs.readFile('artifacts/latest-installer-check.json','utf8'));
 const out=path.resolve('artifacts/offline-share');await fs.mkdir(out,{recursive:true});const html=path.join(out,'index.html');await fs.copyFile(path.join(record.output,'document.html'),html);
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  const context=await browser.newContext({viewport:{width:1100,height:850}});await context.setOffline(true);const page=await context.newPage();let remoteRequests=0;page.on('request',r=>{if(/^https?:/.test(r.url()))remoteRequests++});
  await page.goto(pathToFileURL(html).href);await page.evaluate(()=>document.fonts.ready);
  const result=await page.evaluate(()=>({images:[...document.images].length,imagesLoaded:[...document.images].every(i=>i.complete&&i.naturalWidth>0),math:document.querySelectorAll('.katex').length,diagrams:document.querySelectorAll('.diagram svg').length,endMarker:document.body.innerText.includes('END_OF_DOCUMENT_墨阅_2026'),scriptCount:document.scripts.length}));
  result.remoteRequests=remoteRequests;
  if(result.images!==1||!result.imagesLoaded||result.math!==5||result.diagrams!==2||!result.endMarker||result.scriptCount!==0||remoteRequests!==0)throw Error(JSON.stringify(result));
  await page.screenshot({path:path.join(out,'offline-preview.png'),fullPage:true});await fs.writeFile(path.join(out,'report.json'),JSON.stringify({status:'passed',...result},null,2));console.log('PASS relocated offline HTML',result);
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exit(1)});
