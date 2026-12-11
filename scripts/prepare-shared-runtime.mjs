import {readFile,writeFile,mkdir,cp,readdir,stat} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import path from 'node:path';
const version='10.0.9',output=path.resolve('artifacts/SharedRuntime');
const result=spawnSync('dotnet',['--list-runtimes'],{encoding:'utf8',windowsHide:true});
if(result.status!==0)throw Error('Cannot locate the SDK runtime');
const match=result.stdout.split(/\r?\n/).map(line=>line.match(/^Microsoft\.NETCore\.App (\S+) \[(.*)\]$/)).find(m=>m?.[1]===version);
if(!match)throw Error('Build requires the pinned .NET runtime '+version);
const sdkRoot=path.dirname(path.dirname(match[2]));
await mkdir(output,{recursive:true});
for(const relative of ['dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt',`host/fxr/${version}`,`shared/Microsoft.NETCore.App/${version}`,`shared/Microsoft.WindowsDesktop.App/${version}`]){
 const destination=path.join(output,relative);await mkdir(path.dirname(destination),{recursive:true});await cp(path.join(sdkRoot,relative),destination,{recursive:true,force:true});
}
async function files(folder){const result=[];for(const entry of await readdir(folder,{withFileTypes:true})){const file=path.join(folder,entry.name);if(entry.isDirectory())result.push(...await files(file));else if(entry.isFile())result.push(file);}return result;}
const list=[];
for(const file of (await files(output)).sort()){
 if(path.basename(file)==='runtime-files.sha256')continue;
 list.push(createHash('sha256').update(await readFile(file)).digest('hex')+'|'+path.relative(output,file).replaceAll('\\','/'));
}
await writeFile(path.join(output,'runtime-files.sha256'),list.join('\n')+'\n');
await writeFile('artifacts/runtime-layout.json',JSON.stringify({version,files:list.length,bytes:(await Promise.all((await files(output)).map(async f=>(await stat(f)).size))).reduce((a,b)=>a+b,0)},null,2));
console.log('Prepared complete untrimmed desktop runtime:',version,list.length,'files');
