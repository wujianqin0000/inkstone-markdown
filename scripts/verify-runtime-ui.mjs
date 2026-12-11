import {spawn,spawnSync} from 'node:child_process';
import {mkdir,readFile,writeFile,copyFile,chmod} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve('artifacts/runtime-ui-'+Date.now());await mkdir(root,{recursive:true});
const listed=spawnSync('dotnet',['--list-runtimes'],{encoding:'utf8',windowsHide:true});
const match=listed.stdout.split(/\r?\n/).map(s=>s.match(/^Microsoft\.NETCore\.App 10\.0\.9 \[(.*)\]$/)).find(Boolean);
if(!match)throw Error('Pinned test runtime missing');const sdk=path.dirname(path.dirname(match[1]));
const bad=path.join(root,'invalid-dotnet'),target=path.join(root,'应用 安装'),profile=path.join(root,'profile');
await mkdir(path.join(bad,'shared/Microsoft.NETCore.App/10.0.9'),{recursive:true});await mkdir(path.join(bad,'shared/Microsoft.WindowsDesktop.App/10.0.9'),{recursive:true});
await copyFile(path.join(sdk,'dotnet.exe'),path.join(bad,'dotnet.exe'));await writeFile(path.join(bad,'shared/Microsoft.NETCore.App/10.0.9/coreclr.dll'),'invalid');await writeFile(path.join(bad,'shared/Microsoft.WindowsDesktop.App/10.0.9/PresentationFramework.dll'),'invalid');
const env={DOTNET_ROOT_X64:bad,DOTNET_ROOT:sdk,INKSTONE_DATA_DIR:profile},privateEnv={...env,DOTNET_ROOT:'',DOTNET_ROOT_X64:''};
const checks=[];const assert=(v,name)=>{if(!v)throw Error(name);checks.push(name);console.log('PASS',name)};
function run(exe,args,extra=env){return new Promise((resolve,reject)=>{const child=spawn(exe,args,{stdio:'inherit',windowsHide:true,env:{...process.env,...extra}});const timer=setTimeout(()=>{child.kill();reject(Error('Timed out '+exe))},180000);child.on('error',reject);child.on('exit',code=>{clearTimeout(timer);resolve(code)})});}
assert(await run(path.resolve(`dist/墨阅Markdown-${JSON.parse(await readFile('package.json','utf8')).version}-安装程序.exe`),['--silent','--no-register','--target',target])===0,'invalid candidate runtime is skipped without blocking installation');
assert((await readFile(path.join(target,'.inkstone-runtime-mode'),'utf8')).includes(sdk),'verified compatible runtime is selected after a bad candidate');
const executable=path.join(target,'Inkstone.exe'),support=path.join(target,'.runtime-support/desktop.7z'),backup=path.join(root,'fallback.7z');await copyFile(support,backup);await writeFile(support,'corrupt offline payload');
assert(await run(executable,['--runtime-probe'],privateEnv)===1,'corrupt offline fallback is rejected without starting the app');await copyFile(backup,support);
const metadata=['.inkstone-runtime-mode','.inkstone-files.txt','.inkstone-hashes.txt'].map(file=>path.join(target,file));
for(const file of metadata)await chmod(file,0o444);
try{assert(await run(executable,['--runtime-probe'],env)===0,'normal launch does not require rewriting installation metadata');}finally{for(const file of metadata)await chmod(file,0o666);}
assert(await run(executable,['--verify-modes','--out',path.join(root,'mode-checks')],env)===0,'installed launcher preserves reading editing undo find and update controls');
assert(JSON.parse(await readFile(path.join(root,'mode-checks/mode-report.json'),'utf8')).checks.length===14,'all 14 actual-window checks passed');
const fixture=path.resolve('samples/异常提示验收.md'),baseline=path.join(root,'warnings-baseline'),candidate=path.join(root,'warnings-candidate');
assert(await run(path.resolve('artifacts/App/Inkstone.exe'),['--verify',fixture,'--out',baseline],env)===2,'baseline reports problematic document as warnings');
assert(await run(executable,['--verify',fixture,'--out',candidate],env)===2,'optimized application preserves problematic document warnings');
const a=JSON.parse(await readFile(path.join(baseline,'report.json'),'utf8')),b=JSON.parse(await readFile(path.join(candidate,'report.json'),'utf8'));
assert(a.status===b.status&&JSON.stringify(a.warnings)===JSON.stringify(b.warnings),'missing image invalid formula and broken Mermaid diagnostics match');
assert(await run(path.join(target,'Uninstall.exe'),['--silent'],env)===0,'boundary-test installation uninstalls');
await writeFile(path.join(root,'report.json'),JSON.stringify({status:'passed',checks,root},null,2));await writeFile('artifacts/latest-runtime-ui.json',JSON.stringify({status:'passed',checks,root},null,2));
