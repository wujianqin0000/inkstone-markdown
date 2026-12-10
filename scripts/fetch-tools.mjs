import {mkdir,writeFile,readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {existsSync} from 'node:fs';
await mkdir('tools/downloads',{recursive:true});
const url='https://api.github.com/repos/jgm/pandoc/releases/tags/3.14';
const release=await fetch(url).then(r=>{if(!r.ok)throw Error(`GitHub ${r.status}`);return r.json()});
const asset=release.assets.find(a=>a.name==='pandoc-3.14-windows-x86_64.zip');
if(!asset)throw Error('Pandoc release asset missing');
const file='tools/downloads/'+asset.name;
let data;
if(existsSync(file))data=await readFile(file);else {
 const response=await fetch(asset.browser_download_url);if(!response.ok)throw Error(`Download ${response.status}`);
 data=Buffer.from(await response.arrayBuffer());await writeFile(file,data);
}
const digest='sha256:'+createHash('sha256').update(data).digest('hex');
if(asset.digest&&digest!==asset.digest)throw Error('Pandoc checksum mismatch');
await writeFile('tools/downloads/pandoc-receipt.json',JSON.stringify({version:'3.14',url:asset.browser_download_url,sha256:digest,bytes:data.length},null,2));
console.log(`Verified ${asset.name}: ${data.length} bytes, ${digest}`);
