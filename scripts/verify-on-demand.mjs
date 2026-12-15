import {createServer} from 'node:http';
import {createReadStream} from 'node:fs';
import {readFile,writeFile,readdir,mkdir,stat,access,cp} from 'node:fs/promises';
import {spawn} from 'node:child_process';
import {createHash} from 'node:crypto';
import path from 'node:path';
const build=path.resolve(process.argv[2]??''),receipt=JSON.parse(await readFile(path.join(build,'build-receipt.json'),'utf8'));
if(receipt.mode!=='on-demand')throw Error('Use an on-demand build');
const catalogue=JSON.parse(await readFile(path.join(build,'core/components.json'),'utf8')),base=new URL(catalogue.components[0].url);
if(base.protocol!=='http:'||base.hostname!=='127.0.0.1')throw Error('Build local QA with a loopback BaseUrl');
const root=path.resolve('artifacts/on-demand-check-'+Date.now());await mkdir(root);
const checks=[],requests=[],assert=(v,s)=>{if(!v)throw Error(s);checks.push(s);console.log('PASS',s);};
const exists=async f=>{try{await access(f);return true;}catch{return false;}};
const hash=async f=>createHash('sha256').update(await readFile(f)).digest('hex');
const env={...process.env,DOTNET_ROOT:'C:\\Users\\28226\\Documents\\Codex\\.dotnet',DOTNET_ROOT_X64:'C:\\Users\\28226\\Documents\\Codex\\.dotnet',INKSTONE_DOWNLOAD_CACHE_DIR:path.join(root,'download-cache')};
const run=(exe,args,extra={},timeout=180000)=>new Promise((resolve,reject)=>{const p=spawn(exe,args,{windowsHide:true,stdio:'inherit',env:{...env,...extra}});const timer=setTimeout(()=>{p.kill();reject(Error('Timed out '+exe));},timeout);p.on('error',reject);p.on('exit',code=>{clearTimeout(timer);resolve(code);});});
const fixture=Buffer.from('inkstone-component-fixture');let retryFailed=false,wordFailed=false,offline=false;
const assets=new Map((await readdir(receipt.assets)).map(n=>['/'+n,path.join(receipt.assets,n)]));
const server=createServer(async(req,res)=>{
 const name=new URL(req.url,'http://127.0.0.1').pathname;requests.push(name);
 if(offline){res.writeHead(503).end();return;}
 if(name==='/retry.bin'&&!retryFailed){retryFailed=true;res.writeHead(503).end();return;}
 if(name.includes('Pandoc-')&&!wordFailed){wordFailed=true;res.writeHead(503).end();return;}
 if(name==='/fixture.bin'||name==='/retry.bin'){res.writeHead(200,{'Content-Length':fixture.length});res.end(fixture);return;}
 if(name==='/slow.bin'){res.writeHead(200,{'Content-Length':262144});const timer=setInterval(()=>res.write(Buffer.alloc(1024)),30);res.on('close',()=>clearInterval(timer));return;}
 const file=assets.get(name);if(!file){res.writeHead(404).end();return;}
 res.writeHead(200,{'Content-Length':(await stat(file)).size});createReadStream(file).pipe(res);
});
await new Promise(resolve=>server.listen(Number(base.port),'127.0.0.1',resolve));
try {
 const harness=path.join(root,'ComponentChecks.exe'),compiler='C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe';
 assert(await run(compiler,['/nologo','/target:exe','/main:ComponentChecks','/codepage:65001','/out:'+harness,'/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Core.dll',...['tests/Components.Checks.cs','installer/OnDemandComponents.cs','installer/RuntimeSupport.cs',path.join(build,'Version.cs')].map(p=>path.resolve(p))])===0,'component integration harness compiled');
 assert(await run(harness,['checks',path.join(root,'checks'),base.origin])===0,'download integrity retry cancellation and archive safety checks pass');
 assert(requests.filter(p=>p==='/fixture.bin').length===2&&requests.filter(p=>p==='/retry.bin').length===2,'cache reuse and bounded HTTP retry verified by request counts');
 const target=path.join(root,'installed');
 assert(await run(receipt.installer,['--silent','--no-register','--target',target])===0,'tiny bootstrap installs only the verified core');
 assert(!await exists(path.join(target,'Tools/pandoc/pandoc.exe'))&&!await exists(path.join(target,'.runtime-support/desktop.7z'))&&!await exists(path.join(target,'.runtime')),'fresh installation omits Word and runtime payloads');
 assert(await run(path.join(target,'Inkstone.exe'),['--verify-modes','--out',path.join(root,'reading')],{INKSTONE_DATA_DIR:path.join(root,'reading-profile')})===0,'real reading and editing window works with existing shared components');
 assert(requests.filter(p=>/Pandoc-|Desktop-|WebView2/.test(p)).length===0,'reading does not download Word or duplicate existing runtime components');
 const beforeWord=requests.length;
 assert(await run(path.join(target,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'first-export')],{INKSTONE_DATA_DIR:path.join(root,'first-export-profile')})===0,'first actual Word export downloads its component then exports all formats');
 assert(requests.slice(beforeWord).filter(p=>p.includes('Pandoc-')).length===2,'real Word component download retries one controlled HTTP failure');
 assert(!await exists(path.join(target,'.components',`pandoc-${catalogue.components.find(c=>c.id==='pandoc').sha256.slice(0,16)}.7z`)),'Word archive removed after verified extraction');
 const beforePrivate=requests.length;
 assert(await run(harness,['private',target])===0,'missing private runtime downloads and prepares correctly');
 assert(requests.slice(beforePrivate).some(p=>p.includes('Desktop-'))&&!await exists(path.join(target,'.runtime-support/desktop.7z')),'complete private runtime is retained without its duplicate archive');
 assert(await run(harness,['repair-runtime',target])===0,'runtime corruption and interrupted activation both recover');
 offline=true;const beforeOffline=requests.length;
 assert(await run(path.join(target,'Inkstone.App.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'offline-export')],{DOTNET_ROOT:path.join(target,'.runtime'),DOTNET_ROOT_X64:path.join(target,'.runtime'),INKSTONE_DATA_DIR:path.join(root,'offline-profile')})===0,'cached Word and private runtime export HTML PDF and Word offline');
 assert(requests.length===beforeOffline,'cached component use makes no network requests');
 offline=false;assert(await run(harness,['repair-word',target])===0,'damaged cached Word component is detected and repaired');
 const future=path.join(root,'future'),parts=receipt.version.split('.').map(Number),futureVersion=`${parts[0]}.${parts[1]}.${parts[2]+2}`;
 await cp(receipt.core,future,{recursive:true});
 const dotnet=path.join(env.DOTNET_ROOT,'dotnet.exe');
 assert(await run(dotnet,['publish',path.resolve('src/Inkstone/Inkstone.csproj'),'--no-restore','-r','win-x64','--self-contained','false','-c','Release',`-p:Version=${futureVersion}`,'-p:RuntimeFrameworkVersion=10.0.9','-p:RollForward=LatestPatch','-p:AppHostDotNetSearch=EnvironmentVariable',`-p:PandocDirectory=${path.join(build,'empty-pandoc')}`,'-o',future])===0,'synthetic future core built only inside QA artifacts');
 await cp(path.join(future,'Inkstone.exe'),path.join(future,'Inkstone.App.exe'));
 const versionFile=path.join(root,'FutureVersion.cs');await writeFile(versionFile,(await readFile(path.join(build,'Version.cs'),'utf8')).replaceAll(receipt.version,futureVersion));
 for(const script of ['scripts/compile-launcher.ps1','scripts/compile-updater.ps1'])assert(await run('pwsh',['-NoProfile','-File',script,'-OutputRoot',future,'-VersionFile',versionFile])===0,'future native update component built');
 const futureCatalogue=JSON.parse(await readFile(path.join(future,'components.json'),'utf8'));futureCatalogue.version=futureVersion;await writeFile(path.join(future,'components.json'),JSON.stringify(futureCatalogue));
 const packages=path.join(root,'future-packages');
 assert(await run('node',['scripts/prepare-update.mjs','--app',future,'--version',futureVersion,'--runtime',receipt.runtimeFingerprint,'--previous',path.join(target,'.inkstone-update-state.json'),'--out',packages])===0,'on-demand incremental package generated');
 const delta=JSON.parse(await readFile(path.join(packages,'incremental-receipt.json'),'utf8')),word=catalogue.components.find(c=>c.id==='pandoc');
 const cachedWord=path.join(target,'.components',`pandoc-${word.version}-${word.entrySha256.slice(0,16)}`,'pandoc.exe'),wordHash=await hash(cachedWord);
 const helper=path.join(root,'Updater.exe');await cp(path.join(target,'Inkstone.Updater.exe'),helper);
 const restarted=path.join(root,'updated-modes'),plan=path.join(root,'update-plan.json');
 await writeFile(plan,JSON.stringify({target,archive:delta.file,sha256:delta.sha256,fromVersion:receipt.version,version:futureVersion,parentId:0,parentStarted:0,restart:true,restartArguments:['--verify-modes','--out',restarted],silent:true}));
 offline=true;const beforeUpdate=requests.length;
 assert(await run(helper,['--apply',plan],{INKSTONE_DATA_DIR:path.join(root,'update-profile')})===0,'on-demand installation incrementally updates without the installer');
 for(let n=0;n<450&&!await exists(path.join(restarted,'mode-report.json'));n++)await new Promise(r=>setTimeout(r,100));
 assert(JSON.parse(await readFile(path.join(restarted,'mode-report.json'),'utf8')).checks.length===14&&await hash(cachedWord)===wordHash&&requests.length===beforeUpdate,'incremental restart preserves cached Word and needs no component download');
 assert(await run(path.join(target,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'updated-export')],{INKSTONE_DATA_DIR:path.join(root,'updated-export-profile')})===0,'incrementally updated app exports all formats offline');
 offline=false;
 await writeFile(path.join(target,'个人文档.md'),'# 保留个人文档');
 assert(await run(path.join(target,'Uninstall.exe'),['--silent'])===0,'uninstaller accepts the isolated on-demand installation');
 for(let n=0;n<100&&await exists(path.join(target,'Inkstone.exe'));n++)await new Promise(r=>setTimeout(r,100));
 assert(!await exists(path.join(target,'Inkstone.exe'))&&!await exists(path.join(target,'.runtime'))&&!await exists(path.join(target,'.components')),'uninstall removes prepared runtime and Word cache');
 assert((await readFile(path.join(target,'个人文档.md'),'utf8')).includes('保留个人文档'),'uninstall preserves personal documents');
 const legacy=path.join(root,'legacy-upgrade');await cp('artifacts/release-v1.0.7-qa/upgrade-from-v106',legacy,{recursive:true});await writeFile(path.join(legacy,'个人文档.md'),'# 保留旧版文档');
 assert(await run(receipt.installer,['--silent','--no-register','--target',legacy])===0,'old complete installation migrates to on-demand layout');
 assert(!await exists(path.join(legacy,'Tools/pandoc/pandoc.exe'))&&!await exists(path.join(legacy,'.runtime-support/desktop.7z'))&&(await readFile(path.join(legacy,'个人文档.md'),'utf8')).includes('保留旧版文档'),'migration removes obsolete heavy payloads while retaining documents');
 const report={status:'passed',root,build,checks,requests,installerBytes:receipt.installerBytes,coreBytes:receipt.coreBytes,coreInstalledBytes:receipt.coreInstalledBytes,published:false,virtualMachineUsed:false,firstExport:path.join(root,'first-export'),offlineExport:path.join(root,'offline-export')};
 await writeFile(path.join(root,'report.json'),JSON.stringify(report,null,2));await writeFile('artifacts/latest-on-demand-check.json',JSON.stringify({root,report:path.join(root,'report.json')},null,2));console.log('Verified on-demand components: '+root);
} finally {server.closeAllConnections();await new Promise(resolve=>server.close(resolve));}
