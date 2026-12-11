import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
const tag='20261202',name=`llvm-mingw-${tag}-ucrt-x86_64.zip`,root='tools/llvm';
await mkdir(root,{recursive:true});
const metadata=await fetch(`https://api.github.com/repos/mstorsjo/llvm-mingw/releases/tags/${tag}`);
if(!metadata.ok)throw Error('LLVM metadata '+metadata.status);
const release=await metadata.json(),asset=release.assets.find(a=>a.name===name);
if(!asset?.digest?.startsWith('sha256:'))throw Error('LLVM published digest missing');
let bytes;try{bytes=await readFile(`${root}/${name}`)}catch{
 const response=await fetch(asset.browser_download_url,{signal:AbortSignal.timeout(300000)});
 if(!response.ok)throw Error('LLVM download '+response.status);bytes=Buffer.from(await response.arrayBuffer());
}
const digest='sha256:'+createHash('sha256').update(bytes).digest('hex');
if(digest!==asset.digest)throw Error('LLVM archive checksum mismatch');
await writeFile(`${root}/${name}`,bytes);
const extracted=spawnSync('tools/7zip/extra/x64/7za.exe',['x',`${root}/${name}`,`${name.slice(0,-4)}/bin/*`,`-o${root}`,'-y','-bso0'],{stdio:'inherit',windowsHide:true});
if(extracted.status!==0)throw Error('LLVM extraction failed');
await writeFile(`${root}/receipt.json`,JSON.stringify({tag,name,url:asset.browser_download_url,digest,bytes:bytes.length,bin:`${root}/${name.slice(0,-4)}/bin`},null,2));
console.log('Verified portable LLVM build tools:',tag);
