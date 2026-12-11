// Focused downloader integration tests. All files and resumable caches stay in artifacts.
import {createServer} from 'node:http';
import {mkdir,readFile,writeFile,readdir,stat,access} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {spawn} from 'node:child_process';
import path from 'node:path';
const root=path.resolve('artifacts/download-check-'+Date.now());await mkdir(root,{recursive:true});
const checks=[],requests=[],settings=new Map(),active=new Map(),peaks=new Map();
const fixture=size=>{const b=Buffer.allocUnsafe(size);for(let i=0;i<size;i++)b[i]=(i*31+(i>>>10))&255;return b;};
const small=fixture(1024*1024),large=fixture(8*1024*1024),huge=fixture(20*1024*1024);
const digest=b=>createHash('sha256').update(b).digest('hex');
const exists=async f=>{try{await access(f);return true;}catch{return false;}};
const assert=(value,label)=>{if(!value)throw Error(label);checks.push(label);console.log('PASS',label);};
const run=(exe,args,env={})=>new Promise((resolve,reject)=>{const p=spawn(exe,args,{windowsHide:true,stdio:'inherit',env:{...process.env,...env}});const timeout=setTimeout(()=>{p.kill();reject(Error('Download check timed out'));},60000);p.on('error',reject);p.on('exit',code=>{clearTimeout(timeout);resolve(code);});});
const server=createServer((req,res)=>{
 const name=new URL(req.url,'http://127.0.0.1').pathname,cfg=settings.get(name);
 if(!cfg){res.writeHead(404).end();return;}
 const data=cfg.data??large,match=/^bytes=(\d+)-(\d+)$/.exec(req.headers.range??''),ranged=!!match&&!cfg.ignoreRange;
 let start=ranged?Number(match[1]):0,end=ranged?Number(match[2]):data.length-1;
 const entry={name,range:req.headers.range??'',ifRange:req.headers['if-range']??'',start,end,sent:0};requests.push(entry);
 if(cfg.failures>0){cfg.failures--;res.writeHead(cfg.failureStatus??503).end();return;}
 if(cfg.rejectRange&&match){res.writeHead(416).end();return;}
 if(cfg.rejectParallel&&ranged&&end>0){res.writeHead(503).end();return;}
 if(cfg.changedRange&&ranged&&end>0){start=0;end=data.length-1;}
 const isPartial=ranged&&!(cfg.changedRange&&end>0),headers={'Content-Length':end-start+1,'Content-Type':'application/octet-stream'};
 if(!cfg.noValidator)headers.ETag=cfg.etag??'"fixture-v1"';
 if(isPartial)headers['Content-Range']=`bytes ${start}-${cfg.badRange?end+1:end}/${data.length}`;
 res.writeHead(isPartial?206:200,headers);
 if(end===start){entry.sent=1;res.end(data.subarray(start,start+1));return;}
 active.set(name,(active.get(name)??0)+1);peaks.set(name,Math.max(peaks.get(name)??0,active.get(name)));
 let cursor=start,timer;const interrupted=cfg.interrupt&&!cfg.interrupted&&ranged&&start>=data.length/2;
 if(interrupted)cfg.interrupted=true;
 const send=()=>{
  if(res.destroyed)return;
  const stop=Math.min(cursor+65536,end+1);res.write(data.subarray(cursor,stop));entry.sent+=stop-cursor;cursor=stop;
  if(interrupted&&entry.sent>=262144){res.destroy();return;}
  if(cursor>end){res.end();return;}timer=setTimeout(send,cfg.delay??8);
 };
 res.on('close',()=>{clearTimeout(timer);active.set(name,(active.get(name)??1)-1);});send();
});
await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));const base=`http://127.0.0.1:${server.address().port}`;
const compiler='C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe';
const net10=process.argv.includes('--net10'),harness=path.join(root,net10?'bin/Release/net10.0-windows/DownloadChecks.dll':'DownloadChecks.exe');
async function download(name,cfg,options={}) {
 settings.set('/'+name,cfg);const folder=path.join(root,options.caseName??name);await mkdir(folder,{recursive:true});
 const target=path.join(folder,options.target??'component.bin'),result=path.join(folder,'result-'+Date.now()+'.json');
 if(options.old)await writeFile(target,options.old);
 const data=cfg.data??large,sha=options.sha??digest(data),before=requests.length;
 const args=[base+'/'+name,String(data.length),sha,target,result,String(options.cancel??0)];
 const code=await run(net10?'dotnet':harness,net10?[harness,...args]:args,{INKSTONE_DOWNLOAD_CACHE_DIR:path.join(folder,'cache')});
 const report=JSON.parse(await readFile(result,'utf8'));if(code!==report.status)throw Error('Harness status mismatch');
 if(code===0)assert(digest(await readFile(target))===sha,name+' output matches the pinned SHA-256');
 return {...report,target,folder,requests:requests.slice(before),cache:path.join(folder,'cache',sha)};
}
try {
 if(net10){
  const escape=s=>s.replaceAll('&','&amp;').replaceAll('"','&quot;');
  const project=path.join(root,'DownloadChecks.csproj');
  await writeFile(project,`<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include="${escape(path.resolve('tests/Download.Checks.cs'))}"/><Compile Include="${escape(path.resolve('installer/OnDemandComponents.cs'))}"/></ItemGroup></Project>`);
  assert(await run('node',['scripts/dotnet.mjs','build',project,'-c','Release','--ignore-failed-sources'])===0,'shared .NET 10 downloader compiles');
 }else assert(await run(compiler,['/nologo','/target:exe','/codepage:65001','/out:'+harness,'/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll',path.resolve('tests/Download.Checks.cs'),path.resolve('installer/OnDemandComponents.cs')])===0,'shared .NET Framework downloader compiles');
 const a=await download('small',{data:small,delay:0});assert(a.status===0&&a.requests.length===1&&a.progress===100,'small files download directly without a range probe');
 const cached=await download('small',settings.get('/small'));assert(cached.requests.length===0,'verified installed files make no download requests');
 const p=await download('parallel',{delay:10});assert(p.status===0&&peaks.get('/parallel')>=2&&p.requests.filter(r=>r.range&&r.end>r.start).length===2,'8 MiB uses two simultaneous nonoverlapping parts');
 const four=await download('four',{data:huge,delay:1});assert(four.status===0&&peaks.get('/four')>=4,'20 MiB uses four simultaneous parts');
 const single=await download('single',{ignoreRange:true,delay:10});assert(single.status===0&&single.requests.filter(r=>!r.range).length===1,'servers ignoring Range fall back to a full single connection');
 const speedup=single.elapsedMs/p.elapsedMs;assert(speedup>1.25,'parallel transfer improves the controlled per-connection bottleneck');
 const retry=await download('interrupt',{interrupt:true,delay:3});assert(retry.status===0&&retry.requests.some(r=>r.start>large.length/2),'interrupted part resumes at its saved offset during automatic retry');
 assert(retry.requests.filter(r=>r.start===0&&r.end>0).length===1,'a completed part is not downloaded again when another part retries');
 const c=await download('resume',{delay:20},{cancel:350});assert(c.status===2&&!await exists(c.target)&&await exists(c.cache),'cancelled parallel transfer keeps resumable data without activating a target');
 const saved=(await Promise.all((await readdir(c.cache)).filter(n=>n.startsWith('part-')).map(async n=>({name:n,bytes:(await stat(path.join(c.cache,n))).size}))));assert(saved.some(p=>p.bytes>0),'partial bytes are durably saved for the next process');
 const resumed=await download('resume',{delay:1},{target:'resumed.bin'});assert(resumed.status===0&&resumed.requests.some(r=>r.start>0&&r.start!==large.length/2),'a new process and destination resume existing content-hash cache');assert(!await exists(resumed.cache),'successful activation removes resumable chunk cache');
 const sc=await download('small-resume',{data:small,delay:40},{cancel:300});assert(sc.status===2,'small single-connection transfer can be cancelled');
 const sr=await download('small-resume',{data:small,delay:0});assert(sr.status===0&&sr.requests.length===1&&sr.requests[0].start>0&&sr.requests[0].ifRange==='"fixture-v1"','small-file retry resumes with Range and If-Range');
 const lc=await download('large-single-resume',{ignoreRange:true,delay:20},{cancel:350});assert(lc.status===2,'large fallback transfer saves its single-connection partial data');
 const lr=await download('large-single-resume',{delay:0});assert(lr.status===0&&lr.requests.length===1&&lr.requests[0].start>0,'large single-connection transfer resumes without discarding its saved prefix');
 const fc=await download('fully-cached',{delay:0},{cancel:-1});assert(fc.status===2&&!await exists(fc.target),'cancelling before verification never activates a complete but unverified download');
 const fr=await download('fully-cached',{failures:99});assert(fr.status===0&&fr.requests.length===0,'fully received chunks verify and activate offline without another request');
 const ec=await download('etag-change',{delay:20},{cancel:300});assert(ec.status===2,'ETag replacement fixture retains a previous partial transfer');
 const er=await download('etag-change',{etag:'"fixture-v2"',delay:0});assert(er.status===0&&er.requests.filter(r=>r.end>0).every(r=>r.start===0||r.start===large.length/2),'changed ETag discards stale partial bytes before restarting');
 for(const [name,cfg] of [['bad-range',{badRange:true}],['range-rejected',{rejectRange:true}],['changed-range',{changedRange:true}]]){
  const result=await download(name,{...cfg,delay:0});assert(result.status===0&&result.requests.some(r=>!r.range),name+' safely falls back to a complete download');
 }
 const overload=await download('parallel-rejected',{rejectParallel:true,delay:0});assert(overload.status===0&&overload.requests.some(r=>!r.range),'exhausted parallel retries fall back to a usable single connection');
 const nv=await download('no-validator',{noValidator:true,delay:0});assert(nv.status===0&&!await exists(nv.cache),'fresh range download works without validators and leaves no cache');
 const transient=await download('retry',{data:small,failures:2,delay:0,failureStatus:429});assert(transient.status===0&&transient.requests.length===3,'temporary HTTP failures retry twice then succeed');
 const dead=await download('bounded',{data:small,failures:99});assert(dead.status===4&&dead.requests.length===3&&!await exists(dead.target),'persistent network failure stops after bounded retries');
 const bad=await download('checksum',{delay:0},{sha:'0'.repeat(64),old:'existing-good-file'});assert(bad.status===3&&(await readFile(bad.target,'utf8'))==='existing-good-file'&&!await exists(bad.cache),'checksum mismatch preserves the previous target and discards corrupt chunks');
 if(!net10){
  const setupDir=path.join(root,'setup');await mkdir(setupDir);const payload=path.join(setupDir,'payload.bin'),zip=path.join(setupDir,'core.zip');await writeFile(payload,large);
  assert(await run(path.resolve('tools/7zip/extra/x64/7za.exe'),['a',zip,payload,'-tzip','-mx=0','-bso0','-bsp0'])===0,'isolated core ZIP prepared for installer integration');
  const data=await readFile(zip),manifest=path.join(setupDir,'components.json'),setupHarness=path.join(setupDir,'SetupDownloadChecks.exe'),buildInfo=path.join(setupDir,'Version.cs');settings.set('/setup-core',{data,delay:0});
  await writeFile(buildInfo,`namespace InkstoneSetup { internal static class BuildInfo { internal const string Version="1.0.7", RuntimeVersion="10.0.9", RuntimeSha256="${'0'.repeat(64)}", DecoderSha256="${'0'.repeat(64)}"; } }`);
  await writeFile(manifest,JSON.stringify({schema:1,version:'1.0.7',layout:'on-demand',components:[{id:'core',version:'1.0.7',url:base+'/setup-core',bytes:data.length,sha256:digest(data)}]}));
  assert(await run(compiler,['/nologo','/target:exe','/main:SetupDownloadChecks','/codepage:65001','/out:'+setupHarness,'/resource:'+manifest+',online-components','/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll',...['tests/SetupDownload.Checks.cs','installer/Setup.cs','installer/OnDemandComponents.cs','installer/RuntimeSupport.cs','installer/FileAssociations.cs',buildInfo].map(p=>path.resolve(p))])===0,'actual online setup and shared downloader compile together');
  assert(await run(setupHarness,[path.join(setupDir,'extract')],{INKSTONE_DOWNLOAD_CACHE_DIR:path.join(setupDir,'cache')})===0,'actual setup downloads and extracts a parallel core ZIP with progress callbacks');
 }
 const report={status:'passed',runtime:net10?'net10':'framework',root,checks,controlledBenchmark:{bytes:large.length,parallelMs:p.elapsedMs,singleMs:single.elapsedMs,speedup,description:'Loopback server with equal per-connection throttling; not a public Internet speed guarantee'},requests,published:false,versionChanged:false,virtualMachineUsed:false};
 await writeFile(path.join(root,'report.json'),JSON.stringify(report,null,2));await writeFile(`artifacts/latest-download-check${net10?'-net10':''}.json`,JSON.stringify({root,report:path.join(root,'report.json')},null,2));console.log(JSON.stringify(report.controlledBenchmark));console.log('Verified downloads: '+root);
}finally{server.closeAllConnections();await new Promise(resolve=>server.close(resolve));}
