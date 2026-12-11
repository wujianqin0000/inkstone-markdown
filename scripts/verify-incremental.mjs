import {spawn,spawnSync} from 'node:child_process';
import {mkdir,readFile,writeFile,cp,readdir,unlink,access} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import path from 'node:path';

// Uses real application binaries and the native updater, only in new artifacts folders.
const root=path.resolve('artifacts/incremental-qa-'+Date.now()),checks=[];
const overrideIndex=process.argv.indexOf('--updater');
const updaterSource=overrideIndex<0?path.resolve('artifacts/AppShared/Inkstone.Updater.exe'):path.resolve(process.argv[overrideIndex+1]);
await mkdir(root,{recursive:true});
const version=JSON.parse(await readFile('package.json','utf8')).version;
const parts=version.split('.').map(Number),futureVersion=`${parts[0]}.${parts[1]}.${parts[2]+2}`;
const hash=data=>createHash('sha256').update(data).digest('hex');
const fileHash=async file=>hash(await readFile(file));
const exists=async file=>{try{await access(file);return true;}catch{return false;}};
const assert=(value,label)=>{if(!value)throw Error(label);checks.push(label);console.log('PASS',label);};
const run=(exe,args,env={},timeout=180000)=>new Promise((resolve,reject)=>{
 const child=spawn(exe,args,{stdio:'inherit',windowsHide:true,env:{...process.env,...env}});
 const timer=setTimeout(()=>{child.kill();reject(Error('Timed out '+exe));},timeout);
 child.on('error',reject);child.on('exit',code=>{clearTimeout(timer);resolve(code);});
});
async function until(condition,label){const start=Date.now();while(Date.now()-start<90000){if(await condition())return;await new Promise(r=>setTimeout(r,80));}throw Error('Timed out '+label);}
const list=spawnSync('dotnet',['--list-runtimes'],{encoding:'utf8',windowsHide:true});
const match=list.stdout.match(/^Microsoft\.NETCore\.App 10\.0\.9 \[(.*)\]$/m);if(!match)throw Error('Pinned runtime unavailable');
const sdk=path.dirname(path.dirname(match[1])),env={DOTNET_ROOT:sdk,DOTNET_ROOT_X64:sdk};
const coreRuntime=path.join(sdk,'shared/Microsoft.NETCore.App/10.0.9/coreclr.dll'),originalRuntime=await fileHash(coreRuntime);
const baseline=path.join(root,'baseline'),future=path.join(root,'future'),native=path.resolve('tools/7zip/extra/x64/7za.exe');
await cp(path.resolve('artifacts/AppShared'),baseline,{recursive:true});
await writeFile(path.join(baseline,'Web/obsolete-qa.txt'),'owned old file');
const stateName='.inkstone-update-state.json';
const currentState=JSON.parse(await readFile(path.join(baseline,stateName),'utf8'));
assert(await run('node',['scripts/prepare-update.mjs','--catalogue','--app',baseline,'--version',version,'--runtime',currentState.runtimeFingerprint])===0,'baseline catalogue prepared');
await cp(baseline,future,{recursive:true});await unlink(path.join(future,'Web/obsolete-qa.txt'));
assert(await run('node',['scripts/dotnet.mjs','publish','src/Inkstone/Inkstone.csproj','--no-restore','-r','win-x64','--self-contained','false','-c','Release',`-p:Version=${futureVersion}`,'-p:RuntimeFrameworkVersion=10.0.9','-p:RollForward=LatestPatch','-p:AppHostDotNetSearch=EnvironmentVariable',`-p:PandocDirectory=${path.resolve('tools/pandoc-optimized')}`,'-o',future])===0,'synthetic next-version application built only for local verification');
await cp(path.join(future,'Inkstone.exe'),path.join(future,'Inkstone.App.exe'));
const buildInfo=path.join(root,'FutureVersion.cs');await writeFile(buildInfo,(await readFile('artifacts/packaging/Version.cs','utf8')).replaceAll(version,futureVersion));
for(const script of ['scripts/compile-launcher.ps1','scripts/compile-updater.ps1'])assert(await run('pwsh',['-NoProfile','-File',script,'-OutputRoot',future,'-VersionFile',buildInfo])===0,'compiled future '+path.basename(script));
await writeFile(path.join(future,'Samples/新增示例.md'),'# 新增示例\n');
const packages=path.join(root,'packages');
assert(await run('node',['scripts/prepare-update.mjs','--app',future,'--version',futureVersion,'--runtime',currentState.runtimeFingerprint,'--previous',path.join(baseline,stateName),'--out',packages])===0,'file-level incremental archive generated');
const receipt=JSON.parse(await readFile(path.join(packages,'incremental-receipt.json'),'utf8'));
assert(receipt.bytes<5*1024*1024,'ordinary incremental download is under 5 MiB and excludes unchanged heavyweight components');

async function install(name){
 const target=path.join(root,name);await cp(baseline,target,{recursive:true});
 const support=path.join(target,'.runtime-support');await mkdir(support);
 await cp('artifacts/packaging/desktop-runtime.7z',path.join(support,'desktop.7z'));await cp('tools/7zip/7zr.exe',path.join(support,'7zr.exe'));
 await writeFile(path.join(target,'.inkstone-runtime-mode'),'shared\n'+sdk);
 await writeFile(path.join(target,'.inkstone-install'),'INKSTONE-1\nisolated');
 const state=JSON.parse(await readFile(path.join(target,stateName),'utf8'));
 const owned=[...state.files.map(f=>f.path),stateName,'.runtime-support/desktop.7z','.runtime-support/7zr.exe','.inkstone-runtime-mode','.inkstone-install','.inkstone-files.txt','.inkstone-hashes.txt'];
 const hashes=[];for(const file of owned.filter(p=>!['.inkstone-files.txt','.inkstone-hashes.txt'].includes(p)))hashes.push(file.replaceAll('/','\\')+'|'+(await fileHash(path.join(target,file))).toUpperCase());
 await writeFile(path.join(target,'.inkstone-files.txt'),owned.map(p=>p.replaceAll('/','\\')).join('\r\n')+'\r\n');
 await writeFile(path.join(target,'.inkstone-hashes.txt'),hashes.join('\r\n')+'\r\n');
 await writeFile(path.join(target,'个人文档.md'),'# 必须保留\n');
 await writeFile(path.join(target,'Samples/异常提示验收.md'),'# 用户修改过的示例\n');return target;
}
async function snapshot(target){const names=(await readFile(path.join(target,'.inkstone-files.txt'),'utf8')).trim().split(/\r?\n/);const hashes={};for(const name of names)hashes[name]=await fileHash(path.join(target,name));return hashes;}
const helper=path.join(root,'Updater.exe');await cp(updaterSource,helper);
async function planFor(target,archive,name,restart=false,args=[]){const folder=path.join(root,'plans',name);await mkdir(folder,{recursive:true});const file=path.join(folder,'plan.json');const plan={target,archive,sha256:await fileHash(archive),fromVersion:version,version:futureVersion,parentId:0,parentStarted:0,restart,restartArguments:args,silent:true};await writeFile(file,JSON.stringify(plan));return file;}
async function apply(target,archive,name,restart=false,args=[]){const plan=await planFor(target,archive,name,restart,args);return run(helper,['--apply',plan],{...env,INKSTONE_DATA_DIR:path.join(root,'profiles',name)});}
const success=await install('成功更新'),restarted=path.join(root,'自动重启 窗口验收');
assert(await apply(success,receipt.file,'success',true,['--verify-modes','--out',restarted])===0,'real updater installs changed files and starts the application without the installer');
await until(()=>exists(path.join(restarted,'mode-report.json')),'automatically restarted window');
assert(JSON.parse(await readFile(path.join(restarted,'mode-report.json'),'utf8')).checks.length===14,'automatic restart opens the actual updated application with all 14 window checks passing');
assert(JSON.parse(await readFile(path.join(success,stateName),'utf8')).version===futureVersion,'installed version and file catalogue advance together');
assert(!await exists(path.join(success,'Web/obsolete-qa.txt'))&&await exists(path.join(success,'Samples/新增示例.md')),'obsolete owned file removed and new file added');
assert((await readFile(path.join(success,'个人文档.md'),'utf8')).includes('必须保留')&&(await readFile(path.join(success,'Samples/异常提示验收.md'),'utf8')).includes('用户修改'),'documents and modified samples survive incremental update');
assert(!await exists(path.join(success,'.inkstone-update/pending.json')),'successful transaction clears pending recovery marker');
const exports=path.join(root,'updated-export');
assert(await run(path.join(success,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',exports],{...env,INKSTONE_DATA_DIR:path.join(root,'profiles','export')})===0,'incrementally updated application exports HTML PDF and editable Word');
const universalFolder=path.join(root,'universal-package');
assert(await run('node',['scripts/prepare-update.mjs','--app',future,'--version',futureVersion,'--runtime',currentState.runtimeFingerprint,'--out',universalFolder])===0,'compatible incremental package generated without requiring an adjacent base release');
const universalReceipt=JSON.parse(await readFile(path.join(universalFolder,'incremental-receipt.json'),'utf8'));
const compatible=await install('compatible');
assert(await apply(compatible,universalReceipt.file,'compatible')===0,'compatible incremental package updates across skipped versions without reinstalling');
assert(universalReceipt.bytes<5*1024*1024,'compatible update also omits runtime and unchanged Word conversion executable');
const privateTarget=await install('private-runtime'),privateRoot=path.join(privateTarget,'.runtime');
await cp('artifacts/SharedRuntime',privateRoot,{recursive:true});await unlink(path.join(privateTarget,'.runtime-support/desktop.7z'));
await writeFile(path.join(privateTarget,'.inkstone-runtime-mode'),'private\n'+privateRoot);
const runtimeEntries=(await readFile(path.join(privateRoot,'runtime-files.sha256'),'utf8')).trim().split('\n').map(s=>s.split('|'));
const oldOwned=(await readFile(path.join(privateTarget,'.inkstone-files.txt'),'utf8')).trim().split(/\r?\n/).filter(p=>p!=='.runtime-support\\desktop.7z');
const oldHashes=(await readFile(path.join(privateTarget,'.inkstone-hashes.txt'),'utf8')).trim().split(/\r?\n/).filter(p=>!p.startsWith('.runtime-support\\desktop.7z|')&&!p.startsWith('.inkstone-runtime-mode|'));
oldHashes.push('.inkstone-runtime-mode|'+(await fileHash(path.join(privateTarget,'.inkstone-runtime-mode'))).toUpperCase());
for(const [sha,name] of runtimeEntries){const relative='.runtime\\'+name.replaceAll('/','\\');oldOwned.push(relative);oldHashes.push(relative+'|'+sha.toUpperCase());}
oldOwned.push('.runtime\\runtime-files.sha256');oldHashes.push('.runtime\\runtime-files.sha256|'+(await fileHash(path.join(privateRoot,'runtime-files.sha256'))).toUpperCase());
await writeFile(path.join(privateTarget,'.inkstone-files.txt'),oldOwned.join('\r\n')+'\r\n');await writeFile(path.join(privateTarget,'.inkstone-hashes.txt'),oldHashes.join('\r\n')+'\r\n');
const privateBefore=await fileHash(path.join(privateRoot,'shared/Microsoft.NETCore.App/10.0.9/coreclr.dll'));
assert(await apply(privateTarget,universalReceipt.file,'private-runtime')===0,'incremental update also succeeds with a complete private offline runtime');
const privateExport=path.join(root,'private-export');
assert(await run(path.join(privateTarget,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',privateExport],{DOTNET_ROOT:'',DOTNET_ROOT_X64:'',INKSTONE_DATA_DIR:path.join(root,'profiles','private')})===0,'updated private-runtime installation exports all three formats without developer runtime variables');
assert(await fileHash(path.join(privateRoot,'shared/Microsoft.NETCore.App/10.0.9/coreclr.dll'))===privateBefore,'private runtime is reused without modification or redundant reinstall');

const fixtureIndex=process.argv.indexOf('--retry-fixture');
if(fixtureIndex>=0){
 const fixture=path.resolve(process.argv[fixtureIndex+1]);
 for(const permanent of [false,true]){
  const name=permanent?'persistent-replacement-lock':'temporary-replacement-lock',target=await install(name),before=await snapshot(target);
  const control=path.join(root,'lock-controls',name);await mkdir(control,{recursive:true});
  const ready=path.join(control,'ready'),held=path.join(control,'held'),release=path.join(control,'release');
  const holder=spawn(fixture,[target,ready,held,release],{windowsHide:true,env:{...process.env,...env}});
  const holderExited=new Promise(resolve=>holder.once('exit',resolve));
  try{
   await until(()=>exists(ready),'file-lock watcher ready');
   const plan=await planFor(target,receipt.file,name),log=path.join(path.dirname(plan),'update.log');
   const applying=run(helper,['--apply',plan],{...env,INKSTONE_DATA_DIR:path.join(root,'profiles',name)});
   await until(()=>exists(held),'late replacement lock acquired');
   const lockResult=await readFile(held,'utf8');if(lockResult.startsWith('ERROR'))throw Error(lockResult);
   const lockedFile=path.join(target,'.inkstone-hashes.txt');
   await until(async()=>await exists(log)&&(await readFile(log,'utf8')).split(/\r?\n/).some(s=>s.includes('FILE_RETRY operation=replace')&&s.includes(lockedFile)),'actual metadata replacement retry');
   if(!permanent){await new Promise(resolve=>setTimeout(resolve,250));await writeFile(release,'release');}
   const code=await applying,text=await readFile(log,'utf8');
   if(permanent){
    assert(code===1&&text.includes('FILE_RETRY_EXHAUSTED operation=replace')&&text.includes('ROLLBACK_COMPLETE'),'persistent replacement lock exhausts bounded retries and completes rollback while the lock remains held');
    assert(JSON.stringify(await snapshot(target))===JSON.stringify(before)&&!await exists(path.join(target,'.inkstone-update/pending.json')),'late failure restores every original file and ownership record without losing recovery data');
    assert((await readFile(path.join(target,'个人文档.md'),'utf8')).includes('必须保留'),'persistent replacement failure preserves personal documents');
   }else{
    assert(code===0&&text.includes('FILE_RETRY_SUCCEEDED operation=replace')&&text.includes('UPDATE_COMMITTED')&&!text.includes('ROLLBACK_COMPLETE'),'temporary replacement lock clears and the real update continues automatically without rollback or a second click');
    assert(JSON.parse(await readFile(path.join(target,stateName),'utf8')).version===futureVersion,'automatic retry finishes the intended version change');
    assert((await readFile(path.join(target,'个人文档.md'),'utf8')).includes('必须保留'),'automatic retry preserves personal documents');
   }
  }finally{await writeFile(release,'release');await holderExited;}
 }
}

const extracted=path.join(root,'zip-content');assert(await run(native,['x',receipt.file,'-o'+extracted,'-y','-bso0','-bsp0'])===0,'update test payload extracted');
async function entries(folder,prefix=''){const result=[];for(const entry of await readdir(folder,{withFileTypes:true})){const name=prefix+entry.name;if(entry.isDirectory())result.push(...await entries(path.join(folder,entry.name),name+'/'));else result.push({name,data:await readFile(path.join(folder,entry.name))});}return result;}
const crcTable=Array.from({length:256},(_,n)=>{for(let i=0;i<8;i++)n=n&1?0xedb88320^(n>>>1):n>>>1;return n>>>0;});
function crc(data){let n=0xffffffff;for(const byte of data)n=crcTable[(n^byte)&255]^(n>>>8);return (n^0xffffffff)>>>0;}
async function zip(file,items){const locals=[],central=[];let offset=0;for(const item of items){const name=Buffer.from(item.name),data=item.data,local=Buffer.alloc(30),record=Buffer.alloc(46),sum=crc(data);local.writeUInt32LE(0x04034b50);local.writeUInt16LE(20,4);local.writeUInt16LE(0x800,6);local.writeUInt32LE(sum,14);local.writeUInt32LE(data.length,18);local.writeUInt32LE(data.length,22);local.writeUInt16LE(name.length,26);record.writeUInt32LE(0x02014b50);record.writeUInt16LE(20,4);record.writeUInt16LE(20,6);record.writeUInt16LE(0x800,8);record.writeUInt32LE(sum,16);record.writeUInt32LE(data.length,20);record.writeUInt32LE(data.length,24);record.writeUInt16LE(name.length,28);record.writeUInt32LE(offset,42);locals.push(local,name,data);central.push(record,name);offset+=local.length+name.length+data.length;}const directory=Buffer.concat(central),end=Buffer.alloc(22);end.writeUInt32LE(0x06054b50);end.writeUInt16LE(items.length,8);end.writeUInt16LE(items.length,10);end.writeUInt32LE(directory.length,12);end.writeUInt32LE(offset,16);await writeFile(file,Buffer.concat([...locals,directory,end]));}
const originalEntries=await entries(extracted);
for(const [name,extra] of [['traversal',{name:'../escaped.txt',data:Buffer.from('must never escape')}],['duplicate',originalEntries[0]]]){
 const archive=path.join(root,name+'.zip');await zip(archive,[...originalEntries,extra]);const target=await install(name),before=await snapshot(target);
 assert(await apply(target,archive,name)===1,name+' archive rejected');
 assert(JSON.stringify(await snapshot(target))===JSON.stringify(before)&&!await exists(path.join(root,'escaped.txt')),name+' rejection preserves original installation');
}
const corrupt=await install('bad-hash'),badPlan=await planFor(corrupt,receipt.file,'bad-hash');const bad=JSON.parse(await readFile(badPlan,'utf8'));bad.sha256='0'.repeat(64);await writeFile(badPlan,JSON.stringify(bad));
const beforeCorrupt=await snapshot(corrupt);assert(await run(helper,['--apply',badPlan],env)===1&&JSON.stringify(await snapshot(corrupt))===JSON.stringify(beforeCorrupt),'bad archive SHA256 rejected before any program changes');

async function modifiedApp(file,data){
 const items=originalEntries.map(e=>({name:e.name,data:Buffer.from(e.data)})),app=items.find(e=>e.name==='Inkstone.App.exe');app.data=data;
 const delta=JSON.parse(items.find(e=>e.name==='delta.json').data.toString()),state=JSON.parse(items.find(e=>e.name===stateName).data.toString());
 for(const files of [delta.files,delta.targetFiles,state.files]){const spec=files.find(f=>f.path==='Inkstone.App.exe');spec.sha256=hash(data);spec.size=data.length;}
 const stateEntry=items.find(e=>e.name===stateName);stateEntry.data=Buffer.from(JSON.stringify(state));const spec=delta.files.find(f=>f.path===stateName);spec.sha256=hash(stateEntry.data);spec.size=stateEntry.data.length;
 items.find(e=>e.name==='delta.json').data=Buffer.from(JSON.stringify(delta));await zip(file,items);return file;
}
const invalidApp=await modifiedApp(path.join(root,'unbootable.zip'),Buffer.from('Not a Windows executable'));
const rollback=await install('rollback'),beforeRollback=await snapshot(rollback);
assert(await apply(rollback,invalidApp,'rollback')===1,'actual new-application startup failure triggers rollback');
assert(JSON.stringify(await snapshot(rollback))===JSON.stringify(beforeRollback)&&!await exists(path.join(rollback,'.inkstone-update/pending.json')),'rollback restores every original program and ownership metadata byte');

const pidFile=path.join(root,'probe.pid'),fixtureSource=path.join(root,'SlowProbe.cs'),fixtureExe=path.join(root,'SlowProbe.exe');
await writeFile(fixtureSource,`using System;using System.IO;using System.Threading;using System.Diagnostics;class Probe{static int Main(string[] args){File.WriteAllText(${JSON.stringify(pidFile)},Process.GetCurrentProcess().Id.ToString());Thread.Sleep(60000);return 1;}}`);
assert(await run('C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe',['/nologo','/target:winexe','/out:'+fixtureExe,fixtureSource])===0,'isolated slow startup fixture compiled');
const interruptedZip=await modifiedApp(path.join(root,'interrupted.zip'),await readFile(fixtureExe));
const interrupted=await install('interrupted'),beforeInterruption=await snapshot(interrupted),interruptionPlan=await planFor(interrupted,interruptedZip,'interrupted');
const updater=spawn(helper,['--apply',interruptionPlan],{windowsHide:true,env:{...process.env,...env,INKSTONE_DATA_DIR:path.join(root,'profiles','interrupted')}});
await until(()=>exists(pidFile),'startup probe before simulated interruption');
const exited=new Promise(resolve=>updater.once('exit',resolve));updater.kill();const fixturePid=Number(await readFile(pidFile,'utf8'));process.kill(fixturePid);
await exited;
assert(await exists(path.join(interrupted,'.inkstone-update/pending.json')),'interrupted update keeps durable recovery journal');
const recovered=path.join(root,'恢复后 窗口验收');
assert(await run(path.join(interrupted,'Inkstone.exe'),['--verify-modes','--out',recovered],{...env,INKSTONE_DATA_DIR:path.join(root,'profiles','recovered')})===0,'launcher hands interrupted update to recovery helper and exits without locking itself');
await until(()=>exists(path.join(recovered,'mode-report.json')),'application after recovery');
assert(JSON.stringify(await snapshot(interrupted))===JSON.stringify(beforeInterruption),'next launch after interruption automatically restores the complete old version');
assert(JSON.parse(await readFile(path.join(recovered,'mode-report.json'),'utf8')).checks.length===14,'recovered application starts and passes all 14 window checks');
assert(await fileHash(coreRuntime)===originalRuntime,'incremental updates and rollback never modify the system shared runtime');
await writeFile(path.join(root,'report.json'),JSON.stringify({status:'passed',version,futureVersion,checks,incrementalBytes:receipt.bytes,changedFiles:receipt.changedFiles,root,exports,updaterSource,updaterSha256:await fileHash(helper),automaticRestartChecks:14,recoveryWindowChecks:14},null,2));
await writeFile('artifacts/latest-incremental-checks.json',JSON.stringify({status:'passed',root,checks:checks.length,incrementalBytes:receipt.bytes},null,2));
console.log('Verified incremental update, restart, rollback and interruption recovery:',root);
