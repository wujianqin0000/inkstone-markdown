import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
// Build tools only. No installation or system registration is performed.
const version='26.06',root='tools/7zip';
await mkdir(root,{recursive:true});
const response=await fetch(`https://api.github.com/repos/ip7z/7zip/releases/tags/${version}`);
if(!response.ok)throw Error('7-Zip metadata HTTP '+response.status);
const release=await response.json();
const receipts=[];
for(const name of ['7zr.exe','7z2606-extra.7z']){
 const asset=release.assets.find(a=>a.name===name);
 if(!asset?.digest?.startsWith('sha256:'))throw Error('Missing published SHA-256: '+name);
 const file=`${root}/${name}`;let data;
 try{data=await readFile(file)}catch{
  const download=await fetch(asset.browser_download_url);if(!download.ok)throw Error('7-Zip download HTTP '+download.status);
  data=Buffer.from(await download.arrayBuffer());
 }
 const digest='sha256:'+createHash('sha256').update(data).digest('hex');
 if(digest!==asset.digest)throw Error('7-Zip integrity check failed: '+name);
 await writeFile(file,data);receipts.push({name,url:asset.browser_download_url,sha256:digest,bytes:data.length});
}
const result=spawnSync(`${root}/7zr.exe`,['x',`${root}/7z2606-extra.7z`,`-o${root}/extra`,'-y','-bso0'],{stdio:'inherit',windowsHide:true});
if(result.status!==0)throw Error('7-Zip build tool extraction failed');
await writeFile(`${root}/receipt.json`,JSON.stringify({version,assets:receipts},null,2));
console.log('7-Zip tools verified:',version);
