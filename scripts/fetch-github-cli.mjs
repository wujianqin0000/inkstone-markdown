import {mkdir,writeFile} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {createHash} from 'node:crypto';
await mkdir('tools/gh-downloads',{recursive:true});
const release=await fetch('https://api.github.com/repos/cli/cli/releases/latest').then(r=>{if(!r.ok)throw Error('GitHub CLI metadata: '+r.status);return r.json()});
const asset=release.assets.find(a=>/^gh_.*_windows_amd64\.zip$/.test(a.name));if(!asset)throw Error('GitHub CLI asset missing');
const file='tools/gh-downloads/'+asset.name;
if(!existsSync(file)){
 const r=await fetch(asset.browser_download_url);if(!r.ok)throw Error('GitHub CLI download: '+r.status);
 const bytes=Buffer.from(await r.arrayBuffer());const digest='sha256:'+createHash('sha256').update(bytes).digest('hex');
 if(asset.digest&&asset.digest!==digest)throw Error('GitHub CLI checksum mismatch');
 await writeFile(file,bytes);
}
console.log(file);
