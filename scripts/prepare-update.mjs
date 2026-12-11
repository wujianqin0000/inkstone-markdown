import {readdir,readFile,writeFile,mkdir,copyFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {createReadStream} from 'node:fs';
import path from 'node:path';
import {spawnSync} from 'node:child_process';

const args=process.argv.slice(2),option=name=>args[args.indexOf(name)+1];
const root=path.resolve(option('--app')),version=option('--version'),runtime=option('--runtime');
if(!/^\d+\.\d+\.\d+$/.test(version)||!/^[a-f0-9]{64}$/i.test(runtime))throw Error('Invalid version or runtime fingerprint');
const hash=file=>new Promise((resolve,reject)=>{const sha=createHash('sha256'),input=createReadStream(file);input.on('data',b=>sha.update(b));input.on('error',reject);input.on('end',()=>resolve(sha.digest('hex')));});
const stateName='.inkstone-update-state.json';
async function scan(folder,prefix=''){
 const result=[];
 for(const entry of await readdir(folder,{withFileTypes:true})){
  const name=prefix+entry.name;if(entry.isSymbolicLink())throw Error('Update payload cannot contain links');
  if(entry.isDirectory())result.push(...await scan(path.join(folder,entry.name),name+'/'));
  else if(name!==stateName){const file=path.join(folder,entry.name);const {size}=await import('node:fs/promises').then(m=>m.stat(file));result.push({path:name,sha256:await hash(file),size});}
 }
 return result.sort((a,b)=>a.path.localeCompare(b.path,'en'));
}
const state={schema:1,version,runtimeFingerprint:runtime.toLowerCase(),files:await scan(root)};
await writeFile(path.join(root,stateName),JSON.stringify(state,null,2)+'\n');
if(args.includes('--catalogue')){console.log('Prepared application update catalogue:',state.files.length,'files');process.exit(0);}
const universal=!args.includes('--previous');
const previous=universal?{schema:1,version:'*',runtimeFingerprint:state.runtimeFingerprint,files:[]}:JSON.parse(await readFile(option('--previous'),'utf8'));
if(!universal&&!/^\d+\.\d+\.\d+$/.test(previous.version))throw Error('Invalid previous version');
if(previous.schema!==1||previous.runtimeFingerprint!==state.runtimeFingerprint)throw Error('Runtime layout changed: use a complete update');
if(previous.version===version)throw Error('Incremental update must increase the version');
const old=new Map(previous.files.map(f=>[f.path.toLowerCase(),f])),next=new Set(state.files.map(f=>f.path.toLowerCase()));
const changed=state.files.filter(f=>universal?f.path.toLowerCase()!=='tools/pandoc/pandoc.exe':old.get(f.path.toLowerCase())?.sha256!==f.sha256);
const output=path.resolve(option('--out'));await mkdir(output,{recursive:true});
const suffix=universal?'compatible':previous.version;
const staging=path.join(output,'incremental-'+version+'-from-'+suffix);await mkdir(staging);
const stateBytes=await readFile(path.join(root,stateName));
const stateFile={path:stateName,sha256:createHash('sha256').update(stateBytes).digest('hex'),size:stateBytes.length};
const manifest={schema:1,fromVersion:previous.version,version,runtimeFingerprint:state.runtimeFingerprint,files:[...changed,stateFile],deleted:previous.files.filter(f=>!next.has(f.path.toLowerCase())).map(f=>f.path),targetFiles:state.files};
await writeFile(path.join(staging,'delta.json'),JSON.stringify(manifest));
for(const file of manifest.files){const target=path.join(staging,file.path);await mkdir(path.dirname(target),{recursive:true});await copyFile(path.join(root,file.path),target);}
const archive=path.join(output,`Inkstone-${version}-from-${suffix}-Update.zip`);
const zipped=spawnSync(path.resolve('tools/7zip/extra/x64/7za.exe'),['a',archive,path.join(staging,'*'),'-tzip','-mx=9','-bso0','-bsp0'],{stdio:'inherit',windowsHide:true});
if(zipped.status!==0)throw Error('Incremental archive compression failed');
const {size}=await import('node:fs/promises').then(m=>m.stat(archive));
const receipt={fromVersion:previous.version,version,runtimeFingerprint:state.runtimeFingerprint,file:archive,sha256:await hash(archive),bytes:size,changedFiles:changed.length,deletedFiles:manifest.deleted.length};
await writeFile(path.join(output,'incremental-receipt.json'),JSON.stringify(receipt,null,2));console.log(JSON.stringify(receipt));
