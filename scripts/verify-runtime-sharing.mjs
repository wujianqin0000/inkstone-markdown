import {spawn,spawnSync} from 'node:child_process';
import {mkdir,writeFile,readFile,access,readdir,stat} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import path from 'node:path';
const root=path.resolve('artifacts/runtime-sharing-'+Date.now()),checks=[];
await mkdir(root,{recursive:true});
const assert=(value,name)=>{if(!value)throw Error(name);checks.push(name);console.log('PASS',name)};
const exists=async file=>{try{await access(file);return true}catch{return false}};
const hash=async file=>createHash('sha256').update(await readFile(file)).digest('hex');
const listed=spawnSync('dotnet',['--list-runtimes'],{encoding:'utf8',windowsHide:true});
const match=listed.stdout.split(/\r?\n/).map(s=>s.match(/^Microsoft\.NETCore\.App 10\.0\.9 \[(.*)\]$/)).find(Boolean);
if(!match)throw Error('Pinned SDK runtime unavailable for shared runtime verification');
const sdk=path.dirname(path.dirname(match[1]));
const sharedEnv={DOTNET_ROOT:sdk,DOTNET_ROOT_X64:sdk,INKSTONE_DATA_DIR:path.join(root,'profile')};
const privateEnv={DOTNET_ROOT:'',DOTNET_ROOT_X64:'',INKSTONE_DATA_DIR:path.join(root,'profile-private')};
const version=JSON.parse(await readFile('package.json','utf8')).version;
const installer=path.resolve(`dist/墨阅Markdown-${version}-安装程序.exe`);
const baseline=path.resolve('artifacts/runtime-baseline-installer.exe');
const shared=path.join(root,'共享 安装'),upgraded=path.join(root,'升级 安装');
function run(file,args,extra){return new Promise((resolve,reject)=>{const child=spawn(file,args,{stdio:'inherit',windowsHide:true,env:{...process.env,...extra}});const timer=setTimeout(()=>{child.kill();reject(Error('Process timed out '+path.basename(file)))},240000);child.on('error',reject);child.on('exit',code=>{clearTimeout(timer);resolve(code)})});}
async function bytes(folder){let total=0;for(const entry of await readdir(folder,{withFileTypes:true})){const file=path.join(folder,entry.name);if(entry.isDirectory())total+=await bytes(file);else total+=(await stat(file)).size;}return total;}
const core=path.join(sdk,'shared/Microsoft.NETCore.App/10.0.9/coreclr.dll'),beforeHash=await hash(core);
assert(await run(installer,['--silent','--no-register','--target',shared],sharedEnv)===0,'fresh installation with a compatible shared runtime');
assert((await readFile(path.join(shared,'.inkstone-runtime-mode'),'utf8')).startsWith('shared\n'),'compatible runtime is actually reused');
assert(!await exists(path.join(shared,'.runtime')),'shared installation does not copy a private runtime');
assert(await exists(path.join(shared,'.runtime-support/desktop.7z')),'shared installation retains complete offline recovery payload');
const sharedBytes=await bytes(shared);
assert(await run(path.join(shared,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'shared-export')],sharedEnv)===0,'shared runtime exports HTML PDF and editable Word');
assert(JSON.parse(await readFile(path.join(root,'shared-export/report.json'),'utf8')).status==='passed','shared export contains no conversion warnings');
assert(await run(path.join(shared,'Inkstone.exe'),['--runtime-probe'],privateEnv)===0,'missing shared runtime is recovered entirely offline');
assert((await readFile(path.join(shared,'.inkstone-runtime-mode'),'utf8')).startsWith('private\n'),'offline recovery selects the private runtime');
assert(await exists(path.join(shared,'.runtime/shared/Microsoft.WindowsDesktop.App/10.0.9/PresentationFramework.dll')),'complete private WPF desktop runtime is available');
assert(!await exists(path.join(shared,'.runtime-support/desktop.7z')),'expanded fallback does not retain a redundant compressed runtime');
assert((await readFile(path.join(shared,'.inkstone-files.txt'),'utf8')).includes('.runtime\\shared\\Microsoft.NETCore.App'),'lazy recovery adds runtime ownership for clean uninstall');
const recoveredBytes=await bytes(shared);
assert(await run(path.join(shared,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'private-export')],privateEnv)===0,'recovered runtime exports all three formats');
assert(await run(installer,['--silent','--no-register','--target',shared],sharedEnv)===0,'private installation can migrate back to a shared runtime');
assert((await readFile(path.join(shared,'.inkstone-runtime-mode'),'utf8')).startsWith('shared\n')&&!await exists(path.join(shared,'.runtime')),'migration back to shared removes the redundant private runtime completely');
assert(await run(baseline,['--silent','--no-register','--target',upgraded],privateEnv)===0,'baseline self-contained installation');
const note=path.join(upgraded,'我的文档.md'),sample=path.join(upgraded,'Samples/欢迎使用.md');
await writeFile(note,'用户文档不得丢失');await writeFile(sample,'# 用户修改的示例\n必须保留');
for(const name of ['stale-owned.bin','changed-owned.bin']){
 const file=path.join(upgraded,name);await writeFile(file,'old package content');
 await writeFile(path.join(upgraded,'.inkstone-files.txt'),(await readFile(path.join(upgraded,'.inkstone-files.txt'),'utf8')).trimEnd()+'\n'+name+'\n');
 await writeFile(path.join(upgraded,'.inkstone-hashes.txt'),(await readFile(path.join(upgraded,'.inkstone-hashes.txt'),'utf8')).trimEnd()+'\n'+name+'|'+(await hash(file)).toUpperCase()+'\n');
}
await writeFile(path.join(upgraded,'changed-owned.bin'),'user modified obsolete file');
assert(await run(installer,['--silent','--no-register','--target',upgraded],sharedEnv)===0,'upgrade from self-contained to shared runtime layout');
assert(!await exists(path.join(upgraded,'coreclr.dll'))&&!await exists(path.join(upgraded,'PresentationFramework.dll')),'obsolete package-owned root runtime files are removed');
assert(!await exists(path.join(upgraded,'stale-owned.bin')),'unchanged obsolete package file is removed');
assert((await readFile(path.join(upgraded,'changed-owned.bin'),'utf8'))==='user modified obsolete file','modified obsolete package file is preserved');
assert((await readFile(note,'utf8'))==='用户文档不得丢失'&&(await readFile(sample,'utf8')).includes('必须保留'),'layout migration preserves personal documents and modified samples');
assert(!await exists(path.join(upgraded,'.runtime')),'layout migration does not duplicate the shared runtime');
const upgradedBytes=await bytes(upgraded);
assert(await run(path.join(upgraded,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',path.join(root,'upgraded-export')],sharedEnv)===0,'migrated installation preserves three-format export');
for(const target of [shared,upgraded]){
 assert(await run(path.join(target,'Uninstall.exe'),['--silent'],sharedEnv)===0,'isolated uninstaller starts');
 for(let i=0;i<150&&await exists(path.join(target,'Inkstone.exe'));i++)await new Promise(r=>setTimeout(r,200));
 assert(!await exists(path.join(target,'Inkstone.exe')),'application executable removed');
 assert(!await exists(path.join(target,'.runtime'))&&!await exists(path.join(target,'.runtime-support')),'private runtime and offline fallback are fully removed');
}
assert((await readFile(note,'utf8')).includes('不得丢失')&&(await readFile(sample,'utf8')).includes('必须保留'),'uninstall preserves personal documents and modified samples');
assert((await readFile(path.join(upgraded,'changed-owned.bin'),'utf8'))==='user modified obsolete file','uninstall preserves modified obsolete files');
assert(await hash(core)===beforeHash,'shared system runtime remains byte-for-byte unchanged');
const report={status:'passed',checks,sharedBytes,recoveredBytes,upgradedBytes,sdk,root};
await writeFile(path.join(root,'runtime-report.json'),JSON.stringify(report,null,2));
await writeFile('artifacts/latest-runtime-sharing.json',JSON.stringify(report,null,2));
console.log('Runtime sharing checks passed:',checks.length,JSON.stringify({sharedBytes,recoveredBytes,upgradedBytes}));
