import {spawn} from 'node:child_process';
import {mkdir,writeFile,readFile,access} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve('artifacts/installer-check-'+Date.now());const target=path.join(root,'安装 程序');const profile=path.join(root,'profile');await mkdir(root,{recursive:true});await mkdir(profile,{recursive:true});
const checks=[];const assert=(v,s)=>{if(!v)throw Error(s);checks.push(s);console.log('PASS',s)};
function run(exe,args,extra={}){return new Promise((resolve,reject)=>{const child=spawn(exe,args,{windowsHide:!exe.endsWith('Inkstone.exe'),env:{...process.env,...extra},stdio:'inherit'});const timer=setTimeout(()=>{child.kill();reject(Error('Process timeout'))},180000);child.on('error',reject);child.on('exit',code=>{clearTimeout(timer);resolve(code)})});}
const oldVersion=process.argv[2]||'1.0.12',newVersion=process.argv[3]||JSON.parse(await readFile('package.json','utf8')).version;
async function installer(version){for(const candidate of [`dist/墨阅Markdown-${version}-安装程序.exe`,`artifacts/release/v${version}/Inkstone-${version}-Setup-x64.exe`,`artifacts/installer-baseline/墨阅Markdown-${version}-安装程序.exe`]){try{await access(candidate);return path.resolve(candidate);}catch{}}throw Error(`Installer ${version} is missing; build it or restore its release assets first`);}
const old=await installer(oldVersion),latest=await installer(newVersion);
assert(await run(old,['--silent','--no-register','--target',target])===0,'initial isolated installation');
const note=path.join(target,'我的文档.md');const customSample=path.join(target,'Samples','欢迎使用.md');
await writeFile(note,'用户文档不得丢失');await writeFile(customSample,'# 用户修改过的示例\n请保留。');await writeFile(path.join(profile,'settings.json'),JSON.stringify({updateSource:'https://example.test/updates.json'}));
assert(await run(latest,['--silent','--no-register','--target',target])===0,`upgrade ${oldVersion} to ${newVersion}`);
assert((await readFile(note,'utf8'))==='用户文档不得丢失','user documents survive upgrade');
assert((await readFile(customSample,'utf8')).includes('用户修改过的示例'),'modified bundled sample survives upgrade');
assert(JSON.parse(await readFile(path.join(profile,'settings.json'),'utf8')).updateSource==='https://example.test/updates.json','settings survive upgrade');
assert(await run(old,['--silent','--no-register','--target',target])!==0,'installer rejects version downgrade');
const output=path.join(root,'export-check');
assert(await run(path.join(target,'Inkstone.exe'),['--verify',path.resolve('samples/综合验收.md'),'--out',output],{INKSTONE_DATA_DIR:profile,PATH:'C:\\Windows\\System32;C:\\Windows',DOTNET_ROOT:'',DOTNET_ROOT_X64:''})===0,'installed self-contained app exports without developer PATH');
assert(JSON.parse(await readFile(path.join(output,'report.json'),'utf8')).status==='passed','installed three-format verification');
assert(await run(path.join(target,'Uninstall.exe'),['--silent'])===0,'isolated uninstaller starts');
for(let i=0;i<100;i++){try{await access(path.join(target,'Inkstone.exe'));await new Promise(r=>setTimeout(r,200));}catch{break;}}
let removed=false;try{await access(path.join(target,'Inkstone.exe'))}catch{removed=true}assert(removed,'program files removed');
assert((await readFile(note,'utf8'))==='用户文档不得丢失','user documents survive uninstall');
assert((await readFile(customSample,'utf8')).includes('用户修改过的示例'),'modified bundled sample survives uninstall');
assert(JSON.parse(await readFile(path.join(profile,'settings.json'),'utf8')).updateSource==='https://example.test/updates.json','settings survive uninstall');
await writeFile(path.join(root,'installer-report.json'),JSON.stringify({status:'passed',checks,output},null,2));
await writeFile('artifacts/latest-installer-check.json',JSON.stringify({root,output},null,2));console.log('Installer checks complete:',root);
